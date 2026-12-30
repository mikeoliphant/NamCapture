NAM Capture (beta)
Copyright (c) 2026 Mike Oliphant

Two plugins for a DAW (Digital Audio Workstation):

- NAM Capture captures a chain of plugins, and trains a NAM (Neural Amp Modeler) model on it.
- NAM AB lets you compare the model with the plugins by ear, while you play.


WHAT THEY NEED

- 64-bit Windows, and a DAW that can use CLAP or VST3 plugins.

- The .NET 10 Desktop Runtime (x64):
  https://dotnet.microsoft.com/en-us/download/dotnet/10.0

- nam-cpu-trainer, v0.6.0 or later, which trains the models:
  https://github.com/mikeoliphant/nam-cpu-trainer/releases/latest

The installer offers to download the last two if it doesn't find them. If the plugins don't show up in your DAW, have it
scan for new plugins. To update, close the DAW and run the new installer.


CAPTURING AND TRAINING

1. Use a 48 kHz project, unless you want a model for something that runs at another sample rate.

2. Put the plugins to capture on a track, then NAM Capture after them. Turn off noise gates, as they can make training
   fail, and stereo effects, as only the left channel is captured.

3. If NAM Capture hasn't found nam-cpu-trainer, select its program file. If you don't have the training signal, click
   Download.

4. Put the training signal on the track, at the very start of the project. You can drag it there with "Drag to Track".
   Turn off any warping, stretching or fades on it.

5. Type a name for what you're capturing, if you like, and click Capture. Then render the project from the start (190
   seconds of it, or more), or play it with looping off. Rendering is much faster, but some DAWs may render with a copy
   of the plugin that isn't capturing. It then still says it's waiting: play the project instead.

Training starts once the capture is done. You can close the plugin's window meanwhile, but closing the DAW ends the
training.

Captures and models (.nam) are saved in the NAM Capture folder in your documents folder. "Open Folder" opens it.

Please respect the wishes of the people who made the plugins you capture: don't share models of their plugins unless
they're OK with it.


COMPARING BY EAR

1. Put NAM AB on the same track, before the plugins you captured. NAM Capture stays after them.

2. Play your guitar through the track, and switch between "A: Plugins" and "B: Model". "Auto Switch" switches by itself
   every few seconds, so you can keep playing.

NAM AB uses the latest capture's model, or any other with "Select...". "Plugins in Mono" plays the plugins' left channel
on both sides, as it was captured.

If NAM AB says it's not connected, your DAW may be running each plugin in a process of its own, as Bitwig does by
default. The two plugins have to run in the same one.


FEEDBACK

This is a beta version, so please say what works and what doesn't: contact@nostatic.org

For a problem, it helps to give the version (in NAM Capture's About), your DAW, and whether you use the CLAP or the VST3
plugin.


LICENSES

NAM Capture and NAM AB are free software, under the GNU General Public License v3 (see LICENSE.txt). Their source is at
https://github.com/mikeoliphant/NamCapture.

THIRD-PARTY-NOTICES.txt and the licenses folder have the licenses of the other software in them.
