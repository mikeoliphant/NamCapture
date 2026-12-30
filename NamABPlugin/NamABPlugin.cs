// SPDX-FileCopyrightText: 2026 Mike Oliphant <oliphant@nostatic.org>
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Threading;
using AudioPlugSharp;
using AudioPlugSharpUILayout;
using UILayout;

namespace NamCapture
{
    /// <summary>
    /// For comparing a model with the plugins it was trained on, by ear. It goes before those plugins, with NAM Capture after
    /// them. It passes the audio through, and runs the model on it, whose output it sends to NAM Capture (<see cref="ABLink"/>).
    /// That plays the model instead of the chain when asked to.
    /// </summary>
    public class NamABPlugin : AudioPluginUILayout
    {
        const int CheckMilliseconds = 250;

        // How often the link's measurements are logged while connected
        const int ChecksPerLog = 80;

        readonly long senderID = Random.Shared.NextInt64(1, long.MaxValue);

        readonly ABModelPlayer player = new();
        readonly ABAutoSwitch autoSwitch = new();

        FloatAudioIOPort input;
        FloatAudioIOPort output;

        float[] modelOutput = Array.Empty<float>();
        int sampleRate;

        // The capture plugin's, or null while there is none
        volatile ABLink link;

        volatile string modelPath;
        volatile bool useLatestModel = true;

        Timer checkTimer;
        int checksToLog = ChecksPerLog;

        ABInterface abInterface;

        public NamABPlugin()
        {
            Company = "Mike Oliphant";
            Website = "github.com/mikeoliphant";
            Contact = "contact@nostatic.org";
            PluginName = "NAM AB";
            PluginCategory = "Fx";
            // The project's <Version>
            PluginVersion = typeof(NamABPlugin).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

            // Never change it once the plugin is released: projects find the plugin by it
            PluginID = "io.github.mikeoliphant.namab";

            SampleFormatsSupported = EAudioBitsPerSample.Bits32;

            EditorWidth = 720;
            EditorHeight = 347;

            SaveStateData = new NamABSaveState();
        }

        /// <summary>
        /// Whether to hear the model instead of the plugins. A parameter, so the DAW can switch it too, with a pedal for one.
        /// </summary>
        public BoolParameter HearModel { get; } = new() { ID = "HearModel", Name = "Hear Model", ValueNames = new[] { "Plugins", "Model" } };

        /// <summary>
        /// Off by default: a capture's model is as loud as the plugins, and if it isn't, that's worth hearing. It's for models from
        /// elsewhere, which may have been made louder or quieter.
        /// </summary>
        public BoolParameter MatchLevels { get; } = new() { ID = "MatchLevels", Name = "Match Levels" };

        /// <summary>
        /// Whether to hear the plugins as they were captured: only their left channel, on both sides. Otherwise stereo effects are
        /// a difference that the model can't help.
        /// </summary>
        public BoolParameter MonoPlugins { get; } = new() { ID = "MonoPlugins", Name = "Plugins in Mono", DefaultValue = 1 };

        /// <summary>Which size of a packed model to use: 0 is the smallest, 1 the largest.</summary>
        public AudioPluginParameter ModelQuality { get; } = new() { ID = "ModelQuality", Name = "Model Quality", MinValue = 0, MaxValue = 1, DefaultValue = 1, ValueFormat = "{0:0.00}" };

        /// <summary>Whether to switch between the plugins and the model by itself, every <see cref="SwitchSeconds"/>.</summary>
        public BoolParameter AutoSwitch { get; } = new() { ID = "AutoSwitch", Name = "Auto Switch" };

        public AudioPluginParameter SwitchSeconds { get; } = new() { ID = "SwitchSeconds", Name = "Auto Switch Time", MinValue = 1, MaxValue = 15, StepCount = 14, DefaultValue = 4, ValueFormat = "{0:0} s" };

        /// <summary>Whether it's the model's turn, or it was chosen: what should be heard now. For the editor.</summary>
        public bool WantsModel
        {
            get
            {
                bool isSwitching = (AutoSwitch.EditValue >= 0.5) && (link?.IsReceiverAlive == true);

                return isSwitching ? autoSwitch.HearModel : (HearModel.EditValue >= 0.5);
            }
        }

        public ABLink Link { get { return link; } }

        /// <summary>The model that is loaded, or null.</summary>
        public ABModel Model { get { return player.Model; } }

        public string ModelProblem { get { return player.Problem; } }

        /// <summary>The model chosen, or the capture plugin's latest, or null.</summary>
        public string ModelPath { get { return modelPath; } }

        /// <summary>Whether to follow the capture plugin: its latest model, and the next one once it's trained.</summary>
        public bool UseLatestModel
        {
            get { return useLatestModel; }
            set { useLatestModel = value; }
        }

        public override void Initialize()
        {
            InputPorts = new AudioIOPort[] { input = new FloatAudioIOPort("Stereo Input", EAudioChannelConfiguration.Stereo) };
            OutputPorts = new AudioIOPort[] { output = new FloatAudioIOPort("Stereo Output", EAudioChannelConfiguration.Stereo) };

            AddParameter(HearModel);
            AddParameter(MatchLevels);
            AddParameter(ModelQuality);
            AddParameter(MonoPlugins);
            AddParameter(AutoSwitch);
            AddParameter(SwitchSeconds);

            base.Initialize();
        }

