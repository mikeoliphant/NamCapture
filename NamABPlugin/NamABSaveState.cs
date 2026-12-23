using System.Xml.Serialization;
using AudioPlugSharp;

namespace NamCapture
{
    /// <summary>What a DAW project keeps of the A/B plugin, besides its parameters.</summary>
    [XmlRoot("AudioPluginSaveState")]
    public class NamABSaveState : AudioPluginSaveState
    {
        public string ModelPath { get; set; }

        public bool UseLatestModel { get; set; } = true;
    }
}
