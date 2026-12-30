// SPDX-FileCopyrightText: 2026 Mike Oliphant <oliphant@nostatic.org>
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Threading;
using AudioPlugSharp;
using AudioPlugSharpUILayout;
using UILayout;

namespace NamCapture
{
    /// <summary>A saved capture, and what is worth knowing about it (see <see cref="CaptureRecorder"/>).</summary>
    public record CaptureResult(string Path, string Name, int SampleRate, long StartPosition, long LargestPositionError, float Peak, float StereoLevel);

    /// <summary>
    /// Goes after the plugins to capture, on a track with the training signal at the very start of the project. It passes the
    /// audio through, records it (<see cref="CaptureRecorder"/>) to a WAV file, and trains a NAM model on that
    /// (<see cref="CaptureTrainer"/>). Both belong to the plugin, not the editor, so they go on with the editor closed.
    /// </summary>
    public class NamCapturePlugin : AudioPluginUILayout
    {
        const int SaveCheckMilliseconds = 200;

        FloatAudioIOPort input;
        FloatAudioIOPort output;

        // The capture in progress, or the last one while it's being saved. Null when there is none.
        volatile CaptureRecorder recorder;

        // The host's transport, written by the audio thread for the editor to show
        long hostPosition;
        volatile bool hostPlaying;

        // Runs while there is a capture, to save it once it's complete, whether or not the editor is open
        Timer saveTimer;

        CaptureInterface captureInterface;

        public NamCapturePlugin()
        {
            Company = "Mike Oliphant";
            Website = "github.com/mikeoliphant";
            Contact = "contact@nostatic.org";
            PluginName = "NAM Capture";
            PluginCategory = "Fx";
            // The project's <Version>
            PluginVersion = typeof(NamCapturePlugin).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

            // Never change it once the plugin is released: projects find the plugin by it
            PluginID = "io.github.mikeoliphant.namcapture";

            SampleFormatsSupported = EAudioBitsPerSample.Bits32;

            EditorWidth = 1048;
            EditorHeight = 790;

            SaveStateData = new NamCaptureSaveState();

            Trainer.LatestModelChanged = delegate { abReceiver.LatestModelPath = Trainer.LatestModelPath; };
        }

        // For the A/B plugin, if there is one at the start of the chain
        readonly ABReceiver abReceiver = new();

        public CaptureTrainer Trainer { get; } = new();

        public SignalDownload SignalDownload { get; } = new();

        /// <summary>What the user calls the capture, or empty. Used when it's saved, so it can still change until then.</summary>
        public string CaptureName { get; set; } = "";

        /// <summary>The capture in progress, or null.</summary>
        public CaptureRecorder Recorder { get { return recorder; } }

        /// <summary>The last capture saved, or null.</summary>
        public CaptureResult Result { get; private set; }

        /// <summary>Why the last capture couldn't start or be saved, or null.</summary>
        public string Error { get; private set; }

        /// <summary>The host's sample rate, or 0 before it has given one.</summary>
        public int SampleRate { get; private set; }

        public long HostPosition { get { return Volatile.Read(ref hostPosition); } }

        public bool HostPlaying { get { return hostPlaying; } }

        public override void Initialize()
        {
            base.Initialize();

            InputPorts = new AudioIOPort[] { input = new FloatAudioIOPort("Stereo Input", EAudioChannelConfiguration.Stereo) };
            OutputPorts = new AudioIOPort[] { output = new FloatAudioIOPort("Stereo Output", EAudioChannelConfiguration.Stereo) };
        }

        public override void InitializeProcessing()
        {
            base.InitializeProcessing();

            SampleRate = (int)Math.Round(Host.SampleRate);

            abReceiver.Initialize(SampleRate, (int)Host.MaxAudioBufferSize);

            // A capture that isn't complete starts over at a new sample rate
            CaptureRecorder current = recorder;

            if ((current != null) && (current.State != ECaptureState.Complete) && (current.SampleRate != SampleRate))
                recorder = new CaptureRecorder(SampleRate);
        }

        // ---- saved in the project ----

