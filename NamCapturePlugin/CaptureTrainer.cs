using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using AudioPlugSharp;
using NamTrainerShared;

namespace NamCapture
{
    /// <summary>
    /// Trains models on captures, with nam-cpu-trainer, and keeps the training settings. It belongs to the plugin, so
    /// training goes on with the editor closed.
    ///
    /// Training is started by the plugin's timer thread or the editor: hold <see cref="Lock"/> around everything that uses
    /// the runner.
    /// </summary>
    public class CaptureTrainer
    {
        /// <summary>The sample rate of NAM's training signal, and what players expect of a model.</summary>
        public const int StandardSampleRate = 48000;

        readonly string settingsPath = SettingsFolder.FilePath("CaptureOptions.json");

        public CaptureTrainer()
        {
            // The first time, as the trainer's GUI has it: it may know where the trainer and the training signal are
            Options = LoadOptions(settingsPath) ?? LoadOptions(SettingsFolder.FilePath("GuiOptions.json")) ?? new GuiOptions();

            Options.TrainerPath = TrainerFinder.FindNewest(Options.TrainerPath, Path.GetDirectoryName(typeof(CaptureTrainer).Assembly.Location)) ?? "";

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

        public void SaveOptions()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(settingsPath));

                Options.Save(settingsPath);
            }
            catch (Exception ex)
            {
                Logger.Log($"Couldn't save {settingsPath}: {ex.Message}");
            }
        }

        /// <summary>What is missing for training, or null if it can start.</summary>
        public string FindProblem()
        {
            if (!File.Exists(Options.InputPath))
                return "Select or download the training signal to train a model.";

            if (!File.Exists(Options.TrainerPath))
                return "Select the nam-cpu-trainer program to train a model.";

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

            if (!HasRun)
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
