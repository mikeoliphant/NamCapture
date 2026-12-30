// SPDX-FileCopyrightText: 2026 Mike Oliphant <oliphant@nostatic.org>
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.IO;
using AudioDecode;

namespace NamCapture
{
    public static class WavFile
    {
        /// <summary>
        /// Writes a mono 32-bit float WAV file, which keeps levels over full scale. It gets its name only once it's whole.
        /// </summary>
        public static void WriteMono(string path, ReadOnlySpan<float> samples, int sampleRate)
        {
            // Its own name each time: another copy of the plugin may be writing the same file
            string partPath = path + "." + Guid.NewGuid().ToString("N") + ".part";

            WavWriter.Write(partPath, samples, sampleRate, 1, WavSampleFormat.Float32);

            File.Move(partPath, path, overwrite: true);
        }

        /// <summary>The audio file's sample rate, or null if it can't be read.</summary>
        public static int? ReadSampleRate(string path)
        {
            try
            {
                using AudioDecoder decoder = new AudioDecoder(path);

                return decoder.SampleRate;
            }
            catch (IOException)
            {
                return null;
            }
        }
    }
}
