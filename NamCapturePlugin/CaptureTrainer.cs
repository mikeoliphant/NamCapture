// SPDX-FileCopyrightText: 2026 Mike Oliphant <oliphant@nostatic.org>
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AudioPlugSharp;
using NamTrainerShared;

namespace NamCapture
{
    /// <summary>
    /// Trains models on captures, with nam-cpu-trainer, and has the training settings. It belongs to the plugin, so
    /// training goes on with the editor closed.
    ///
    /// The settings are saved in the DAW project (<see cref="NamCaptureSaveState"/>). A new copy of the plugin starts with those of
    /// the trainer's GUI, if the user has any, and only changes them when asked to (<see cref="SaveAsDefaults"/>).
    ///
    /// Training is started by the plugin's timer thread or the editor: hold <see cref="Lock"/> around everything that uses
    /// the runner.
    /// </summary>
    public class CaptureTrainer
    {
        /// <summary>The sample rate of NAM's training signal, and what players expect of a model.</summary>
        public const int StandardSampleRate = 48000;

        // The trainer GUI's settings
        static readonly string defaultsPath = SettingsFolder.FilePath("GuiOptions.json");

        public CaptureTrainer()
        {
            // As the trainer's GUI has it: it may know where the trainer and the training signal are
            Options = LoadOptions(defaultsPath) ?? new GuiOptions();

            Options.TrainerPath = TrainerFinder.FindNewest(Options.TrainerPath, Path.GetDirectoryName(typeof(CaptureTrainer).Assembly.Location)) ?? "";

            // Without one, the one downloaded before
            string downloadedPath = Path.Combine(CaptureFolder.Main, SignalDownload.FileName);

            if (!File.Exists(Options.InputPath) && File.Exists(downloadedPath))
                Options.InputPath = downloadedPath;

            Metadata = new Dictionary<string, string>(Options.Metadata);

            // The DAW comes first
            Runner.Priority = ProcessPriorityClass.BelowNormal;
        }

        public object Lock { get; } = new();

        public GuiOptions Options { get; }

        /// <summary>The metadata for the models trained (see <see cref="TrainingOptionsRow.Metadata"/>).</summary>
        public Dictionary<string, string> Metadata { get; set; }

        public TrainerRunner Runner { get; } = new();

        /// <summary>Whether the training signal is being converted to the capture's sample rate, to train after that.</summary>
        public bool IsPreparing { get; private set; }

        /// <summary>Whether it's working on a model now. For any thread, without <see cref="Lock"/>.</summary>
        public bool IsTraining { get { return IsPreparing || Runner.IsProcessRunning; } }

        /// <summary>Whether there is a run to show: training now, or finished on the last capture.</summary>
        public bool HasRun { get; private set; }

        /// <summary>Why training couldn't start, or null.</summary>
        public string Problem { get; private set; }

        static GuiOptions LoadOptions(string path)
        {
            try
            {
                return File.Exists(path) ? GuiOptions.Load(path) : null;
            }
            catch (Exception ex)
            {
                Logger.Log($"Couldn't read {path}: {ex.Message}");

                return null;
            }
        }

        /// <summary>
        /// Saves the settings that aren't about one capture to the trainer GUI's, which new copies of the plugin start with. The
        /// GUI's others stay as they are, such as its metadata. Throws if the file can't be written.
        /// </summary>
        public void SaveAsDefaults()
        {
            // As it is now: the GUI may have changed it since
            GuiOptions defaults = LoadOptions(defaultsPath) ?? new GuiOptions();

            lock (Lock)
            {
                // Not in place of files that may be there
                if (File.Exists(Options.TrainerPath))
                    defaults.TrainerPath = Options.TrainerPath;

                if (File.Exists(Options.InputPath))
                    defaults.InputPath = Options.InputPath;

                defaults.Channels = Options.Channels;
                defaults.Epochs = Options.Epochs;
                defaults.TrainOn = Options.TrainOn;
                defaults.WarnSampleRate = Options.WarnSampleRate;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(defaultsPath));

            defaults.Save(defaultsPath);
        }

        /// <summary>Puts the settings in the plugin's state, for the DAW project.</summary>
        public void SaveTo(NamCaptureSaveState state)
        {
            lock (Lock)
            {
                state.TrainerPath = Options.TrainerPath;
                state.SignalPath = Options.InputPath;
                state.Channels = Options.Channels;
                state.Epochs = Options.Epochs;
                state.TrainOn = Options.TrainOn;
                state.WarnSampleRate = Options.WarnSampleRate;
                state.LatestModelPath = LatestModelPath;

                state.Metadata = Metadata.Select(m => new SavedMetadata { Key = m.Key, Value = NamCaptureSaveState.ToValidText(m.Value) }).ToList();
            }
        }

