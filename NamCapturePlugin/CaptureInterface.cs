// SPDX-FileCopyrightText: 2026 Mike Oliphant <oliphant@nostatic.org>
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using System.Diagnostics;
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

        // How often to look for a newly installed trainer, while there is none
        const float FindTrainerSeconds = 2;

        // How long the button says that the defaults were saved
        const float ShowSavedSeconds = 2;

        // Wide enough for either of the button's texts, so it doesn't change size
        const float SaveDefaultsWidth = 162;

        const string TrainerDownloadUrl = "https://github.com/mikeoliphant/nam-cpu-trainer/releases/latest";

        const string SaveDefaultsText = "Save as Default";

        // Quieter than this, nothing much came through the chain (-60 dB)
        const float SilentPeak = 0.001f;

        // Left and right the same, or nearly enough not to matter (-60 dB)
        const float MonoLevel = 0.001f;

        // Up to this (-30 dB), the left channel has nearly all of the sound: a good model's own error is about as large
        const float SlightStereoLevel = 0.0316f;

        const int MaxNameLength = 80;

        const float LogoHeight = 112;

        // Lines up the file rows' boxes
        const float FileLabelWidth = 220;

        // Room for the name and all the lines under it, so nothing below moves when a line comes or goes
        const float HeaderHeight = 116;

        // Capture and Train: the same with any of their texts, so nothing moves when they change
        const float ActionButtonWidth = 100;

        readonly NamCapturePlugin plugin;
        readonly CaptureTrainer trainer;

        readonly FittedTextBlock statusText;
        readonly FittedTextBlock detailText;
        readonly FittedTextBlock warningText;
        readonly FittedTextBlock transportText;
        readonly LevelBar progressBar;
        readonly TextBox nameBox;
        readonly ActionButton captureButton;
        readonly TextButton trainButton;

        readonly FileRow signalRow;
        readonly FileDragHandle dragHandle;
        readonly TextButton downloadButton;
        readonly FileRow trainerRow;
        readonly TextButton getTrainerButton;
        readonly TrainingOptionsRow optionsRow;
        readonly TextButton saveDefaultsButton;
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

        // The same for the trainer
        string checkedTrainerPath;
        bool haveTrainer;

        float secondsToFindTrainer;

        // Above 0 while the button says that the defaults were saved
        float secondsShowingSaved;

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

            HorizontalStack header = new HorizontalStack()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Top,
                DesiredHeight = HeaderHeight,
                ChildSpacing = 20
            };
            stack.Children.Add(new Section(header));

            header.Children.Add(new LogoButton(LogoHeight)
            {
                ToolTip = "About " + plugin.PluginName,
                ClickAction = ShowAbout
            });

            VerticalStack captureStack = new VerticalStack()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
                ChildSpacing = 4
            };
            header.Children.Add(captureStack);

            header.Children.Add(HelpButtons());

            HorizontalStack nameStack = new HorizontalStack()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Top,
                ChildSpacing = 10
            };
            captureStack.Children.Add(nameStack);

            nameStack.Children.Add(new TextBlock("Capture name:")
            {
                VerticalAlignment = EVerticalAlignment.Center
            });

            nameStack.Children.Add(nameBox = new TextBox(MaxNameLength)
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Center,
                Prompt = "Capture name",
                ToolTip = "What you're capturing, such as the amp: names the capture's folder and the model"
            });

            nameBox.SetText(plugin.CaptureName);

            nameStack.Children.Add(captureButton = new ActionButton("Capture", "Cancel")
            {
                VerticalAlignment = EVerticalAlignment.Stretch,
                DesiredWidth = ActionButtonWidth,
                ClickAction = CaptureOrCancel
            });

            // Again on the last capture, or if training couldn't start by itself
            nameStack.Children.Add(trainButton = new TextButton("Train")
            {
                VerticalAlignment = EVerticalAlignment.Stretch,
                DesiredWidth = ActionButtonWidth,
                Visible = false,
                ClickAction = TrainOrStop
            });

            // The room left under the name, with the status centered in it
            Dock statusDock = new Dock()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch
            };
            captureStack.Children.Add(statusDock);

            VerticalStack statusStack = new VerticalStack()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Center,
                ChildSpacing = 4
            };
            statusDock.Children.Add(statusStack);

            statusStack.Children.Add(statusText = Line(""));

            statusStack.Children.Add(progressBar = new LevelBar()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch
            });

            statusStack.Children.Add(detailText = Line(""));
            statusStack.Children.Add(warningText = Line(""));

            detailText.TextColor = theme.MutedText;
            detailText.TextFont = theme.SmallFont;
            warningText.TextColor = theme.Warning;
            warningText.TextFont = theme.SmallFont;

            GuiOptions options = trainer.Options;

            VerticalStack settingsStack = new VerticalStack()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                ChildSpacing = 8
            };
            stack.Children.Add(new Section(settingsStack));

            settingsStack.Children.Add(signalRow = new FileRow("Training signal:", options.InputPath, "Wave Files", "wav") { LabelWidth = FileLabelWidth });
            settingsStack.Children.Add(trainerRow = new FileRow("Trainer:", options.TrainerPath, "nam-cpu-trainer", OperatingSystem.IsWindows() ? "exe" : "*") { LabelWidth = FileLabelWidth });

            signalRow.Children.Add(downloadButton = new TextButton("Download")
            {
                VerticalAlignment = EVerticalAlignment.Stretch,
                ToolTip = "Download NAM's standard training signal (27 MB) to the NAM Capture folder",
                ClickAction = DownloadOrCancel
            });

            // Where files can't be dragged out, the signal is put on the track by hand
            if (Layout.Current.CanDragFiles)
            {
                signalRow.Children.Add(dragHandle = new FileDragHandle("Drag to Track")
                {
                    VerticalAlignment = EVerticalAlignment.Stretch,
                    ToolTip = "Drag this to the start of the track to put the training signal there"
                });
            }

            // Only while there is no trainer (ShowTrainer)
            trainerRow.Children.Add(getTrainerButton = new TextButton("Get It")
            {
                VerticalAlignment = EVerticalAlignment.Stretch,
                Visible = false,
                ToolTip = "Open nam-cpu-trainer's download page in your browser",
                ClickAction = delegate { Layout.Current.OpenExternal(TrainerDownloadUrl); }
            });

            signalRow.ChangedAction = ReadPaths;
            trainerRow.ChangedAction = ReadPaths;

            settingsStack.Children.Add(optionsRow = new TrainingOptionsRow(options, trainer.Metadata, OptionsChanged)
            {
                // The project keeps all of it
                CanRememberMetadata = false
            });

            optionsRow.Children.Add(saveDefaultsButton = new TextButton(SaveDefaultsText)
            {
                VerticalAlignment = EVerticalAlignment.Stretch,
                DesiredWidth = SaveDefaultsWidth,
                ToolTip = "Start new projects, and the trainer's own program, with these settings (not the capture name or metadata)",
                ClickAction = SaveAsDefaults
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

        VerticalStack HelpButtons()
        {
            VerticalStack buttons = new VerticalStack()
            {
                VerticalAlignment = EVerticalAlignment.Center,
                ChildSpacing = 8
            };

            buttons.Children.Add(new TextButton("Getting Started")
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                ClickAction = ShowHelp
            });

            buttons.Children.Add(new TextButton("Open Folder")
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                ToolTip = "Open the NAM Capture folder, where captures and models are saved",
                ClickAction = OpenFolder
            });

            buttons.Children.Add(new TextButton("About")
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                ClickAction = ShowAbout
            });

            return buttons;
        }

        void ShowHelp()
        {
            VerticalStack textStack = new VerticalStack() { ChildSpacing = 10 };

            AddHelpStep(textStack, "1. Put this plugin after the plugins you want to capture.");
            AddHelpStep(textStack, "2. Select NAM's training signal, or click Download to get it.",
                "Training also needs nam-cpu-trainer. If it isn't found, click Get It to download it, and install it.");

            if (Layout.Current.CanDragFiles)
                AddHelpStep(textStack, "3. Drag the training signal to the very start of this track, using the Drag to Track button.",
                    "The button appears once the training signal's file has been found.");
            else
                AddHelpStep(textStack, "3. Put the training signal's file at the very start of this track.");

            AddHelpStep(textStack, "4. Give the capture a name, and click Capture.",
                "Then render the project, or play it from the start with looping off. It takes 190 seconds to play, but rendering is faster.");
            AddHelpStep(textStack, "5. The model is trained once the capture is done.",
                "You can close this window meanwhile, but not the DAW. Everything is saved in the NAM Capture folder in your documents.");
            AddHelpStep(textStack, "6. To compare the model with your plugins by ear, put the NAM AB plugin before them on this track.",
                "Keep this plugin after them. Then play your guitar, and switch between the plugins and the model in NAM AB's window.");

            Layout.Current.ShowPopup(new InputDialog(textStack,
                new DialogInput { Text = "Close", CloseOnInput = true, IsPrimary = true, IsCancel = true }), closeOnOutsideClick: false, dimBehind: true);
        }

        static void AddHelpStep(VerticalStack stack, string text, string detail = null)
        {
            VerticalStack step = new VerticalStack() { ChildSpacing = 4 };
            stack.Children.Add(step);

            step.Children.Add(new TextBlock(text));

            if (detail == null)
                return;

            UITheme theme = Layout.Current.Theme;

            // Under the step's text, after its number
            step.Children.Add(new TextBlock(detail)
            {
                TextFont = theme.SmallFont,
                TextColor = theme.MutedText,
                Margin = new LayoutPadding(20, 0, 0, 0)
            });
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
                    logPanel.ShowLines(logLines);
            }

            if (secondsShowingSaved > 0)
            {
                secondsShowingSaved -= secondsElapsed;

                if (secondsShowingSaved <= 0)
                    ShowButton(saveDefaultsButton, SaveDefaultsText, true);
            }

            secondsToFindTrainer -= secondsElapsed;

            if (secondsToFindTrainer <= 0)
            {
                secondsToFindTrainer = FindTrainerSeconds;

                FindInstalledTrainer();
            }

            secondsToUpdate -= secondsElapsed;

            if (secondsToUpdate > 0)
                return;

            secondsToUpdate = UpdateSeconds;

            ShowState();
        }

        static void OpenFolder()
        {
            string folder = CaptureFolder.Main;

            try
            {
                // It's only there once something has been saved
                Directory.CreateDirectory(folder);

                // The system's file manager (xdg-open on Linux)
                Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex)
            {
                Logger.Log($"Couldn't open {folder}: {ex.Message}");

                Layout.Current.ShowContinuePopup($"Couldn't open {folder}:\n{ex.Message}");
            }
        }

        void ShowAbout()
        {
            Layout.Current.ShowPopup(new AboutDialog(plugin.PluginName, typeof(CaptureInterface).Assembly, "Copyright (c) 2026 Mike Oliphant",
                "https://github.com/mikeoliphant/NamCapture", "Trains with nam-cpu-trainer"), closeOnOutsideClick: false, dimBehind: true);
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

        // The button to get the trainer, until there is one
        void ShowTrainer()
        {
            string trainerPath = trainerRow.FilePath;

            if (trainerPath != checkedTrainerPath)
            {
                checkedTrainerPath = trainerPath;
                haveTrainer = File.Exists(trainerPath);
            }

            if (getTrainerButton.Visible == haveTrainer)
            {
                getTrainerButton.Visible = !haveTrainer;

                UpdateContentLayout();
            }
        }

        // Fills in the trainer once it has been installed, so it needn't be selected
        void FindInstalledTrainer()
        {
            // Not over a path that is there, or while one is being replaced
            if ((trainerRow.FilePath != "") || !string.IsNullOrEmpty(trainer.Options.TrainerPath))
                return;

            string path = TrainerFinder.FindInstalled();

            if (path == null)
                return;

            trainerRow.FilePath = path;

            ReadPaths();
        }

        // What has to be there before capturing, or null
        string MissingText()
        {
            if (plugin.SignalDownload.IsRunning)
                return $"Downloading the training signal: {plugin.SignalDownload.Percent}%";

            if (!haveSignal)
                return "Select or download the training signal first";

            return haveTrainer ? null : "Select or get the nam-cpu-trainer program first";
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

        /// <summary>Shows the capture's name and the training settings, when they come from a project.</summary>
        public void ShowSettings()
        {
            nameBox.SetText(plugin.CaptureName);

            signalRow.FilePath = trainer.Options.InputPath;
            trainerRow.FilePath = trainer.Options.TrainerPath;

            optionsRow.ShowOptions(trainer.Metadata);
        }

        void ReadName()
        {
            plugin.CaptureName = nameBox.GetText().Trim();
        }

        void ReadPaths()
        {
            trainer.Options.InputPath = signalRow.FilePath;
            trainer.Options.TrainerPath = trainerRow.FilePath;
        }

        void OptionsChanged()
        {
            trainer.Metadata = optionsRow.Metadata;
        }

        void SaveAsDefaults()
        {
            ReadPaths();

            if (!optionsRow.ReadEpochs(showError: true))
                return;

            try
            {
                trainer.SaveAsDefaults();
            }
            catch (Exception ex)
            {
                Logger.Log("Couldn't save the default settings: " + ex);

                Layout.Current.ShowContinuePopup("Couldn't save the default settings: " + ex.Message);

                return;
            }

            secondsShowingSaved = ShowSavedSeconds;

            ShowButton(saveDefaultsButton, "Saved", true);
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
                // Looks for the files again: one may have been put in place, or removed, since
                checkedSignalPath = null;
                checkedTrainerPath = null;

                ShowState();

                if (captureButton.State != EActionState.Ready)
                    return;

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
                logPanel.ShowLines(logLines);
        }

        void ShowState()
        {
            ShowSignal();
            ShowTrainer();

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

                if (recorder != null)
                    captureButton.State = EActionState.Running;
                else
                    captureButton.State = (training || preparing || (MissingText() != null)) ? EActionState.Unavailable : EActionState.Ready;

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
                Show(1, "Training on " + Path.GetFileName(trainer.Options.OutputPath), "It goes on with this window closed, but closing the DAW ends it.", CaptureWarning(plugin.Result));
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
                Show(0, MissingText() ?? "Ready to capture", SampleRateNote(), "");

                return;
            }

            TrainerRunner runner = trainer.Runner;

            if (trainer.HasRun && (runner.ExitCode == 0))
            {
                Show(1, "Saved " + Path.GetFileName(runner.ModelPath),
                    (runner.StopRequested ? "Stopped early, with the best epoch so far. In " : "In ") + Path.GetDirectoryName(runner.ModelPath), CaptureWarning(result));

                return;
            }

            string saved = "Saved " + Path.GetFileName(result.Path);
            string details = $"Peak {FormatDb(result.Peak)}, first block at {result.StartPosition}, largest position error {result.LargestPositionError}";

            string problem = trainer.Problem;

            // The line before the exit code is the trainer's own message
            if (trainer.HasRun)
                problem = "Training failed: " + ((runner.LogLines.Count > 1) ? runner.LogLines[^2] : runner.LogLines[^1]);

            // Not in place of the capture's warning, which may be about the same thing
            if (problem != null)
                Show(1, problem, saved + ". " + details, CaptureWarning(result));
            else
                Show(1, saved, details, CaptureWarning(result));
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

            return StereoWarning(result.StereoLevel);
        }

        static string StereoWarning(float level)
        {
            if (level <= MonoLevel)
                return "";

            // Two unrelated sounds are over 100%
            float percent = Math.Min(level * 100, 100);
            string difference = $"left and right differ by {((percent < 10) ? $"{percent:0.0}" : $"{percent:0}")}%";

            if (level <= SlightStereoLevel)
                return $"Slightly stereo ({difference}): only the left channel is captured, which has nearly all of the sound.";

            return $"Stereo ({difference}): only the left channel is captured. Turn off stereo effects.";
        }

        void ShowCapture(CaptureRecorder recorder)
        {
            float progress = (float)recorder.Recorded / recorder.Length;

            switch (recorder.State)
            {
                case ECaptureState.Recording:
                    Show(progress, $"Recording: {FormatTime(recorder.Recorded, recorder.SampleRate)} of {FormatTime(recorder.Length, recorder.SampleRate)}",
                        $"Peak {FormatDb(recorder.Peak)}", StereoWarning(recorder.StereoLevel));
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

            // Only the lines there are take up room
            bool showDetail = detail != "";
            bool showWarning = warning != "";

            if ((detailText.Visible == showDetail) && (warningText.Visible == showWarning))
                return;

            detailText.Visible = showDetail;
            warningText.Visible = showWarning;

            UpdateContentLayout();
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
