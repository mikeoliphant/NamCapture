// SPDX-FileCopyrightText: 2026 Mike Oliphant <oliphant@nostatic.org>
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace NamCapture
{
    /// <summary>What the capture plugin plays.</summary>
    public enum EABSource
    {
        /// <summary>What comes out of the plugins before it</summary>
        Chain,

        /// <summary>What the A/B plugin sends it: the model's output</summary>
        Model
    }

    /// <summary>
    /// Sends audio, and which source to play, from the A/B plugin at the start of the chain to the capture plugin at the end
    /// of it, in the same process. This file is compiled into both.
    ///
    /// Each plugin loads its own copies of its assemblies, so a type of ours isn't the same type in the other plugin, and
    /// statics aren't shared. What is shared is the runtime's own: AppDomain data, holding a list of links, each of them
    /// arrays of simple types. The list is only used to find a link. After that, both plugins use its arrays directly.
    ///
    /// The capture plugin makes a link, which goes away with it (the list has weak references). Sending and receiving don't
    /// lock or allocate.
    /// </summary>
    public class ABLink
    {
        // Has to change with anything below that both plugins must agree on
        const string DataName = "NamCapture.ABLink.4";

        const int AudioLength = 1 << 17;
        const int NumBlocks = 256;

        // More than this without a call, and a plugin isn't running
        const long AliveMilliseconds = 1000;

        // What is in state
        const int BlocksSent = 0;
        const int SamplesSent = 1;
        const int Sender = 2;
        const int SenderTime = 3;
        const int ReceiverTime = 4;
        const int Source = 5;
        const int SenderRate = 6;
        const int ReceiverRate = 7;
        const int Received = 8;
        const int Missing = 9;
        const int Skipped = 10;
        const int SizeDiffers = 11;
        const int PositionDiffers = 12;
        const int MinPositionDifference = 13;
        const int MaxPositionDifference = 14;
        const int MaxAge = 15;
        const int BlockSize = 16;
        const int ReceiverPlaying = 17;
        const int MinAge = 18;
        const int IsSending = 19;
        const int ModelNumber = 20;
        const int MatchLevels = 21;
        const int HeardSource = 22;
        const int LevelDifference = 23;
        const int MonoChain = 24;
        const int Training = 25;
        const int StateLength = 26;

        // What is in texts
        const int LatestModel = 0;
        const int TextsLength = 1;

        // Levels are in thousandths of a dB. This one isn't known.
        const long UnknownLevel = long.MinValue;

        // What is in blocks, for each block
        const int BlockStart = 0;
        const int BlockLength = 1;
        const int BlockPosition = 2;
        const int BlockTime = 3;
        const int BlockFields = 4;

        readonly object[] arrays;
        readonly long[] state;
        readonly long[] blocks;
        readonly float[] audio;
        readonly string[] texts;

        // The receiver's own
        long blocksSeen = -1;

        ABLink(object[] arrays)
        {
            this.arrays = arrays;

            state = (long[])arrays[0];
            blocks = (long[])arrays[1];
            audio = (float[])arrays[2];
            texts = (string[])arrays[3];
        }

        // ---- finding each other: not on the audio thread ----

        /// <summary>For the capture plugin: a new link, for A/B plugins to find.</summary>
        public static ABLink Create()
        {
            ABLink link = new ABLink(new object[] { new long[StateLength], new long[NumBlocks * BlockFields], new float[AudioLength], new string[TextsLength] });

            link.state[LevelDifference] = UnknownLevel;

            lock (AppDomain.CurrentDomain)
            {
                List<WeakReference> links = GetLinks();

                links.RemoveAll(reference => !reference.IsAlive);
                links.Add(new WeakReference(link.arrays));
            }

            return link;
        }

        /// <summary>
        /// For the A/B plugin: a link of a capture plugin that is running, and that no other A/B plugin is using, or null.
        /// It's then this sender's, until it stops sending.
        /// </summary>
        public static ABLink Find(long senderID)
        {
            lock (AppDomain.CurrentDomain)
            {
                foreach (WeakReference reference in GetLinks())
                {
                    if (reference.Target is not object[] arrays)
                        continue;

                    ABLink link = new ABLink(arrays);

                    if (!link.IsReceiverAlive)
                        continue;

                    long current = Volatile.Read(ref link.state[Sender]);

                    if ((current != 0) && (current != senderID) && link.IsSenderAlive)
                        continue;

                    Volatile.Write(ref link.state[SenderTime], Environment.TickCount64);
                    Volatile.Write(ref link.state[Sender], senderID);

                    return link;
                }
            }

            return null;
        }

        static List<WeakReference> GetLinks()
        {
            if (AppDomain.CurrentDomain.GetData(DataName) is not List<WeakReference> links)
            {
                links = new List<WeakReference>();

                AppDomain.CurrentDomain.SetData(DataName, links);
            }

            return links;
        }

        bool IsAlive(int timeField)
        {
            return (Environment.TickCount64 - Volatile.Read(ref state[timeField])) < AliveMilliseconds;
        }

        public bool IsSenderAlive { get { return IsAlive(SenderTime); } }

        public bool IsReceiverAlive { get { return IsAlive(ReceiverTime); } }

        /// <summary>What the capture plugin should play. Set by the A/B plugin.</summary>
        public EABSource RequestedSource
        {
            get { return (EABSource)Volatile.Read(ref state[Source]); }
            set { Volatile.Write(ref state[Source], (long)value); }
        }

        /// <summary>What the capture plugin does play: the chain if the model's output isn't there. Set by the capture plugin.</summary>
        public EABSource Heard
        {
            get { return (EABSource)Volatile.Read(ref state[HeardSource]); }
            set { Volatile.Write(ref state[HeardSource], (long)value); }
        }

        /// <summary>Whether the capture plugin should make the model as loud as the chain. Set by the A/B plugin.</summary>
        public bool ShouldMatchLevels
        {
            get { return Volatile.Read(ref state[MatchLevels]) != 0; }
            set { Volatile.Write(ref state[MatchLevels], value ? 1 : 0); }
        }

        /// <summary>
        /// Whether the capture plugin should play only the chain's left channel, on both sides: what it captures. Set by the A/B
        /// plugin.
        /// </summary>
        public bool ShouldPlayChainInMono
        {
            get { return Volatile.Read(ref state[MonoChain]) != 0; }
            set { Volatile.Write(ref state[MonoChain], value ? 1 : 0); }
        }

        /// <summary>
        /// How much louder the chain is than the model, in dB, or null until it's measured. Set by the capture plugin.
        /// </summary>
        public float? LevelDifferenceDB
        {
            get
            {
                long level = Volatile.Read(ref state[LevelDifference]);

                return (level == UnknownLevel) ? null : (level / 1000f);
            }

            set { Volatile.Write(ref state[LevelDifference], (value == null) ? UnknownLevel : (long)MathF.Round(value.Value * 1000)); }
        }

        /// <summary>
        /// Whether a model is being trained: the computer has better things to do than run another one. Set by the capture plugin.
        /// </summary>
        public bool IsTraining
        {
            get { return Volatile.Read(ref state[Training]) != 0; }
            set { Volatile.Write(ref state[Training], value ? 1 : 0); }
        }

        /// <summary>Changes with each model, whose level is then measured from the start. Set by the A/B plugin.</summary>
        public long CurrentModelNumber
        {
            get { return Volatile.Read(ref state[ModelNumber]); }
            set { Volatile.Write(ref state[ModelNumber], value); }
        }

        /// <summary>
        /// The path of the model trained last, or being trained (the file is there once that's done), or null. Set by the
        /// capture plugin.
        /// </summary>
        public string LatestModelPath
        {
            get { return Volatile.Read(ref texts[LatestModel]); }
            set { Volatile.Write(ref texts[LatestModel], value); }
        }

        // ---- audio threads ----

        /// <summary>For the A/B plugin, instead of a block: it's running, but has nothing to send.</summary>
        public void SendNothing()
        {
            Volatile.Write(ref state[SenderTime], Environment.TickCount64);
            Volatile.Write(ref state[IsSending], 0);
        }

        /// <summary>For the A/B plugin: sends a block.</summary>
        public void Send(ReadOnlySpan<float> samples, long position, int sampleRate)
        {
            long start = state[SamplesSent];
            long block = state[BlocksSent];

            Volatile.Write(ref state[SenderTime], Environment.TickCount64);

            // Never expected. The receiver then counts the block as missing.
            if (samples.Length > (AudioLength / 4))
                return;

            int offset = (int)(start % AudioLength);
            int toEnd = Math.Min(samples.Length, AudioLength - offset);

            samples.Slice(0, toEnd).CopyTo(audio.AsSpan(offset));
            samples.Slice(toEnd).CopyTo(audio);

            Span<long> fields = blocks.AsSpan((int)(block % NumBlocks) * BlockFields, BlockFields);

            fields[BlockStart] = start;
            fields[BlockLength] = samples.Length;
            fields[BlockPosition] = position;
            fields[BlockTime] = Stopwatch.GetTimestamp();

            state[SenderRate] = sampleRate;
            state[SamplesSent] = start + samples.Length;

            // Last: the receiver can then read the rest
            Volatile.Write(ref state[IsSending], 1);
            Volatile.Write(ref state[BlocksSent], block + 1);
        }

        /// <summary>
        /// For the capture plugin: reads the block sent since the last call, and measures how well the two are in step. False
        /// if there isn't one that fits.
        /// </summary>
        public bool Receive(Span<float> samples, long position, bool isPlaying, int sampleRate)
        {
            Volatile.Write(ref state[ReceiverTime], Environment.TickCount64);

            state[ReceiverRate] = sampleRate;
            state[BlockSize] = samples.Length;

            long playing = isPlaying ? 1 : 0;

            // Stopped and playing are measured separately
            if ((blocksSeen < 0) || (playing != state[ReceiverPlaying]))
            {
                state[ReceiverPlaying] = playing;

                ResetCounts();
            }

            long sent = Volatile.Read(ref state[BlocksSent]);
            long numNew = sent - blocksSeen;
            bool isFirst = blocksSeen < 0;

            blocksSeen = sent;

            if (isFirst || !IsSenderAlive || (Volatile.Read(ref state[IsSending]) == 0))
                return false;

            if (numNew == 0)
            {
                state[Missing]++;

                return false;
            }

            state[Skipped] += numNew - 1;

            ReadOnlySpan<long> fields = blocks.AsSpan((int)((sent - 1) % NumBlocks) * BlockFields, BlockFields);

            long age = Stopwatch.GetTimestamp() - fields[BlockTime];

            state[MinAge] = Math.Min(state[MinAge], age);
            state[MaxAge] = Math.Max(state[MaxAge], age);

            long positionDifference = position - fields[BlockPosition];

            if (positionDifference != 0)
                state[PositionDiffers]++;

            state[MinPositionDifference] = Math.Min(state[MinPositionDifference], positionDifference);
            state[MaxPositionDifference] = Math.Max(state[MaxPositionDifference], positionDifference);

            if ((fields[BlockLength] != samples.Length) || (state[SenderRate] != sampleRate))
            {
                state[SizeDiffers]++;

                return false;
            }

            int offset = (int)(fields[BlockStart] % AudioLength);
            int toEnd = Math.Min(samples.Length, AudioLength - offset);

            audio.AsSpan(offset, toEnd).CopyTo(samples);
            audio.AsSpan(0, samples.Length - toEnd).CopyTo(samples.Slice(toEnd));

            state[Received]++;

            return true;
        }

        void ResetCounts()
        {
            state[Received] = 0;
            state[Missing] = 0;
            state[Skipped] = 0;
            state[SizeDiffers] = 0;
            state[PositionDiffers] = 0;
            state[MinPositionDifference] = long.MaxValue;
            state[MaxPositionDifference] = long.MinValue;
            state[MinAge] = long.MaxValue;
            state[MaxAge] = 0;
        }

        // ---- measurements, for the A/B plugin's log ----

        public string Describe()
        {
            string transport = (state[ReceiverPlaying] != 0) ? "playing" : "stopped";

            string text = $"{transport}, {state[BlockSize]} samples a block at {state[ReceiverRate]} Hz: {state[Received]} received, " +
                $"{state[Missing]} not there in time, {state[Skipped]} skipped, {state[SizeDiffers]} of another size or rate";

            // Nothing received yet
            if (state[MinPositionDifference] > state[MaxPositionDifference])
                return text;

            double millisecondsPerTick = 1000.0 / Stopwatch.Frequency;

            return text + $"; {state[MinAge] * millisecondsPerTick:f3} to {state[MaxAge] * millisecondsPerTick:f3} ms from sent to received; " +
                $"project position, end minus start: {state[MinPositionDifference]} to {state[MaxPositionDifference]}";
        }
    }
}
