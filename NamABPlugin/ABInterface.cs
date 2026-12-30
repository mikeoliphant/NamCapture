// SPDX-FileCopyrightText: 2026 Mike Oliphant <oliphant@nostatic.org>
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.IO;
using AudioPlugSharpUILayout;
using UILayout;

namespace NamCapture
{
    /// <summary>The A/B plugin's editor: a large switch between the plugins and the model, and which model that is.</summary>
    public class ABInterface : Dock
    {
        const float UpdateSeconds = 0.1f;

        // After a click, the audio thread takes a moment to switch: longer than this is a problem
        const float SwitchSeconds = 0.5f;

        // Large, to hit without looking away from the guitar for long
        const float SwitchHeight = 80;

        // Room for the longest text after the quality slider, so the slider doesn't change size
        const float SizeWidth = 150;

        readonly NamABPlugin plugin;

        readonly FittedTextBlock statusText;
        readonly TextToggleButton pluginsButton;
        readonly TextToggleButton modelButton;
        readonly TextToggleButton autoButton;
        readonly ParameterControl secondsSlider;
        readonly FittedTextBlock secondsText;
        readonly FittedTextBlock modelText;
        readonly FittedTextBlock modelDetailText;
        readonly TextToggleButton latestButton;
        readonly ParameterControl qualitySlider;
        readonly FittedTextBlock sizeText;
        readonly TextToggleButton monoButton;
        readonly TextToggleButton matchButton;
        readonly FittedTextBlock levelText;

        float secondsToUpdate;

        // How long the model hasn't been heard while it should be
        float secondsNotHeard;

        public ABInterface(NamABPlugin plugin)
        {
            this.plugin = plugin;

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

            HorizontalStack switches = Row();

            switches.DesiredHeight = SwitchHeight;

            stack.Children.Add(switches);

            switches.Children.Add(pluginsButton = SwitchButton("A: Plugins"));
            switches.Children.Add(modelButton = SwitchButton("B: Model"));

            stack.Children.Add(statusText = Line());

            HorizontalStack autoRow = Row();
            stack.Children.Add(new Section(autoRow));

            autoRow.Children.Add(autoButton = new TextToggleButton("Auto Switch", "Auto Switch")
            {
                VerticalAlignment = EVerticalAlignment.Stretch,
                ToolTip = "Keep switching between the plugins and the model, so both hands stay on the guitar. Clicking A or B stops it.",
                ClickAction = SwitchAuto
            });

            secondsSlider = ParameterControl.Slider(plugin.SwitchSeconds);

            secondsSlider.ShowName = false;
            secondsSlider.VerticalAlignment = EVerticalAlignment.Center;

            autoRow.Children.Add(secondsSlider);

            autoRow.Children.Add(secondsText = new FittedTextBlock()
            {
                VerticalAlignment = EVerticalAlignment.Center,
                DesiredWidth = SizeWidth
            });

            VerticalStack modelStack = new VerticalStack()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                ChildSpacing = 4
            };
            stack.Children.Add(new Section(modelStack));

            HorizontalStack modelRow = Row();
            modelStack.Children.Add(modelRow);

            modelRow.Children.Add(new TextBlock("Model:")
            {
                VerticalAlignment = EVerticalAlignment.Center
            });

            modelRow.Children.Add(modelText = Line());

            modelRow.Children.Add(new TextButton("Select...")
            {
                VerticalAlignment = EVerticalAlignment.Stretch,
                ToolTip = "Select a model file, instead of the one trained last",
                ClickAction = SelectModel
            });

            modelRow.Children.Add(latestButton = new TextToggleButton("Latest Capture", "Latest Capture")
            {
                VerticalAlignment = EVerticalAlignment.Stretch,
                ToolTip = "Use the model NAM Capture trained last, and the next one once it's trained",
                ClickAction = SwitchLatest
            });

            modelStack.Children.Add(modelDetailText = Line());

            modelDetailText.TextColor = theme.MutedText;
            modelDetailText.TextFont = theme.SmallFont;

            HorizontalStack qualityRow = Row();
            modelStack.Children.Add(qualityRow);

            qualityRow.Children.Add(new TextBlock("Quality:")
            {
                VerticalAlignment = EVerticalAlignment.Center
            });

            qualitySlider = ParameterControl.Slider(plugin.ModelQuality);

            qualitySlider.ShowName = false;
            qualitySlider.VerticalAlignment = EVerticalAlignment.Center;

            qualityRow.Children.Add(qualitySlider);

            qualityRow.Children.Add(sizeText = new FittedTextBlock()
            {
                VerticalAlignment = EVerticalAlignment.Center,
                DesiredWidth = SizeWidth
            });

            HorizontalStack levelRow = Row();
            stack.Children.Add(new Section(levelRow));

            levelRow.Children.Add(monoButton = new TextToggleButton("Plugins in Mono", "Plugins in Mono")
            {
                VerticalAlignment = EVerticalAlignment.Stretch,
                ToolTip = "Play only the plugins' left channel, on both sides: what NAM Capture records. Off, you also hear their stereo effects, which a model can't have.",
                ClickAction = delegate { plugin.MonoPlugins.EditValue = monoButton.IsPressed ? 1 : 0; }
            });

            levelRow.Children.Add(matchButton = new TextToggleButton("Match Levels", "Match Levels")
            {
                VerticalAlignment = EVerticalAlignment.Stretch,
                ToolTip = "Make the model as loud as the plugins. For models from elsewhere: your own captures match already.",
                ClickAction = delegate { plugin.MatchLevels.EditValue = matchButton.IsPressed ? 1 : 0; }
            });

