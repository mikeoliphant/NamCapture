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