        public override void InitializeProcessing()
        {
            base.InitializeProcessing();

            sampleRate = (int)Math.Round(Host.SampleRate);

            if (modelOutput.Length < Host.MaxAudioBufferSize)
                modelOutput = new float[Host.MaxAudioBufferSize];

            // Through a weak reference, so that a plugin removed from its track can be collected (its timer then stops too)
            checkTimer ??= new Timer(Check, new WeakReference<NamABPlugin>(this), 0, CheckMilliseconds);
        }

        // ---- saved in the project ----

        public override byte[] SaveState()
        {
            if (SaveStateData is NamABSaveState state)
            {
                state.ModelPath = modelPath;
                state.UseLatestModel = useLatestModel;
            }

            return base.SaveState();
        }

        public override void RestoreState(byte[] stateData)
        {
            base.RestoreState(stateData);

            if ((stateData == null) || (SaveStateData is not NamABSaveState state))
                return;

            modelPath = state.ModelPath;
            useLatestModel = state.UseLatestModel;
        }

        // ---- audio thread ----

        public override void Process()
        {
            base.Process();

            Host.ProcessAllEvents();

            // Before the output is written, which can be the same memory
            Send(input.GetAudioBuffer(0));

            input.PassThroughTo(output);
        }

        void Send(ReadOnlySpan<float> samples)
        {
            ABLink current = link;

            // The model only runs for someone to hear it
            if ((current == null) || !current.IsReceiverAlive)
                return;

            bool isPaused = current.IsTraining;

            // Without a model there is nothing to switch to
            bool isSwitching = AutoSwitch.IsOn && (player.Model != null) && !isPaused;
            bool hearModel = autoSwitch.Process(isSwitching, HearModel.IsOn, SwitchSeconds.ProcessValue, samples.Length, sampleRate);

            current.RequestedSource = hearModel ? EABSource.Model : EABSource.Chain;
            current.ShouldMatchLevels = MatchLevels.IsOn;
            current.ShouldPlayChainInMono = MonoPlugins.IsOn;
            current.CurrentModelNumber = player.ModelNumber;

            if (samples.Length > modelOutput.Length)
            {
                current.SendNothing();

                return;
            }

            Span<float> processed = modelOutput.AsSpan(0, samples.Length);

            if (player.Process(samples, processed, (float)ModelQuality.ProcessValue, sampleRate, isPaused))
                current.Send(processed, Host.CurrentProjectSample, sampleRate);
            else
                current.SendNothing();
        }

        // ---- UI thread ----

        /// <summary>Switches to the other one, by hand: auto switching then stops.</summary>
        public void Switch()
        {
            StopAutoSwitch(!WantsModel);
        }

        /// <summary>Turns auto switching on, or off: what is heard then stays.</summary>
        public void SetAutoSwitch(bool isOn)
        {
            if (isOn)
            {
                AutoSwitch.EditValue = 1;

                return;
            }

            StopAutoSwitch(WantsModel);
        }

        void StopAutoSwitch(bool hearModel)
        {
            // First, so that nothing else is heard in between
            HearModel.EditValue = hearModel ? 1 : 0;

            if (AutoSwitch.EditValue >= 0.5)
                AutoSwitch.EditValue = 0;
        }

        /// <summary>Uses this model, rather than the capture plugin's latest.</summary>
        public void SelectModel(string path)
        {
            useLatestModel = false;
            modelPath = path;
        }

        protected override UIElement CreateEditorUI()
        {
            return abInterface = new ABInterface(this);
        }

        protected override void EditorUpdate(float secondsElapsed)
        {
            abInterface?.Update(secondsElapsed);
        }

        protected override void EditorClosing()
        {
            abInterface = null;
        }

        // ---- timer thread ----

        static void Check(object state)
        {
            if (((WeakReference<NamABPlugin>)state).TryGetTarget(out NamABPlugin plugin))
                plugin.Check();
        }

        void Check()
        {
            Connect();

            string latestPath = link?.LatestModelPath;

            if (useLatestModel && !string.IsNullOrEmpty(latestPath))
                modelPath = latestPath;

            player.Update(modelPath, sampleRate, modelOutput.Length, (float)ModelQuality.ProcessValue);
        }

        void Connect()
        {
            ABLink current = link;

            if ((current == null) || !current.IsReceiverAlive)
            {
                ABLink found = ABLink.Find(senderID);

                // None is running: when the DAW stops running plugins while it's stopped, the one we have comes back
                if (found == null)
                    return;

                link = found;

                Logger.Log("A/B: connected to a capture plugin");

                return;
            }

            if (--checksToLog > 0)
                return;

            checksToLog = ChecksPerLog;

            Logger.Log($"A/B: hearing {current.Heard}, level difference {current.LevelDifferenceDB?.ToString("f2") ?? "unknown"} dB, {current.Describe()}");
        }
    }
}