            levelRow.Children.Add(levelText = Line());

            ShowState();
        }

        TextToggleButton SwitchButton(string text)
        {
            return new TextToggleButton(text, text)
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
                ToolTip = "Click either one to switch, so you can go back and forth without moving the mouse",
                ClickAction = Switch
            };
        }

        static HorizontalStack Row()
        {
            return new HorizontalStack()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                ChildSpacing = 10
            };
        }

        static FittedTextBlock Line()
        {
            return new FittedTextBlock()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Center
            };
        }

        bool HearModel { get { return plugin.WantsModel; } }

        void Switch()
        {
            plugin.Switch();

            // The click has toggled only one of them
            ShowState();
        }

        void SwitchAuto()
        {
            plugin.SetAutoSwitch(autoButton.IsPressed);

            ShowState();
        }

        void SwitchLatest()
        {
            plugin.UseLatestModel = latestButton.IsPressed;

            ShowState();
        }

        void SelectModel()
        {
            string folder = string.IsNullOrEmpty(plugin.ModelPath) ? null : Path.GetDirectoryName(plugin.ModelPath);
            string path = Layout.Current.GetFile(folder, "NAM Models", "nam");

            if (string.IsNullOrEmpty(path))
                return;

            plugin.SelectModel(path);

            ShowState();
        }

        public void Update(float secondsElapsed)
        {
            bool isHeard = !HearModel || (plugin.Link?.Heard == EABSource.Model);

            qualitySlider.Update();
            ShowSize();

            secondsSlider.Update();
            ShowSeconds();

            secondsNotHeard = isHeard ? 0 : (secondsNotHeard + secondsElapsed);

            secondsToUpdate -= secondsElapsed;

            if (secondsToUpdate > 0)
                return;

            secondsToUpdate = UpdateSeconds;

            ShowState();
        }

        void ShowState()
        {
            // The DAW can change them too
            pluginsButton.SetPressed(!HearModel);
            modelButton.SetPressed(HearModel);
            autoButton.SetPressed(plugin.AutoSwitch.EditValue >= 0.5);
            monoButton.SetPressed(plugin.MonoPlugins.EditValue >= 0.5);
            matchButton.SetPressed(plugin.MatchLevels.EditValue >= 0.5);
            latestButton.SetPressed(plugin.UseLatestModel);

            ShowStatus();
            ShowModel();
            ShowSize();
            ShowSeconds();
            ShowLevel();
        }

        void ShowStatus()
        {
            ABLink link = plugin.Link;
            string problem = null;

            if (link == null)
                problem = "Not connected: put this before your plugins, and NAM Capture after them";
            else if (!link.IsReceiverAlive)
                problem = "NAM Capture isn't running";
            else if (HearModel && (plugin.Model == null))
                problem = "You hear the plugins: there is no model yet";
            else if (HearModel && link.IsTraining)
                problem = "You hear the plugins: the model is paused during training";
            else if (secondsNotHeard > SwitchSeconds)
                problem = "You hear the plugins: the model's sound isn't reaching NAM Capture";

            statusText.Text = problem ?? (HearModel ? "You hear the model" : "You hear the plugins");
            statusText.TextColor = (problem == null) ? Layout.Current.Theme.Text : Layout.Current.Theme.Warning;
        }

        void ShowModel()
        {
            ABModel model = plugin.Model;
            string path = plugin.ModelPath;
            string problem = plugin.ModelProblem;

            UITheme theme = Layout.Current.Theme;

            // What is loaded, which stays while the next one is trained
            string shownPath = model?.Path ?? path;

            modelText.Text = string.IsNullOrEmpty(shownPath) ? "(none)" : Path.GetFileNameWithoutExtension(shownPath);

            modelDetailText.TextColor = ((problem != null) && (model == null)) ? theme.Warning : theme.MutedText;

            if (model != null)
                modelDetailText.Text = Describe(model, plugin.UseLatestModel && (path != model.Path));
            else if (string.IsNullOrEmpty(path))
                modelDetailText.Text = "Train one with NAM Capture, or select a file";
            else
                modelDetailText.Text = problem ?? "Loading...";
        }

        static string Describe(ABModel model, bool isWaiting)
        {
            string delay = (model.DelaySamples == null) ? "the plugins' delay isn't in the file" : $"delayed by {model.DelaySamples} samples, as the plugins were";

            string text = $"{model.SampleRate} Hz, {delay}";

            // Until the file is there
            if (isWaiting)
                text += ". Waiting for the next one to be trained.";

            return text;
        }

        void ShowSeconds()
        {
            secondsText.Text = "Every " + plugin.SwitchSeconds.DisplayValue;
        }

        void ShowSize()
        {
            ABModel model = plugin.Model;

            if (model == null)
                sizeText.Text = "";
            else
                sizeText.Text = model.HasSizes ? model.GetSizeName((float)plugin.ModelQuality.EditValue) : "Only one size";
        }

        void ShowLevel()
        {
            float? difference = plugin.Link?.LevelDifferenceDB;

            if ((difference == null) || (plugin.Model == null))
            {
                levelText.Text = "Play to measure the levels";

                return;
            }

            string amount = Math.Abs(difference.Value).ToString("f1") + " dB";

            if (amount == (0f).ToString("f1") + " dB")
                levelText.Text = "Model: the same level";
            else
                levelText.Text = $"Model: {amount} {((difference > 0) ? "quieter" : "louder")}" + ((plugin.MatchLevels.EditValue >= 0.5) ? ", adjusted" : "");
        }
    }
}
