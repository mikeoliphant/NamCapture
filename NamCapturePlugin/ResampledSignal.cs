// SPDX-FileCopyrightText: 2026 Mike Oliphant <oliphant@nostatic.org>
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.IO;
using AudioDecode;
using AudioDsp;

namespace NamCapture
{
    /// <summary>
    /// The training signal at another sample rate. A DAW resamples the signal's file to the project's rate by itself, but the
    /// trainer needs its input file at the capture's rate too.
    /// </summary>
    public static class ResampledSignal
    {
        const int BlockSize = 4096;

        /// <summary>
        /// Returns the path of the signal at the sample rate, made in the folder if it isn't there yet. Takes a few seconds then.
        /// </summary>
        public static string Get(string signalPath, int sampleRate, string folder)
        {
            string path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(signalPath)}-{sampleRate}.wav");

            // It has its original's time, so that one made from another file isn't taken for it
            DateTime time = File.GetLastWriteTimeUtc(signalPath);

            if (File.Exists(path) && (File.GetLastWriteTimeUtc(path) == time) && (WavFile.ReadSampleRate(path) == sampleRate))
                return path;

            DecodedAudio signal = AudioDecoder.DecodeFile(signalPath);

            if (signal.Channels != 1)
                throw new InvalidDataException("it isn't mono");

            Directory.CreateDirectory(folder);

            WavFile.WriteMono(path, Resample(signal.Samples, signal.SampleRate, sampleRate), sampleRate);

            File.SetLastWriteTimeUtc(path, time);

            return path;
        }

        /// <summary>
        /// Resamples a whole signal, without adding delay. To be replaced by AudioDsp's one-shot Resample once its C# wrapper has
        /// one.
        /// </summary>
        public static float[] Resample(ReadOnlySpan<float> input, int inputRate, int outputRate)
        {
            using Resampler<float> resampler = new Resampler<float>();

            resampler.Init(inputRate, outputRate, BlockSize, ResamplerOptions.Default);

            float[] output = new float[(int)Math.Round((double)input.Length * outputRate / inputRate)];
            float[] block = new float[resampler.GetMaxOutputSamples(BlockSize)];
            float[] silence = new float[BlockSize];

            int toSkip = (int)Math.Round(resampler.GetLatencySamples());
            int written = 0;

            while (written < output.Length)
            {
                // The input, then silence, for the filter's delay
                ReadOnlySpan<float> source = (input.Length > 0) ? input[..Math.Min(BlockSize, input.Length)] : silence;

                int produced = resampler.Process(source, block);

                if (input.Length > 0)
                    input = input[source.Length..];

                int start = Math.Min(toSkip, produced);
                int count = Math.Min(produced - start, output.Length - written);

                block.AsSpan(start, count).CopyTo(output.AsSpan(written));

                toSkip -= start;
                written += count;
            }

            return output;
        }
    }
}
