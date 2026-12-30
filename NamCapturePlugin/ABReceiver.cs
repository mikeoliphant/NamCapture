// SPDX-FileCopyrightText: 2026 Mike Oliphant <oliphant@nostatic.org>
// SPDX-License-Identifier: GPL-3.0-only

using System;

namespace NamCapture
{
    /// <summary>
    /// Plays what the A/B plugin at the start of the chain sends (<see cref="ABLink"/>), a model's output, instead of the chain,
    /// when it asks for that. It also measures how loud both are, and can make the model as loud as the chain, and the chain
    /// mono, as the model is. Without a model from an A/B plugin, it does nothing.
    /// </summary>
    public class ABReceiver
    {
        const float FadeSeconds = 0.01f;

        // Levels are over the last second of playing, in parts of this length: a change is fully measured after that second. Both
        // play the same notes, so their difference is steady over even less.
        const float LevelPartSeconds = 0.05f;
        const int NumLevelParts = 20;

        // This many are enough to begin with
        const int MinLevelParts = 2;

        // Quieter than this (-60 dB) isn't playing, but noise
        const float MinPower = 1e-6f;

        const float MaxDifferenceDB = 24;

        const float GainSmoothingSeconds = 0.05f;

        readonly ABLink link = ABLink.Create();

        float[] received = Array.Empty<float>();
        int sampleRate;

        // 0 is the chain, 1 is the model
        float mix;

        // The same for the chain: 0 is as it is, 1 is its left channel on both sides
        float monoMix;

        float modelGain = 1;

        // The energy in each of the last parts, the number of them since the model changed, and the part being measured
        readonly double[] chainParts = new double[NumLevelParts];
        readonly double[] modelParts = new double[NumLevelParts];
        long partsMeasured;
        double chainPart;
        double modelPart;
        int partSamples;

        long modelNumber;

        /// <summary>For the A/B plugin to load.</summary>
        public string LatestModelPath { set { link.LatestModelPath = value; } }

        /// <summary>Whether a model is being trained: the A/B plugin then doesn't run one.</summary>
        public bool IsTraining { set { link.IsTraining = value; } }

        public void Initialize(int sampleRate, int maxBlockSize)
        {
            this.sampleRate = sampleRate;

            if (received.Length < maxBlockSize)
                received = new float[maxBlockSize];
        }

        // ---- audio thread ----

        /// <summary>left and right have the chain's audio, and are changed if the model should be heard.</summary>
        public void Process(Span<float> left, Span<float> right, long position, bool isPlaying)
        {
            if ((sampleRate <= 0) || (left.Length > received.Length))
                return;

            Span<float> model = received.AsSpan(0, left.Length);

            // Nothing to fade from without it: straight back to the chain
            if (!link.Receive(model, position, isPlaying, sampleRate))
            {
                mix = 0;
                monoMix = 0;
                link.Heard = EABSource.Chain;

                return;
            }

            bool isMono = link.ShouldPlayChainInMono;

            // As it's heard
            MeasureLevels(left, isMono ? left : right, model);

            float monoTarget = isMono ? 1 : 0;
            float target = (link.RequestedSource == EABSource.Model) ? 1 : 0;

            link.Heard = (target == 1) ? EABSource.Model : EABSource.Chain;

            float targetGain = link.ShouldMatchLevels ? MathF.Pow(10, (link.LevelDifferenceDB ?? 0) / 20) : 1;

            // Nothing to change. The gain is ready for when the model is heard.
            if ((mix == 0) && (target == 0) && (monoMix == 0) && (monoTarget == 0))
            {
                modelGain = targetGain;

                return;
            }

            float step = 1 / (FadeSeconds * sampleRate);
            float gainStep = 1 / (GainSmoothingSeconds * sampleRate);

            for (int i = 0; i < left.Length; i++)
            {
                mix = MoveTowards(mix, target, step);
                monoMix = MoveTowards(monoMix, monoTarget, step);
                modelGain += (targetGain - modelGain) * gainStep;

                float sample = model[i] * modelGain;

                // The left channel as it was, so before the model is mixed in
                right[i] += (left[i] - right[i]) * monoMix;

                left[i] += (sample - left[i]) * mix;
                right[i] += (sample - right[i]) * mix;
            }
        }

        static float MoveTowards(float value, float target, float step)
        {
            return (target > value) ? Math.Min(target, value + step) : Math.Max(target, value - step);
        }

        void MeasureLevels(ReadOnlySpan<float> left, ReadOnlySpan<float> right, ReadOnlySpan<float> model)
        {
            if (modelNumber != link.CurrentModelNumber)
            {
                modelNumber = link.CurrentModelNumber;

                partsMeasured = 0;
                chainPart = 0;
                modelPart = 0;
                partSamples = 0;

                link.LevelDifferenceDB = null;
            }

            double chainSum = 0;
            double modelSum = 0;

            for (int i = 0; i < model.Length; i++)
            {
                chainSum += ((left[i] * left[i]) + (right[i] * right[i])) * 0.5f;
                modelSum += model[i] * model[i];
            }

            double minSum = MinPower * model.Length;

            // Written so that a broken plugin's NaN isn't measured either
            if (!((chainSum > minSum) && (modelSum > minSum) && double.IsFinite(chainSum) && double.IsFinite(modelSum)))
                return;

            chainPart += chainSum;
            modelPart += modelSum;
            partSamples += model.Length;

            if (partSamples < (int)(LevelPartSeconds * sampleRate))
                return;

            int part = (int)(partsMeasured % NumLevelParts);

            chainParts[part] = chainPart;
            modelParts[part] = modelPart;
            partsMeasured++;

            chainPart = 0;
            modelPart = 0;
            partSamples = 0;

            if (partsMeasured < MinLevelParts)
                return;

            double chainEnergy = 0;
            double modelEnergy = 0;

            for (int i = 0; i < Math.Min(partsMeasured, NumLevelParts); i++)
            {
                chainEnergy += chainParts[i];
                modelEnergy += modelParts[i];
            }

            double difference = 10 * Math.Log10(chainEnergy / modelEnergy);

            link.LevelDifferenceDB = (float)Math.Clamp(difference, -MaxDifferenceDB, MaxDifferenceDB);
        }
    }
}
