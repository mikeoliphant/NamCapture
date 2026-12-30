// SPDX-FileCopyrightText: 2026 Mike Oliphant <oliphant@nostatic.org>
// SPDX-License-Identifier: GPL-3.0-only

using System;
using AudioPlugSharpStandalone;

namespace NamCapturePluginHost
{
    class Program
    {
        [STAThread]
        static void Main()
        {
            StandaloneHost.ForPlugin<NamCapture.NamCapturePlugin>().Run();
        }
    }
}
