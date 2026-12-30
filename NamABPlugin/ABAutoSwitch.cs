// SPDX-FileCopyrightText: 2026 Mike Oliphant <oliphant@nostatic.org>
// SPDX-License-Identifier: GPL-3.0-only

using System.Threading;

namespace NamCapture
{
    /// <summary>
    /// Switches between the plugins and the model by itself, so both hands can stay on the guitar. Off, it's whatever was chosen.
    /// It counts samples, so it goes on with the editor closed.
    /// </summary>
    public class ABAutoSwitch
    {
        bool hearModel;
        bool lastChosen;
        long samplesSinceSwitch;

        /// <summary>What it gave last. For any thread.</summary>
        public bool HearModel { get { return Volatile.Read(ref hearModel); } }

        /// <summary>For the audio thread, with each block: whether to hear the model in it.</summary>
        /// <param name="isOn">Whether to switch</param>
        /// <param name="chosen">What to hear when it's off. Changing it while it's on (with a pedal) switches to that at once.</param>
        public bool Process(bool isOn, bool chosen, double secondsPerSwitch, int numSamples, int sampleRate)
        {
            if (!isOn || (chosen != lastChosen))
            {
                lastChosen = chosen;
                samplesSinceSwitch = 0;

                Volatile.Write(ref hearModel, chosen);

                return chosen;
            }

            // Before this block is counted, so each turn has its whole length
            if (samplesSinceSwitch >= (secondsPerSwitch * sampleRate))
            {
                samplesSinceSwitch = 0;

                Volatile.Write(ref hearModel, !hearModel);
            }

            samplesSinceSwitch += numSamples;

            return hearModel;
        }
    }
}
