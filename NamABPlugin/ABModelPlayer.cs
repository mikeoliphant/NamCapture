// SPDX-FileCopyrightText: 2026 Mike Oliphant <oliphant@nostatic.org>
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.IO;
using System.Threading;
using AudioPlugSharp;

namespace NamCapture
{
    /// <summary>
    /// Runs a model, and loads it from its file: again when the file changes, or the sample rate. Going from one model to
    /// another, the old one fades out before the new one fades in.
    /// </summary>
    public class ABModelPlayer
    {
        readonly object loadLock = new();

        volatile ABModel loaded;
        volatile string problem;

        // The audio thread's: what it runs now, which follows what is loaded
        ABModel running;

        // What was last loaded, or tried
        (string Path, DateTime Time, long Length, int SampleRate, int MaxBlockSize) tried;

        // What the file was at the last check: only loaded once it's the same twice, so not while it's being written
        (string Path, DateTime Time, long Length) seen;

        long modelNumber;

        // How long a model that was paused runs before it's used: it still has what was played before the pause. More than any
        // model of nam-cpu-trainer looks back.
        const float WarmUpSeconds = 0.25f;

        int samplesToWarmUp;

        /// <summary>The model that runs, or is about to, or null.</summary>
        public ABModel Model { get { return loaded; } }

        /// <summary>Why the file chosen can't be used, or null.</summary>
        public string Problem { get { return problem; } }

        /// <summary>Changes with each model loaded.</summary>
        public long ModelNumber { get { return Volatile.Read(ref modelNumber); } }

        // ---- timer thread ----

        /// <summary>
        /// Loads the file if it isn't loaded yet, or has changed. Without one there (a model still being trained), the last one
        /// stays.
        /// </summary>
        public void Update(string path, int sampleRate, int maxBlockSize, float quality)
        {
            // The timer can call again while a model loads
            if (!Monitor.TryEnter(loadLock))
                return;

            try
            {
                if ((sampleRate <= 0) || (maxBlockSize <= 0))
                    return;

                // It can't run at another sample rate
                if ((loaded != null) && (sampleRate != tried.SampleRate))
                    loaded = null;

                if (string.IsNullOrEmpty(path))
                    return;

                FileInfo file = new FileInfo(path);

                if (!file.Exists)
                {
                    if (loaded == null)
                        problem = "Not there, or not trained yet: " + path;

                    return;
                }

                (string, DateTime, long) current = (path, file.LastWriteTimeUtc, file.Length);
                bool isSettled = current == seen;

                seen = current;

                var wanted = (path, file.LastWriteTimeUtc, file.Length, sampleRate, maxBlockSize);

                if (!isSettled || (wanted == tried))
                    return;

                tried = wanted;

                Load(path, sampleRate, maxBlockSize, quality);
            }
            catch (Exception ex)
            {
                // Such as a path that isn't one
                problem = "Couldn't look at the model: " + ex.Message;
            }
            finally
            {
                Monitor.Exit(loadLock);
            }
        }

        void Load(string path, int sampleRate, int maxBlockSize, float quality)
        {
            try
            {
                ABModel model = ABModel.Load(path, sampleRate, maxBlockSize, quality);

                Interlocked.Increment(ref modelNumber);

                loaded = model;
                problem = null;

                Logger.Log($"A/B: loaded {path}: {model.SampleRate} Hz, delay {model.DelaySamples?.ToString() ?? "unknown"} samples at {sampleRate} Hz");
            }
            catch (Exception ex)
            {
                Logger.Log($"A/B: couldn't load {path}: {ex}");

                // Not the old one: it isn't the one chosen
                loaded = null;
                problem = (ex is NotSupportedException) ? ex.Message : "Couldn't load it: the file is damaged, or not a type of model that is supported";
            }
        }

        // ---- audio thread ----

        /// <summary>
        /// Runs the model, at a quality from 0 to 1 if it's a packed one. False without a model, or while it's paused, which takes
        /// no processor time.
        /// </summary>
        public bool Process(ReadOnlySpan<float> input, Span<float> output, float quality, int sampleRate, bool isPaused)
        {
            ABModel next = isPaused ? null : loaded;

            if (isPaused)
                samplesToWarmUp = (int)(WarmUpSeconds * sampleRate);

            if (running == next)
            {
                running?.Process(input, output, quality);

                return running != null;
            }

            if (running != null)
            {
                running.Process(input, output, quality);
                running = null;

                Fade(output, 1, 0);

                return true;
            }

            if (samplesToWarmUp > 0)
            {
                next.Process(input, output, quality);

                samplesToWarmUp -= input.Length;

                return false;
            }

            running = next;
            running.Process(input, output, quality);

            Fade(output, 0, 1);

            return true;
        }

        static void Fade(Span<float> samples, float from, float to)
        {
            float step = (to - from) / samples.Length;

            for (int i = 0; i < samples.Length; i++)
                samples[i] *= from + (step * (i + 1));
        }
    }
}
