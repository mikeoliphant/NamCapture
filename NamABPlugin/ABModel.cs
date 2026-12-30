// SPDX-FileCopyrightText: 2026 Mike Oliphant <oliphant@nostatic.org>
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using NeuralAudio;

namespace NamCapture
{
    /// <summary>
    /// A model, ready to run at the project's sample rate, delayed as much as the chain it was trained on. nam-cpu-trainer has
    /// the model leave that delay out, and writes it in the model's file.
    ///
    /// A packed model has several sizes, chosen by a quality from 0 to 1. Only the one in use runs, so another one's history is
    /// from when it last ran. To change size without that being heard, a second copy of the model runs along with the first until
    /// it knows as much of the input as it uses, and then fades in.
    ///
    /// It isn't disposed: the audio thread may be using it. Once nothing does, the native model is freed by its handle's
    /// finalizer.
    /// </summary>
    public class ABModel
    {
        const float MaxDelaySeconds = 2;

        const float FadeSeconds = 0.01f;

        // How long a new size runs before it's heard, if the model doesn't say how much it needs
        const float DefaultWarmUpSeconds = 0.25f;

        // The size's name, and the quality it goes up to (not including it, but for the last)
        record ModelSize(string Name, float MaxQuality);

        readonly int sampleRate;
        readonly int maxBlockSize;
        readonly List<ModelSize> sizes;

        NeuralModel model;
        int size;

        // For changing size, or null if there is only one
        NeuralModel nextModel;
        int nextSize;
        readonly float[] nextOutput;
        bool isChanging;
        int warmUpSamples;
        float mix;

        // The last samples of the output, or null without a delay
        readonly float[] delayed;
        int delayPosition;

        ABModel(NeuralModel model, NeuralModel nextModel, List<ModelSize> sizes, float quality, string path, int sampleRate, int maxBlockSize, int? delay)
        {
            this.model = model;
            this.nextModel = nextModel;
            this.sizes = sizes;
            this.sampleRate = sampleRate;
            this.maxBlockSize = maxBlockSize;

            size = FindSize(quality);
            nextOutput = new float[maxBlockSize];

            Path = path;
            DelaySamples = delay;

            if (delay > 0)
                delayed = new float[delay.Value];
        }

        public string Path { get; }

        /// <summary>The model's own sample rate.</summary>
        public int SampleRate { get { return (int)MathF.Round(model.SampleRate); } }

        /// <summary>At the project's sample rate, or null if the file doesn't have it.</summary>
        public int? DelaySamples { get; }

        public bool HasSizes { get { return sizes.Count > 1; } }

        /// <summary>What the size used at a quality is called, such as "3 channels". Only if it has sizes.</summary>
        public string GetSizeName(float quality)
        {
            return sizes[FindSize(quality)].Name;
        }

        // As NeuralAudio chooses it
        int FindSize(float quality)
        {
            for (int i = 0; i < sizes.Count - 1; i++)
            {
                if (quality < sizes[i].MaxQuality)
                    return i;
            }

            return sizes.Count - 1;
        }

        /// <summary>Loads a model. Throws if it can't: NotSupportedException, with a message for the user, if it's for another sample rate.</summary>
        public static ABModel Load(string path, int sampleRate, int maxBlockSize, float quality)
        {
            byte[] data = File.ReadAllBytes(path);

            using NeuralModelLoader loader = new NeuralModelLoader()
            {
                DefaultMaxAudioBufferSize = maxBlockSize,
                ExternalSampleRate = sampleRate,
                DefaultQualityScaleFactor = quality
            };

            string extension = System.IO.Path.GetExtension(path).ToLowerInvariant();

            NeuralModel model = loader.CreateModelFromMemory(data, extension);

            int modelRate = (int)MathF.Round(model.SampleRate);

            if ((modelRate > 0) && ((sampleRate % modelRate) != 0))
            {
                model.Dispose();

                throw new NotSupportedException($"The model is for {modelRate} Hz, and the project is at {sampleRate} Hz");
            }

            long? delay = null;
            List<ModelSize> sizes = new();

            using (JsonDocument document = Parse(data))
            {
                if (document != null)
                {
                    delay = ReadDelay(document.RootElement);
                    sizes = ReadSizes(document.RootElement);
                }
            }

            NeuralModel nextModel = ((sizes.Count > 1) && model.HasQualityScaling) ? loader.CreateModelFromMemory(data, extension) : null;

            // Nothing to choose from
            if (nextModel == null)
                sizes = new() { new ModelSize("", 1) };

            if ((delay != null) && (modelRate > 0))
                delay = Math.Clamp(delay.Value * (sampleRate / modelRate), 0, (long)(MaxDelaySeconds * sampleRate));

            return new ABModel(model, nextModel, sizes, quality, path, sampleRate, maxBlockSize, (int?)delay);
        }