        public override byte[] SaveState()
        {
            // What was typed but not yet entered too
            captureInterface?.ReadSettings();

            if (SaveStateData is NamCaptureSaveState state)
            {
                state.CaptureName = NamCaptureSaveState.ToValidText(CaptureName);

                Trainer.SaveTo(state);
            }

            return base.SaveState();
        }

        public override void RestoreState(byte[] stateData)
        {
            base.RestoreState(stateData);

            if ((stateData == null) || (SaveStateData is not NamCaptureSaveState state))
                return;

            CaptureName = state.CaptureName ?? "";

            Trainer.RestoreFrom(state);

            captureInterface?.ShowSettings();
        }

        // ---- audio thread ----

        public override void Process()
        {
            base.Process();

            Host.ProcessAllEvents();

            input.PassThroughTo(output);

            long position = Host.CurrentProjectSample;
            bool isPlaying = Host.IsPlaying;

            Volatile.Write(ref hostPosition, position);
            hostPlaying = isPlaying;

            recorder?.Process(input.GetAudioBuffer(0), input.GetAudioBuffer(1), position, isPlaying);

            abReceiver.IsTraining = Trainer.IsTraining;

            // Last: the output can be the same memory as the input
            abReceiver.Process(output.GetAudioBuffer(0), output.GetAudioBuffer(1), position, isPlaying);
        }

        // ---- UI thread ----

        /// <summary>Gets ready to capture: it starts when the project plays from its start.</summary>
        public void StartCapture()
        {
            if (recorder != null)
                return;

            Error = null;
            Result = null;

            Trainer.Clear();

            if (SampleRate <= 0)
            {
                Error = "The DAW hasn't started audio yet";

                return;
            }

            recorder = new CaptureRecorder(SampleRate);

            // Through a weak reference, so that a plugin removed from its track while it waits can still be collected (its
            // timer then stops too)
            saveTimer = new Timer(CheckComplete, new WeakReference<NamCapturePlugin>(this), SaveCheckMilliseconds, Timeout.Infinite);
        }

        public void CancelCapture()
        {
            // Too late once it's being saved
            if ((recorder == null) || (recorder.State == ECaptureState.Complete))
                return;

            recorder = null;

            saveTimer?.Dispose();
            saveTimer = null;
        }

        protected override UIElement CreateEditorUI()
        {
            return captureInterface = new CaptureInterface(this);
        }

        protected override void EditorUpdate(float secondsElapsed)
        {
            captureInterface?.Update(secondsElapsed);
        }

        protected override void EditorClosing()
        {
            // Keeps what was typed but not yet entered
            captureInterface?.ReadSettings();

            captureInterface = null;
        }

        // ---- timer thread ----

        static void CheckComplete(object state)
        {
            if (((WeakReference<NamCapturePlugin>)state).TryGetTarget(out NamCapturePlugin plugin))
                plugin.SaveIfComplete();
        }

        void SaveIfComplete()
        {
            CaptureRecorder current = recorder;

            // Canceled
            if (current == null)
                return;

            if (current.State != ECaptureState.Complete)
            {
                try
                {
                    saveTimer?.Change(SaveCheckMilliseconds, Timeout.Infinite);
                }
                catch (ObjectDisposedException)
                {
                    // Canceled just now
                }

                return;
            }

            try
            {
                string name = CaptureName;
                string path = CaptureFolder.CreateCapture(CaptureFolder.Main, name, DateTime.Now);

                WavFile.WriteMono(path, current.GetSamples(), current.SampleRate);

                Logger.Log($"Saved {path}: {current.Length} samples at {current.SampleRate} Hz, first block at {current.StartPosition}, " +
                    $"largest position error {current.LargestPositionError}, peak {current.Peak}, stereo level {current.StereoLevel}");

                Result = new CaptureResult(path, name, current.SampleRate, current.StartPosition, current.LargestPositionError, current.Peak, current.StereoLevel);
            }
            catch (Exception ex)
            {
                Logger.Log("Saving the capture failed: " + ex);

                Error = "Couldn't save the capture: " + ex.Message;
            }

            if (Result != null)
                Trainer.Start(Result);

            // Last, so the editor never sees nothing going on in between
            recorder = null;
        }
    }
}
