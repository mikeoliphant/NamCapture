// SPDX-FileCopyrightText: 2026 Mike Oliphant <oliphant@nostatic.org>
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace NamCapture
{
    /// <summary>
    /// Where the plugin's files go: the training signal in the main folder, and each capture in a folder of its own, with the
    /// models trained on it.
    /// </summary>
    public static class CaptureFolder
    {
        // Also on Linux, for the files to be usable on Windows
        const string InvalidCharacters = "<>:\"/\\|?*";

        static readonly string[] reservedNames = { "CON", "PRN", "AUX", "NUL" };

        static readonly object createLock = new();

        public static string Main
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NAM Capture"); }
        }

        /// <summary>
        /// Makes a new capture's folder, and returns the path for its WAV file there. The trainer names the model after that
        /// file, so it has the capture's name, or the time if it has none.
        /// </summary>
        public static string CreateCapture(string mainFolder, string name, DateTime time)
        {
            string timeText = time.ToString("yyyy-MM-dd HH-mm-ss");
            string fileName = ToFileName(name);

            string folderName = (fileName == "") ? timeText : (timeText + " " + fileName);

            // Two copies of the plugin can finish at the same time, as they do in a render
            lock (createLock)
            {
                string folder = Path.Combine(mainFolder, folderName);

                for (int i = 2; Directory.Exists(folder); i++)
                    folder = Path.Combine(mainFolder, folderName + " " + i);

                Directory.CreateDirectory(folder);

                return Path.Combine(folder, ((fileName == "") ? timeText : fileName) + ".wav");
            }
        }

        /// <summary>
        /// Moves the model already trained on a capture, if any, out of the way of a new one: the first becomes "Name 1.nam", the
        /// next "Name 2.nam", and the newest is always "Name.nam".
        /// </summary>
        public static void KeepOldModel(string capturePath)
        {
            string modelPath = Path.ChangeExtension(capturePath, ".nam");

            if (!File.Exists(modelPath))
                return;

            string basePath = modelPath[..^".nam".Length];
            int number = 1;

            while (File.Exists($"{basePath} {number}.nam"))
                number++;

            File.Move(modelPath, $"{basePath} {number}.nam");
        }

        /// <summary>
        /// The name with what can't be in a file's name replaced, and accents dropped: on Windows, the trainer can only open files
        /// whose names are in the system's code page. Empty if nothing is left.
        /// </summary>
        static string ToFileName(string name)
        {
            StringBuilder builder = new StringBuilder();

            // Half an emoji can be left by Backspace, and Normalize throws on it: runes replace it
            string validName = string.Concat((name ?? "").EnumerateRunes());

            // Accents become characters of their own
            foreach (Rune rune in validName.Normalize(NormalizationForm.FormD).EnumerateRunes())
            {
                if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.NonSpacingMark)
                    continue;

                bool valid = rune.IsAscii && !Rune.IsControl(rune) && !InvalidCharacters.Contains((char)rune.Value);

                builder.Append(valid ? (char)rune.Value : '-');
            }

            // Windows drops dots and spaces at the end
            string fileName = builder.ToString().Trim().TrimEnd('.', ' ');

            // Devices on Windows, also with an extension
            string deviceName = fileName.Split('.')[0].TrimEnd();

            bool isPort = (deviceName.Length == 4) && char.IsDigit(deviceName[3]) &&
                (deviceName.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || deviceName.StartsWith("LPT", StringComparison.OrdinalIgnoreCase));

            if (isPort || reservedNames.Contains(deviceName, StringComparer.OrdinalIgnoreCase))
                return "_" + fileName;

            return fileName;
        }
    }
}
