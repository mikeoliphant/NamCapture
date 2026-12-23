using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using AudioPlugSharp;
using NamTrainerShared;
using UILayout;

namespace NamCapture
{
    /// <summary>
    /// The plugin's editor: what to do, and how capturing and training are going. It only shows the plugin's state, so
    /// it can be closed and opened at any time.
    /// </summary>
    public class CaptureInterface : Dock
    {
        // Often enough to look live, without making strings every frame
        const float UpdateSeconds = 0.1f;

        // Quieter than this, nothing much came through the chain (-60 dB)
        const float SilentPeak = 0.001f;

        // Left and right the same, to within rounding in the plugins before this one
        const float MonoDifference = 0.0001f;

        const int MaxNameLength = 80;

        readonly NamCapturePlugin plugin;
        readonly CaptureTrainer trainer;

        readonly FittedTextBlock statusText;
        readonly FittedTextBlock detailText;
        readonly FittedTextBlock warningText;
        readonly FittedTextBlock transportText;
        readonly LevelBar progressBar;
        readonly TextBox nameBox;
        readonly TextButton captureButton;
        readonly TextButton trainButton;

        readonly FileRow signalRow;
        readonly FileDragHandle dragHandle;
        readonly TextButton downloadButton;
        readonly FileRow trainerRow;
        readonly TrainingOptionsRow optionsRow;
        readonly SummaryPanel summaryPanel;
        readonly GraphPanel graphPanel;
        readonly LogPanel logPanel;
        readonly TabPanel tabPanel;
        readonly TabPanelTab logTab;

        // The trainer's output, copied: the plugin's timer thread can start a run, which clears the runner's own
        readonly List<string> logLines = new();

        // Whether the log's tab was showing when last checked
        bool logShown;

        float secondsToUpdate;

        // The training signal's path when it was last looked for, and whether it was there
        string checkedSignalPath;
        bool haveSignal;

        public CaptureInterface(NamCapturePlugin plugin)
        {
            this.plugin = plugin;

            trainer = plugin.Trainer;

            UITheme theme = Layout.Current.Theme;

            BackgroundColor = theme.Background;

            VerticalStack stack = new VerticalStack()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
                Padding = new LayoutPadding(12),
                ChildSpacing = 8
            };
            Children.Add(stack);

            stack.Children.Add(Line("1. Put this plugin after the plugins you want to capture."));
            stack.Children.Add(Line("2. Put NAM's training signal on this track, at the very start of the project."));
            stack.Children.Add(Line("3. Click Capture, then render the project, or play it from the start. A model is then trained."));

            GuiOptions options = trainer.Options;

            stack.Children.Add(signalRow = new FileRow("Training signal:", options.InputPath, "Wave Files", "wav"));
            stack.Children.Add(trainerRow = new FileRow("Trainer:", options.TrainerPath, "nam-cpu-trainer", OperatingSystem.IsWindows() ? "exe" : "*"));

            signalRow.Children.Add(downloadButton = new TextButton("Download")
            {
                VerticalAlignment = EVerticalAlignment.Center,
                ToolTip = "Download NAM's standard training signal (27 MB) to the NamCapture folder",
                ClickAction = DownloadOrCancel
            });

            // Where files can't be dragged out, the signal is put on the track by hand
            if (Layout.Current.CanDragFiles)
            {
                signalRow.Children.Add(dragHandle = new FileDragHandle("Drag to Track")
                {
                    ToolTip = "Drag this to the start of the track to put the training signal there"
                });
            }

            signalRow.ChangedAction = ReadPaths;
            trainerRow.ChangedAction = ReadPaths;

            stack.Children.Add(optionsRow = new TrainingOptionsRow(options, trainer.Metadata, OptionsChanged));

            progressBar = new LevelBar()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                Margin = new LayoutPadding(0, 8)
            };
            stack.Children.Add(progressBar);

            stack.Children.Add(statusText = Line(""));
            stack.Children.Add(detailText = Line(""));
            stack.Children.Add(warningText = Line(""));

            detailText.TextColor = theme.MutedText;
            warningText.TextColor = theme.Warning;

