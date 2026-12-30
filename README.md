# NAM Capture

A plugin (CLAP and VST3, Windows and Linux) for capturing a chain of plugins in a DAW, to train a [NAM](https://github.com/sdatkinson/neural-amp-modeler) model on with [nam-cpu-trainer](https://github.com/mikeoliphant/nam-cpu-trainer).

It's an early version. It needs [nam-cpu-trainer](https://github.com/mikeoliphant/nam-cpu-trainer/releases/latest) installed. It can download NAM's standard (v3) training signal for you.

# Getting it

Downloads for Windows and Linux (x64) are in the [Releases](https://github.com/mikeoliphant/NamCapture/releases) section. Each has both plugins, **NAM Capture** and **NAM AB** (for comparing the model with the plugins by ear), as CLAP and VST3:

- **Windows installer** (`NamCapture-<version>-setup.exe`): puts the plugins where DAWs look for them.
- **Windows zip** (`NamCapture-<version>-win-x64.zip`): the same files, to copy yourself. Copy the folders in **clap** to **C:\Program Files\Common Files\CLAP**, or the ones in **vst3** to **C:\Program Files\Common Files\VST3**.
- **Linux** (`NamCapture-<version>-linux-x64.tgz`): copy the folders in **clap** to **~/.clap**, or the ones in **vst3** to **~/.vst3**.

Install both plugins from the same version. If they don't show up in your DAW, have it scan for new plugins.

You also need:

- The [.NET 10 runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) (x64). On Windows, it has to be the Desktop Runtime.
- [nam-cpu-trainer](https://github.com/mikeoliphant/nam-cpu-trainer/releases/latest), v0.6.0 or later, to train the models. On Linux, it needs a newer system than the plugins do: glibc 2.39 or later (Ubuntu 24.04, for example), where the plugins need 2.35 (Ubuntu 22.04).

The Windows installer offers to download these if it doesn't find them.

# Capturing and training

1. Put the plugins to capture on a track, then **NAM Capture** after them.
2. In NAM Capture, select the nam-cpu-trainer program and the training signal's file, if it hasn't found them (it starts with the trainer GUI's settings). If you don't have the training signal, click **Download**. If you don't have nam-cpu-trainer, click **Get It** for its download page. On Windows, the plugin finds it by itself once it's installed in the usual place; otherwise, select it.
3. Put the training signal on the track, at the very start of the project. On Windows, you can drag it there with **Drag to Track**. Turn off any warping, stretching or fades on it.
4. Type a name for what you're capturing, if you like. Then click **Capture**, and render the project from the start (190 seconds of it, or more), or play it with looping off. Rendering is much faster, but some DAWs may render with a copy of the plugin that isn't capturing. It then still says it's waiting: play the project instead.

Training starts once the capture is done. You can close the plugin's window meanwhile, but closing the DAW ends the training.

Everything is saved in a **NAM Capture** folder in your documents folder (**Open Folder** opens it). Each capture has a folder of its own there, named by its date, time and name, with the capture (a mono WAV file) and the model (.nam). If you train on the same capture again, the older models are kept, numbered from 1.

The capture's name and the training settings are saved in the DAW project. A new copy of the plugin starts with the trainer GUI's settings, if you have used it. To make the current settings the ones to start with, for the trainer GUI too, click **Save as Default**. That doesn't include the capture's name or the metadata.

If the plugins make stereo sound, only the left channel is captured.

Please respect the wishes of the people who made the plugins you capture: don't share models of their plugins unless they're OK with it.

## Sample rates

A model is for the sample rate of the project it's captured in. NAM models are normally for 48 kHz, and many players assume that, so use a 48 kHz project unless you want a model for something that runs at another rate.

At other rates, the DAW converts the training signal as it plays it. The plugin makes a converted copy for the trainer too, in the **NAM Capture** folder. This needs nam-cpu-trainer v0.6.0 or later.

# Building

You need the .NET 10 SDK.

```
git clone --recurse-submodules https://github.com/mikeoliphant/NamCapture
cd NamCapture
dotnet build NamCapturePlugin.slnx -c Release
```

The plugin is built in **NamCapturePlugin/bin/Release/net10.0**:

- **clap/NamCapturePlugin**: copy this folder to your CLAP plugin folder (**C:\Program Files\Common Files\CLAP** on Windows, **~/.clap** on Linux)
- **vst3/NamCapturePlugin.vst3**: copy this to your VST3 plugin folder (**C:\Program Files\Common Files\VST3** on Windows, **~/.vst3** on Linux)

The A/B plugin, **NamABPlugin**, is built the same way, in its own folder. To load models, it needs NeuralAudio's native library, which has to be built first, with CMake: see **Dependencies/nam-cpu-trainer/deps/cpugrad/deps/NeuralAudio/NeuralAudioCSharp/README.md**. Install both plugins from the same build.

**NamCapturePluginHost** runs the plugin as an application, for working on its user interface. It can't capture, as it has no transport.

**Dependencies/nam-cpu-trainer** has the code for running the trainer and showing its progress (**gui/NamTrainerShared**). To build with another checkout of it, for working on both, put a **Local.props** (which git ignores) next to Directory.Build.props:

```
<Project>
	<PropertyGroup>
		<NamCpuTrainerDir>$(MSBuildThisFileDirectory)../nam-cpu-trainer/</NamCpuTrainerDir>
	</PropertyGroup>
</Project>
```
