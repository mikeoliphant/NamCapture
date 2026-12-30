// SPDX-FileCopyrightText: 2026 Mike Oliphant <oliphant@nostatic.org>
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Threading;

namespace NamCapture
{
    public enum ECaptureState
    {
        /// <summary>Waiting for playback from the start of the project.</summary>
        Waiting,
        Recording,
        /// <summary>The whole signal is recorded: the audio thread no longer touches the samples.</summary>
        Complete
    }

    public enum ECaptureProblem
    {
        None,
        Stopped,
        Jumped
    }

    /// <summary>
    /// Records one capture: what plays from the start of the project, for the length of the training signal. Each sample is
    /// stored at its project position, so the recording lines up with a training signal placed at the project's start, apart
    /// from latency. If playback stops or jumps before the end, it waits for playback from the start again.
    ///
    /// Process runs on the audio thread, everything else on any thread. It doesn't lock or allocate.
    /// </summary>
    public class CaptureRecorder
    {
        /// <summary>The length of NAM's standard (v3) training signal: 190 s.</summary>
        public const int SignalSeconds = 190;

        // A DAW may start a little after the project's start. The signal's first 10 s aren't used, not even to measure the
        // delay, so what's missing can be silence.
        const double MaxStartSeconds = 1;

        // Positions can be off by a little where the DAW works them out from seconds or beats. More than this is a jump.
        const long MaxPositionError = 32;

        readonly float[] samples;

        int state = (int)ECaptureState.Waiting;
        int problem = (int)ECaptureProblem.None;
        long problemPosition;
        int recorded;
        long startPosition;
        long largestPositionError;
        float peak;
        float stereoLevel;

        // The audio thread's: of the left and right channels' difference, and of the two on average
        double differenceEnergy;
        double channelEnergy;

        public CaptureRecorder(int sampleRate)
        {
            SampleRate = sampleRate;
            samples = new float[(long)SignalSeconds * sampleRate];
        }

        public int SampleRate { get; }

        public int Length { get { return samples.Length; } }

        public ECaptureState State { get { return (ECaptureState)Volatile.Read(ref state); } }

        /// <summary>Why the last attempt ended early, if it did.</summary>
        public ECaptureProblem Problem { get { return (ECaptureProblem)Volatile.Read(ref problem); } }

        /// <summary>How far the last attempt got before its problem, in samples.</summary>
        public long ProblemPosition { get { return Volatile.Read(ref problemPosition); } }

        /// <summary>The samples recorded so far (also the project position reached).</summary>
        public int Recorded { get { return Volatile.Read(ref recorded); } }

        /// <summary>The project position of the first block recorded: before 0 if the DAW starts early.</summary>
        public long StartPosition { get { return Volatile.Read(ref startPosition); } }

        /// <summary>The most a block's position differed from the samples counted, in samples.</summary>
        public long LargestPositionError { get { return Volatile.Read(ref largestPositionError); } }

        /// <summary>The highest level recorded (1 is full scale).</summary>
        public float Peak { get { return Volatile.Read(ref peak); } }

        /// <summary>
        /// How stereo the sound is: the level of the difference between left and right (the right isn't recorded) relative to
        /// the sound's own. 0 is mono, and about 1.4 is two unrelated sounds.
        /// </summary>
        public float StereoLevel { get { return Volatile.Read(ref stereoLevel); } }

        /// <summary>The recording, once it's complete.</summary>
        public float[] GetSamples()
        {
            if (State != ECaptureState.Complete)
                throw new InvalidOperationException("The capture isn't complete");

            return samples;
        }

        /// <summary>
        /// Takes a block of audio, on the audio thread.
        /// </summary>
        /// <param name="position">The project position of the block's first sample.</param>
        public void Process(ReadOnlySpan<float> left, ReadOnlySpan<float> right, long position, bool isPlaying)
        {
            if (state == (int)ECaptureState.Complete)
                return;

            if (state == (int)ECaptureState.Recording)
            {
                if (!isPlaying)
                {
                    Restart(ECaptureProblem.Stopped);

                    return;
                }

                long error = Math.Abs(position - recorded);

                if (error <= MaxPositionError)
                {
                    if (error > largestPositionError)
                        Volatile.Write(ref largestPositionError, error);

                    Record(left, right);

                    return;
                }

                // Perhaps back to the start, so this block may begin the next attempt
                Restart(ECaptureProblem.Jumped);
            }

            if (!isPlaying || (position > (long)(MaxStartSeconds * SampleRate)) || (position + left.Length <= 0))
                return;

            Begin(position);

            // The part before the project's start, if any, isn't recorded
            int skip = (int)Math.Max(0, -position);

            Record(left.Slice(skip), right.Slice(skip));
        }

        void Restart(ECaptureProblem reason)
        {
            Volatile.Write(ref problemPosition, recorded);
            Volatile.Write(ref problem, (int)reason);
            Volatile.Write(ref state, (int)ECaptureState.Waiting);
        }

        void Begin(long position)
        {
            int missing = (int)Math.Max(0, position);

            // An earlier attempt may have left something there
            samples.AsSpan(0, missing).Clear();

            Volatile.Write(ref startPosition, position);
            Volatile.Write(ref largestPositionError, 0);
            Volatile.Write(ref peak, 0);
            Volatile.Write(ref stereoLevel, 0);

            differenceEnergy = 0;
            channelEnergy = 0;

            Volatile.Write(ref recorded, missing);
            Volatile.Write(ref state, (int)ECaptureState.Recording);
        }

        void Record(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
        {
            int count = Math.Min(left.Length, samples.Length - recorded);

            left.Slice(0, count).CopyTo(samples.AsSpan(recorded));

            float newPeak = peak;

            for (int i = 0; i < count; i++)
            {
                newPeak = Math.Max(newPeak, Math.Abs(left[i]));

                float difference = left[i] - right[i];

                differenceEnergy += difference * difference;
                channelEnergy += ((left[i] * left[i]) + (right[i] * right[i])) * 0.5f;
            }

            Volatile.Write(ref peak, newPeak);
            Volatile.Write(ref stereoLevel, (channelEnergy > 0) ? (float)Math.Sqrt(differenceEnergy / channelEnergy) : 0);
            Volatile.Write(ref recorded, recorded + count);

            // Last: it hands the samples over to whoever reads them
            if (recorded == samples.Length)
                Volatile.Write(ref state, (int)ECaptureState.Complete);
        }
    }
}