            HorizontalStack buttonStack = new HorizontalStack()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                ChildSpacing = 10
            };
            stack.Children.Add(buttonStack);

            buttonStack.Children.Add(new TextBlock("Name:")
            {
                VerticalAlignment = EVerticalAlignment.Center
            });

            buttonStack.Children.Add(nameBox = new TextBox(MaxNameLength)
            {
                HorizontalAlignment = EHorizontalAlignment.Left,
                DesiredWidth = 400,
                Prompt = "Name",
                ToolTip = "What you're capturing, such as the amp: names the capture's folder and the model"
            });

            nameBox.SetText(plugin.CaptureName);

            buttonStack.Children.Add(captureButton = new TextButton("Capture")
            {
                ClickAction = CaptureOrCancel
            });

            // Again on the last capture, or if training couldn't start by itself
            buttonStack.Children.Add(trainButton = new TextButton("Train")
            {
                Visible = false,
                ClickAction = TrainOrStop
            });

            // Takes the rest of the row, to have the button after it at the right edge
            buttonStack.Children.Add(new Dock()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch
            });

            buttonStack.Children.Add(new TextButton("About")
            {
                ClickAction = ShowAbout
            });

            stack.Children.Add(summaryPanel = new SummaryPanel());

            // The first tab is the one shown at first
            stack.Children.Add(tabPanel = new TabPanel());

            // The tabs have an outline already
            tabPanel.AddTab("Graph", graphPanel = new GraphPanel()
            {
                VerticalAlignment = EVerticalAlignment.Stretch,
                BorderColor = UIColor.Transparent,
                ContentPadding = new LayoutPadding(0)
            });

            logTab = tabPanel.AddTab("Log", logPanel = new LogPanel());

            // For finding out how DAWs report the position
            stack.Children.Add(transportText = Line(""));

            transportText.TextColor = theme.MutedText;
            transportText.TextFont = theme.SmallFont;

            // Training may have gone on, or finished, while the editor was closed
            lock (trainer.Lock)
            {
                UpdateRunner();

                if (trainer.HasRun)
                    ShowTrainingProgress();

                CopyLog();
            }

            ShowState();
        }

        // Stretched, so its layout doesn't depend on the text
        static FittedTextBlock Line(string text)
        {
            return new FittedTextBlock()
            {
                Text = text,
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                RequestTextWidth = false
            };
        }

        /// <summary>Called every frame.</summary>
        public void Update(float secondsElapsed)
        {
            if ((dragHandle != null) && dragHandle.TakeDrag())
                DragSignal();

            // The list only has its size once it's shown, and needs it to scroll to the end
            if (logShown != (tabPanel.ActiveTab == logTab))
            {
                logShown = !logShown;

                if (logShown)
                    logPanel.ShowEnd(logLines);
            }

            secondsToUpdate -= secondsElapsed;

            if (secondsToUpdate > 0)
                return;

            secondsToUpdate = UpdateSeconds;

            ShowState();
        }

        void ShowAbout()
        {
            Layout.Current.ShowPopup(new AboutDialog(plugin.PluginName, typeof(CaptureInterface).Assembly, "https://github.com/mikeoliphant/nam-capture-plugin",
                "Trains with nam-cpu-trainer: https://github.com/mikeoliphant/nam-cpu-trainer"));
        }

        /// <summary>Takes what was typed in, entered or not.</summary>
        public void ReadSettings()
        {
            ReadPaths();
            ReadName();

            optionsRow.ReadEpochs(showError: false);
        }

        void DownloadOrCancel()
        {
            if (plugin.SignalDownload.IsRunning)
                plugin.SignalDownload.Cancel();
            else
                plugin.SignalDownload.Start(CaptureFolder.Main);

            ShowState();
        }

        // The row's buttons: the download's progress, and dragging to the track once there is a training signal
        void ShowSignal()
        {
            SignalDownload download = plugin.SignalDownload;

            if (download.TakeResult(out string path, out string error))
            {
                if (path != null)
                {
                    signalRow.FilePath = path;
                    checkedSignalPath = null;

                    ReadPaths();
                }
                else if (error != null)
                {
                    Layout.Current.ShowContinuePopup("Couldn't download the training signal: " + error + "\nYou can also get it from the NAM project, and select it here.");
                }
            }

            // Only when the path changes: on a network drive, looking can take long
            string signalPath = signalRow.FilePath;

            if (signalPath != checkedSignalPath)
            {
                checkedSignalPath = signalPath;
                haveSignal = File.Exists(signalPath);
            }

            ShowButton(downloadButton, download.IsRunning ? $"Cancel ({download.Percent}%)" : "Download", true);

            if ((dragHandle != null) && (dragHandle.Visible != haveSignal))
            {
                dragHandle.Visible = haveSignal;

                UpdateContentLayout();
            }
        }

        void DragSignal()
        {
            ReadPaths();

            string path = trainer.Options.InputPath;

            if (!File.Exists(path))
            {
                // It was there before: look again, to hide the button
                checkedSignalPath = null;

                Layout.Current.ShowContinuePopup("The training signal's file isn't there anymore.");

                return;
            }

            Layout.Current.DragFiles(path);
        }

        void ReadName()
        {
            plugin.CaptureName = nameBox.GetText().Trim();
        }

        void ReadPaths()
        {
            trainer.Options.InputPath = signalRow.FilePath;
            trainer.Options.TrainerPath = trainerRow.FilePath;

            trainer.SaveOptions();
        }

        void OptionsChanged()
        {
            trainer.Metadata = optionsRow.Metadata;

            trainer.SaveOptions();
        }

        void TrainOrStop()
        {
            lock (trainer.Lock)
            {
                if (trainer.Runner.IsRunning)
                {
                    trainer.Runner.Stop();
                }
                else if ((plugin.Result != null) && !trainer.IsPreparing)
                {
                    ReadPaths();

                    if (!optionsRow.ReadEpochs(showError: true))
                        return;

                    trainer.Start(plugin.Result);
                }
            }

            ShowState();
        }

        void CaptureOrCancel()
        {
            if (plugin.Recorder == null)
            {
                ReadPaths();

                // Now, as training starts by itself once the capture is done
                if (!optionsRow.ReadEpochs(showError: true))
                    return;

                if (trainer.Options.WarnSampleRate && IsOtherSampleRate())
                    ShowSampleRatePopup();
                else
                    plugin.StartCapture();
            }
            else
            {
                plugin.CancelCapture();
            }

            ShowState();
        }

        // The model gets the project's rate, and most players only expect 48 kHz
        bool IsOtherSampleRate()
        {
            return (plugin.SampleRate > 0) && (plugin.SampleRate != CaptureTrainer.StandardSampleRate);
        }

        static string FormatRate(int sampleRate)
        {
            return (sampleRate / 1000.0).ToString("0.###", CultureInfo.InvariantCulture) + " kHz";
        }

        void ShowSampleRatePopup()
        {
            string rate = FormatRate(plugin.SampleRate);

            VerticalStack textStack = new VerticalStack() { ChildSpacing = 4 };

            textStack.Children.Add(new TextBlock($"This project is at {rate}, so the model will be for {rate} too."));
            textStack.Children.Add(new TextBlock("NAM models are normally for 48 kHz, and many players assume it: this one won't sound right in them."));
            textStack.Children.Add(new TextBlock("For a normal model, cancel, and set the project to 48 kHz first."));

            InputDialog dialog = new InputDialog(textStack,
                new DialogInput
                {
                    Text = "Capture at " + rate,
                    Action = StartCapture,
                    CloseOnInput = true
                },
                new DialogInput
                {
                    Text = "Capture, Don't Show This Again",
                    Action = delegate
                    {
                        trainer.Options.WarnSampleRate = false;

                        trainer.SaveOptions();

                        StartCapture();
                    },
                    CloseOnInput = true
                },
                new DialogInput
                {
                    Text = "Cancel",
                    CloseOnInput = true,
                    IsPrimary = true,
                    IsCancel = true
                });

            Layout.Current.ShowPopup(dialog, closeOnOutsideClick: false, dimBehind: true);
        }

        void StartCapture()
        {
            plugin.StartCapture();

            ShowState();
        }

        ETrainerChanges UpdateRunner()
        {
            ETrainerChanges changes = trainer.Runner.Update();

            // The editor only has room for the last line
            if (changes.HasFlag(ETrainerChanges.Finished) && (trainer.Runner.ExitCode != 0))
                Logger.Log("Training failed:\n" + string.Join("\n", trainer.Runner.LogLines));

            return changes;
        }

        void CopyLog()
        {
            logLines.Clear();
            logLines.AddRange(trainer.Runner.LogLines);

            if (logShown)
                logPanel.ShowEnd(logLines);
        }

        void ShowState()
        {
            ShowSignal();

            // Always, as it's used when the capture is saved, which happens by itself
            ReadName();

            // The plugin's timer thread may start training
            lock (trainer.Lock)
            {
                ETrainerChanges changes = UpdateRunner();

                if (changes.HasFlag(ETrainerChanges.Log))
                    CopyLog();

                if (trainer.HasRun)
                {
                    if (changes.HasFlag(ETrainerChanges.Summary))
                        ShowTrainingProgress();

                    summaryPanel.SetElapsed(trainer.Runner.Elapsed);
                }

                // Once: the audio and timer threads can change it
                CaptureRecorder recorder = plugin.Recorder;

                bool training = trainer.Runner.IsRunning;
                bool preparing = trainer.IsPreparing;

                ShowButton(captureButton, (recorder == null) ? "Capture" : "Cancel", !training && !preparing);
                ShowButton(trainButton, training ? "Stop" : "Train", training || (!preparing && (recorder == null) && (plugin.Result != null)));

                if (preparing)
                    Show(1, $"Converting the training signal to {FormatRate(plugin.Result.SampleRate)}...", "", "");
                else if (training)
                    ShowTraining();
                else if (recorder != null)
                    ShowCapture(recorder);
                else
                    ShowIdle();
            }

            int sampleRate = plugin.SampleRate;

            transportText.Text = (sampleRate <= 0) ? "" :
                $"{(plugin.HostPlaying ? "Playing" : "Stopped")}, project position {plugin.HostPosition} ({FormatTime(plugin.HostPosition, sampleRate)}), {sampleRate} Hz";
        }

        void ShowButton(TextButton button, string text, bool visible)
        {
            if ((button.Text == text) && (button.Visible == visible))
                return;

            button.Text = text;
            button.Visible = visible;

            UpdateContentLayout();
        }

        void ShowTrainingProgress()
        {
            // A new run's rows make the panel taller: what's below it moves
            if (summaryPanel.Refresh(trainer.Runner.Summary))
                UpdateContentLayout();

            graphPanel.Refresh(trainer.Runner.Summary);
        }

        void ShowTraining()
        {
            if (trainer.Runner.StopRequested)
                Show(1, "Stopping after this epoch...", "", "");
            else
                Show(1, "Training on " + trainer.Options.OutputPath, "It goes on with this window closed, but closing the DAW ends it.", CaptureWarning(plugin.Result));
        }

        void ShowIdle()
        {
            CaptureResult result = plugin.Result;

            if (plugin.Error != null)
            {
                Show(0, plugin.Error, "", "");

                return;
            }

            if (result == null)
            {
                Show(0, "Ready", SampleRateNote(), "");

                return;
            }

            TrainerRunner runner = trainer.Runner;

            if (trainer.HasRun && (runner.ExitCode == 0))
            {
                Show(1, "Saved " + runner.ModelPath, runner.StopRequested ? "Stopped early: it has the best epoch so far." : "Trained on " + result.Path, CaptureWarning(result));

                return;
            }

            string warning = trainer.Problem ?? CaptureWarning(result);

            // The line before the exit code is the trainer's own message
            if (trainer.HasRun)
                warning = "Training failed: " + ((runner.LogLines.Count > 1) ? runner.LogLines[^2] : runner.LogLines[^1]);

            Show(1, "Saved " + result.Path,
                $"Peak {FormatDb(result.Peak)}, first block at {result.StartPosition}, largest position error {result.LargestPositionError}", warning);
        }

        string SampleRateNote()
        {
            return IsOtherSampleRate() ? $"The project is at {FormatRate(plugin.SampleRate)}, so the model will be for that, not NAM's usual 48 kHz." : "";
        }

        static string CaptureWarning(CaptureResult result)
        {
            if (result == null)
                return "";

            if (result.Peak < SilentPeak)
                return "The capture is silent, or nearly: is the training signal on this track?";

            if (result.LargestStereoDifference > MonoDifference)
                return "The plugins make stereo sound: only the left channel was captured.";

            return "";
        }

        void ShowCapture(CaptureRecorder recorder)
        {
            float progress = (float)recorder.Recorded / recorder.Length;

            switch (recorder.State)
            {
                case ECaptureState.Recording:
                    Show(progress, $"Recording: {FormatTime(recorder.Recorded, recorder.SampleRate)} of {FormatTime(recorder.Length, recorder.SampleRate)}",
                        $"Peak {FormatDb(recorder.Peak)}", "");
                    break;

                case ECaptureState.Complete:
                    Show(1, "Saving...", "", "");
                    break;

                default:
                    Show(0, "Waiting: render the project, or play it from the start", SampleRateNote(), ProblemText(recorder));
                    break;
            }
        }

        string ProblemText(CaptureRecorder recorder)
        {
            string time = FormatTime(recorder.ProblemPosition, recorder.SampleRate);

            switch (recorder.Problem)
            {
                case ECaptureProblem.Stopped:
                    return $"Playback stopped at {time}, before the end of the signal.";

                case ECaptureProblem.Jumped:
                    return $"Playback jumped at {time}. Is looping on?";

                default:
                    return plugin.HostPlaying ? "The project is playing, but not from the start." : "";
            }
        }

        void Show(float progress, string status, string detail, string warning)
        {
            progressBar.Value = progress;

            statusText.Text = status;
            detailText.Text = detail;
            warningText.Text = warning;
        }

        static string FormatTime(long samples, int sampleRate)
        {
            long seconds = Math.Abs(samples) / sampleRate;

            return $"{((samples < 0) ? "-" : "")}{seconds / 60}:{seconds % 60:00}";
        }

        static string FormatDb(float level)
        {
            return (level > 0) ? $"{20 * MathF.Log10(level):0.0} dB" : "silent";
        }
    }
}
