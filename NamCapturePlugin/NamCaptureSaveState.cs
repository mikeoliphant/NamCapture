// SPDX-FileCopyrightText: 2026 Mike Oliphant <oliphant@nostatic.org>
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Generic;
using System.Linq;
using System.Xml;
using System.Xml.Serialization;
using AudioPlugSharp;

namespace NamCapture
{
    /// <summary>What a DAW project keeps of the plugin: the capture's name, and the training settings.</summary>
    // Named as the base class in the XML, which is what projects saved before this class have
    [XmlRoot("AudioPluginSaveState")]
    public class NamCaptureSaveState : AudioPluginSaveState
    {
        public string CaptureName { get; set; } = "";

        public string TrainerPath { get; set; }
        public string SignalPath { get; set; }

        /// <summary>As in GuiOptions, as are the ones below. Null in projects saved before they had the settings.</summary>
        public string Channels { get; set; }

        public int Epochs { get; set; }
        public string TrainOn { get; set; }
        public bool WarnSampleRate { get; set; } = true;

        /// <summary>The last model trained, for the A/B plugin.</summary>
        public string LatestModelPath { get; set; }

        public List<SavedMetadata> Metadata { get; set; }

        /// <summary>
        /// The text without what XML can't have, which would keep everything from being saved: such as half an emoji, left by
        /// Backspace.
        /// </summary>
        public static string ToValidText(string text)
        {
            // Runes replace half an emoji
            return string.Concat((text ?? "").EnumerateRunes().Where(r => !r.IsBmp || XmlConvert.IsXmlChar((char)r.Value)));
        }
    }

    /// <summary>A metadata field's value.</summary>
    public class SavedMetadata
    {
        public string Key { get; set; }
        public string Value { get; set; }
    }
}
