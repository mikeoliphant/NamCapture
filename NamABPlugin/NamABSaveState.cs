// SPDX-FileCopyrightText: 2026 Mike Oliphant <oliphant@nostatic.org>
// SPDX-License-Identifier: GPL-3.0-only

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