        // Null if it can't be read
        static JsonDocument Parse(byte[] data)
        {
            try
            {
                // The file may start with a byte order mark, which the parser doesn't take
                ReadOnlyMemory<byte> json = data;

                if (json.Span.StartsWith("\uFEFF"u8))
                    json = json.Slice(3);

                return JsonDocument.Parse(json);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        // A model made of others has it in those
        static long? ReadDelay(JsonElement model)
        {
            if (Find(model, "metadata", "nam_cpu_trainer", "data", "delay", "samples") is { ValueKind: JsonValueKind.Number } samples)
                return samples.TryGetInt64(out long delay) ? delay : null;

            if (Find(model, "config", "submodels") is not { ValueKind: JsonValueKind.Array } submodels)
                return null;

            foreach (JsonElement submodel in submodels.EnumerateArray())
            {
                if ((Find(submodel, "model") is JsonElement inner) && (ReadDelay(inner) is long delay))
                    return delay;
            }

            return null;
        }

        // From the smallest up. Empty if it isn't a packed model.
        static List<ModelSize> ReadSizes(JsonElement model)
        {
            List<ModelSize> sizes = new();

            if (Find(model, "config", "submodels") is not { ValueKind: JsonValueKind.Array } submodels)
                return sizes;

            foreach (JsonElement submodel in submodels.EnumerateArray())
            {
                if (Find(submodel, "max_value") is not { ValueKind: JsonValueKind.Number } maxValue)
                    return new();

                sizes.Add(new ModelSize(DescribeSize(submodel, sizes.Count + 1), maxValue.GetSingle()));
            }

            return sizes.OrderBy(s => s.MaxQuality).ToList();
        }

        static string DescribeSize(JsonElement submodel, int number)
        {
            // Usually one layer array, or two of different sizes
            List<int> channels = new();

            if (Find(submodel, "model", "config", "layers") is { ValueKind: JsonValueKind.Array } layers)
            {
                foreach (JsonElement layer in layers.EnumerateArray())
                {
                    if ((Find(layer, "channels") is { ValueKind: JsonValueKind.Number } count) && count.TryGetInt32(out int value))
                        channels.Add(value);
                }
            }

            return (channels.Count > 0) ? (string.Join("/", channels.Distinct()) + " channels") : $"Size {number}";
        }

        static JsonElement? Find(JsonElement element, params string[] names)
        {
            foreach (string name in names)
            {
                if ((element.ValueKind != JsonValueKind.Object) || !element.TryGetProperty(name, out element))
                    return null;
            }

            return element;
        }

        // ---- audio thread ----

        public void Process(ReadOnlySpan<float> input, Span<float> output, float quality)
        {
            for (int start = 0; start < input.Length; start += maxBlockSize)
            {
                int length = Math.Min(maxBlockSize, input.Length - start);

                ProcessBlock(input.Slice(start, length), output.Slice(start, length), quality);
            }

            if (delayed == null)
                return;

            for (int i = 0; i < input.Length; i++)
            {
                (output[i], delayed[delayPosition]) = (delayed[delayPosition], output[i]);

                if (++delayPosition == delayed.Length)
                    delayPosition = 0;
            }
        }

        void ProcessBlock(ReadOnlySpan<float> input, Span<float> output, float quality)
        {
            model.Process(input, output);

            // One change at a time: if the quality has changed again meanwhile, the next one follows
            if (!isChanging)
            {
                int newSize = FindSize(quality);

                if (newSize == size)
                    return;

                BeginChange(newSize, quality);
            }

            Span<float> next = nextOutput.AsSpan(0, input.Length);

            nextModel.Process(input, next);

            float step = 1 / (FadeSeconds * sampleRate);

            for (int i = 0; i < input.Length; i++)
            {
                if (warmUpSamples > 0)
                {
                    warmUpSamples--;

                    continue;
                }

                mix = Math.Min(mix + step, 1);

                output[i] += (next[i] - output[i]) * mix;
            }

            if (mix < 1)
                return;

            (model, nextModel) = (nextModel, model);
            size = nextSize;
            isChanging = false;
        }

        void BeginChange(int newSize, float quality)
        {
            // Real-time safe: all the sizes are loaded
            nextModel.QualityScaleFactor = quality;
            nextSize = newSize;

            int needed = nextModel.ReceptiveFieldSize;

            warmUpSamples = (needed > 0) ? needed : (int)(DefaultWarmUpSeconds * sampleRate);
            mix = 0;
            isChanging = true;
        }
    }
}
