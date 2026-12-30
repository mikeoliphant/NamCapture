// SPDX-FileCopyrightText: 2026 Mike Oliphant <oliphant@nostatic.org>
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using AudioPlugSharp;

namespace NamCapture
{
    /// <summary>
    /// Downloads NAM's standard (v3) training signal, from where NAM's own trainer links to. It belongs to the plugin, so it goes
    /// on with the editor closed.
    /// </summary>
    public class SignalDownload
    {
        // nam/train/gui/__init__.py in NAM's repository has the file's page (v3_0_0.wav). This is its direct address.
        const string Url = "https://drive.usercontent.google.com/download?id=1Pgf8PdE0rKB1TD4TRPKbpNo1ByR3IOm9&export=download&confirm=t";

        // Its MD5 is the one NAM's trainer knows version 3 by (36cd1af62985c2fac3e654333e36431e)
        const string Sha256 = "70F8EC7F25686A1BD77F25973DE8E51A6721E957E81EEC121822E5E53366BC41";
        const long FileSize = 27360080;

        // Without anything arriving
        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

        /// <summary>The training signal's name, in the folder it's downloaded to.</summary>
        public const string FileName = "NamTrainingSignalV3.wav";

        CancellationTokenSource cancellation;
        Task<string> task;
        long received;

        public bool IsRunning { get { return task != null; } }

        public int Percent { get { return (int)(Volatile.Read(ref received) * 100 / FileSize); } }

        /// <summary>Starts it. The file is only downloaded if the folder doesn't have it yet.</summary>
        public void Start(string folder)
        {
            if (IsRunning)
                return;

            received = 0;
            cancellation = new CancellationTokenSource();

            CancellationToken cancel = cancellation.Token;

            task = Task.Run(() => Download(Path.Combine(folder, FileName), cancel));
        }

        public void Cancel()
        {
            cancellation?.Cancel();
        }

        /// <summary>
        /// Returns true once, when it has ended: with the file's path, or why it failed. Neither if it was canceled.
        /// </summary>
        public bool TakeResult(out string path, out string error)
        {
            path = null;
            error = null;

            if ((task == null) || !task.IsCompleted)
                return false;

            bool canceled = cancellation.IsCancellationRequested;

            if (task.IsCompletedSuccessfully)
            {
                path = task.Result;
            }
            else
            {
                // Read even if canceled, for the exception to count as seen
                Exception ex = task.Exception?.GetBaseException();

                if (!canceled)
                {
                    error = (ex is OperationCanceledException or null) ? "The server stopped answering." : ex.Message;

                    Logger.Log("Downloading the training signal failed: " + ((ex == null) ? error : ex.ToString()));
                }
            }

            cancellation.Dispose();
            cancellation = null;
            task = null;

            return true;
        }

        async Task<string> Download(string path, CancellationToken cancel)
        {
            if (File.Exists(path) && await IsSignal(path, cancel))
                return path;

            Directory.CreateDirectory(Path.GetDirectoryName(path));

            // Its own name each time: another copy of the plugin may be downloading too
            string partPath = path + "." + Guid.NewGuid().ToString("N") + ".part";

            try
            {
                await DownloadTo(partPath, cancel);

                if (!await IsSignal(partPath, cancel))
                    throw new InvalidDataException("The server sent something other than the training signal.");

                File.Move(partPath, path, overwrite: true);
            }
            finally
            {
                File.Delete(partPath);
            }

            return path;
        }

        async Task DownloadTo(string path, CancellationToken cancel)
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);

            timeout.CancelAfter(Timeout);

            using HttpClient client = new HttpClient();
            using HttpResponseMessage response = await client.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

            response.EnsureSuccessStatusCode();

            using Stream source = await response.Content.ReadAsStreamAsync(timeout.Token);
            using FileStream file = File.Create(path);

            byte[] buffer = new byte[81920];
            int count;

            while ((count = await source.ReadAsync(buffer, timeout.Token)) > 0)
            {
                // No more than the file is, whatever is sent
                if (received + count > FileSize)
                    throw new InvalidDataException("The server sent something other than the training signal.");

                await file.WriteAsync(buffer.AsMemory(0, count), timeout.Token);

                Volatile.Write(ref received, received + count);

                timeout.CancelAfter(Timeout);
            }
        }

        static async Task<bool> IsSignal(string path, CancellationToken cancel)
        {
            using FileStream file = File.OpenRead(path);

            if (file.Length != FileSize)
                return false;

            return Convert.ToHexString(await SHA256.HashDataAsync(file, cancel)) == Sha256;
        }
    }
}