        /// <summary>
        /// Takes the settings from a DAW project. Files that aren't there (it may be another computer's project) stay as they are.
        /// </summary>
        public void RestoreFrom(NamCaptureSaveState state)
        {
            // Saved before projects had the settings
            if (state.Channels == null)
                return;

            lock (Lock)
            {
                if (File.Exists(state.TrainerPath))
                    Options.TrainerPath = state.TrainerPath;

                if (File.Exists(state.SignalPath))
                    Options.InputPath = state.SignalPath;

                if (!string.IsNullOrEmpty(state.LatestModelPath))
                    SetLatestModel(state.LatestModelPath);

                Options.Channels = state.Channels;
                Options.Epochs = Math.Max(state.Epochs, 1);
                Options.TrainOn = state.TrainOn ?? "auto";
                Options.WarnSampleRate = state.WarnSampleRate;

                Dictionary<string, string> metadata = new Dictionary<string, string>();

                foreach (SavedMetadata saved in state.Metadata ?? new())
                {
                    if (!string.IsNullOrEmpty(saved.Key) && !string.IsNullOrEmpty(saved.Value))
                        metadata[saved.Key] = saved.Value;
                }

                Metadata = metadata;
            }
        }

        /// <summary>The model trained last, or being trained (the file is there once that's done), or null.</summary>
        public string LatestModelPath { get; private set; }

        /// <summary>Called when <see cref="LatestModelPath"/> has changed, with <see cref="Lock"/> held.</summary>
        public Action LatestModelChanged { get; set; }

        void SetLatestModel(string path)
        {
            LatestModelPath = path;

            LatestModelChanged?.Invoke();
        }

        /// <summary>What is missing for training, or null if it can start.</summary>
        public string FindProblem()
        {
            if (!File.Exists(Options.InputPath))
                return "Select or download the training signal to train a model.";

            if (!File.Exists(Options.TrainerPath))
                return "Select or get the nam-cpu-trainer program to train a model.";

            return null;
        }

        /// <summary>Trains on a capture. If it can't, <see cref="Problem"/> says why.</summary>
        public void Start(CaptureResult capture)
        {
            lock (Lock)
            {
                if (Runner.IsRunning || IsPreparing)
                    return;

                HasRun = false;
                Problem = FindProblem();

                if (Problem != null)
                    return;

                Options.OutputPath = capture.Path;

                // The settings can be changed while the signal is converted
                GuiOptions options = Options.Clone();

                Dictionary<string, string> metadata = new Dictionary<string, string>(Metadata);

                // Without one, the metadata's own goes
                if (capture.Name != "")
                    metadata["name"] = capture.Name;

                int? signalRate = WavFile.ReadSampleRate(options.InputPath);

                // One that can't be read is the trainer's to complain about
                if ((signalRate == null) || (signalRate == capture.SampleRate))
                {
                    StartRunner(options, metadata);

                    return;
                }

                IsPreparing = true;

                Task.Run(() => PrepareAndStart(options, metadata, capture.SampleRate));
            }
        }

        void PrepareAndStart(GuiOptions options, Dictionary<string, string> metadata, int sampleRate)
        {
            string problem = null;

            try
            {
                options.InputPath = ResampledSignal.Get(options.InputPath, sampleRate, CaptureFolder.Main);
            }
            catch (Exception ex)
            {
                Logger.Log("Converting the training signal failed: " + ex);

                problem = $"Couldn't convert the training signal to {sampleRate} Hz: {ex.Message}";
            }

            lock (Lock)
            {
                IsPreparing = false;
                Problem = problem;

                if (problem == null)
                    StartRunner(options, metadata);
            }
        }

        // With the lock held
        void StartRunner(GuiOptions options, Dictionary<string, string> metadata)
        {
            try
            {
                CaptureFolder.KeepOldModel(options.OutputPath);
            }
            catch (Exception ex)
            {
                Problem = "Couldn't rename the last model, to keep it: " + ex.Message;

                return;
            }

            HasRun = Runner.Start(ETrainerRun.Train, options, metadata);

            if (HasRun)
                SetLatestModel(Runner.ModelPath);
            else
                Problem = Runner.LogLines[^1];
        }

        /// <summary>Forgets the last run, for a new capture.</summary>
        public void Clear()
        {
            lock (Lock)
            {
                if (Runner.IsRunning || IsPreparing)
                    return;

                HasRun = false;
                Problem = null;
            }
        }
    }
}
