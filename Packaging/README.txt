NAM Capture

A plugin for capturing a chain of plugins in a DAW (Digital Audio Workstation), to train a NAM (Neural Amp Modeler)
model on. How to use it:

https://github.com/mikeoliphant/nam-capture-plugin

The licenses folder has the licenses of the other software in this package.

This package has the plugin in CLAP and VST3 formats. For your DAW to see it, copy the NamCapturePlugin folder (in clap)
to your CLAP folder, or NamCapturePlugin.vst3 (in vst3) to your VST3 folder:

- Windows: "C:\Program Files\Common Files\CLAP" and "C:\Program Files\Common Files\VST3"
- Linux: ~/.clap and ~/.vst3

The plugin needs .NET 10 installed (the .NET Desktop Runtime on Windows, the .NET Runtime on Linux):

https://dotnet.microsoft.com/en-us/download/dotnet/10.0

To train models, it also needs nam-cpu-trainer, which is installed separately:

https://github.com/mikeoliphant/nam-cpu-trainer/releases
