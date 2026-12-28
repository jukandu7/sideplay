using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Windows.Devices.Enumeration;

namespace Sideplay
{
    // What the mic heard during a test. Kept only in memory, and wiped after it was played once.
    internal sealed class MicClip
    {
        internal const int Longest = 15;
        private readonly object gate = new object();
        private readonly List<KeyValuePair<int, float>> levels = new List<KeyValuePair<int, float>>();
        private byte[] data = new byte[0];
        private int used;
        private bool wiped;
        // The mic's own sound format, as Windows describes it.
        internal byte[] Format { get; private set; }
        internal int FrameSize { get; private set; }
        internal int Rate { get; private set; }

        internal int Frames { get { lock (gate) return FrameSize == 0 ? 0 : used / FrameSize; } }

        // Starts over, because a mic that was opened again may use another format.
        internal void Begin(byte[] format)
        {
            lock (gate)
            {
                if (wiped) return;
                Array.Clear(data, 0, data.Length);
                levels.Clear();
                used = 0;
                Format = format;
                Rate = BitConverter.ToInt32(format, 4);
                FrameSize = BitConverter.ToUInt16(format, 12);
                // One buffer of full size, so no copies of the voice stay behind.
                data = new byte[Longest * Rate * FrameSize];
            }
        }

        // No data means silence.
        internal void Add(IntPtr source, int frames, bool silent)
        {
            lock (gate)
            {
                if (wiped) return;
                int size = Math.Min(frames * FrameSize, data.Length - used);
                if (!silent && size > 0) Marshal.Copy(source, data, used, size);
                used += size;
            }
        }

        internal void Mark(float level) { lock (gate) if (!wiped && FrameSize > 0) levels.Add(new KeyValuePair<int, float>(used / FrameSize, level)); }

        // Fills the target and returns how many frames it held.
        internal int Copy(int from, IntPtr target, int frames)
        {
            lock (gate)
            {
                if (wiped) return 0;
                int count = Math.Max(0, Math.Min(frames, used / FrameSize - from));
                if (count > 0) Marshal.Copy(data, from * FrameSize, target, count * FrameSize);
                return count;
            }
        }

        internal float LevelAt(int frame)
        {
            lock (gate) return levels.FirstOrDefault(l => l.Key >= frame).Value;
        }

        internal void Wipe()
        {
            lock (gate)
            {
                wiped = true;
                Array.Clear(data, 0, data.Length);
                data = new byte[0];
                levels.Clear();
                used = 0;
            }
        }
    }

    internal interface IMicPlayer : IDisposable
    {
        float Level { get; }
        // What is still to play. The full length until the sound starts.
        double Left { get; }
        bool Done { get; }
        bool Failed { get; }
        int Error { get; }
    }

    // Plays a clip once on the default output, on a thread of its own. Other sound plays on.
    internal sealed class MicPlayer : IMicPlayer
    {
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly MicClip clip;
        private readonly int frames;
        private volatile int played, error;
        private volatile bool done, failed;
        public float Level => played > 0 ? clip.LevelAt(played) : 0;
        public double Left => frames == 0 ? 0 : (double)(frames - played) / clip.Rate;
        public bool Done => done;
        public bool Failed => failed;
        public int Error => error;

        internal MicPlayer(MicClip clip)
        {
            this.clip = clip;
            frames = clip.Frames;
            new Thread(Run) { IsBackground = true, Name = "Mic playback" }.Start();
        }

        private void Run()
        {
            var token = stop.Token;
            bool mine = false;
            try
            {
                // The mic has to be closed first.
                mine = MicLevel.Turn.Wait(TimeSpan.FromSeconds(3), token);
                if (!mine) throw new TimeoutException();
                var trying = Stopwatch.StartNew();
                while (!token.IsCancellationRequested)
                {
                    try { Play(token); done = !token.IsCancellationRequested; return; }
                    // A Bluetooth headset can drop out while it leaves its mic mode.
                    catch (COMException) when (played == 0 && trying.Elapsed < TimeSpan.FromSeconds(5)) { token.WaitHandle.WaitOne(250); }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Debug.WriteLine("Mic playback failed: " + ex.Message);
                error = ex.HResult;
                failed = true;
            }
            finally { if (mine) MicLevel.Turn.Release(); }
        }

        private static bool Wireless(string id)
        {
            const string parent = "System.Devices.Parent";
            try
            {
                var device = DeviceInformation.CreateFromIdAsync(@"SWD\MMDEVAPI\" + id, new[] { parent }, DeviceInformationKind.Device).AsTask().GetAwaiter().GetResult();
                return device.Properties.TryGetValue(parent, out var value) && (value as string ?? "").StartsWith("BTH", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }

        private void Play(CancellationToken token)
        {
            string id = AudioDevice.DefaultOutput() ?? throw new COMException("No output", AudioDevice.NotFound);
            IAudioClient client = null;
            IRender render = null;
            var format = Marshal.AllocCoTaskMem(clip.Format.Length);
            try
            {
                Marshal.Copy(clip.Format, 0, format, clip.Format.Length);
                client = AudioDevice.Activate<IAudioClient>(id);
                // Windows converts the mic's format to the output's.
                client.Initialize(0, 0x88000000, TimeSpan.FromMilliseconds(200).Ticks, 0, format, IntPtr.Zero);
                client.BufferSize(out uint size);
                var iid = typeof(IRender).GUID;
                client.GetService(ref iid, out object service);
                render = (IRender)service;
                // Silence comes first, so the output is awake before the voice starts.
                // A Bluetooth headset needs longer to get back to its music mode.
                int lead = (int)(clip.Rate * (Wireless(id) ? 1.5 : .25)), written = 0;
                bool started = false;
                while (!token.IsCancellationRequested)
                {
                    client.Padding(out uint waiting);
                    int heard = written - (int)waiting - lead;
                    if (heard > 0) played = Math.Min(frames, heard);
                    if (started && written >= lead + frames && waiting == 0) return;
                    int free = Math.Min((int)(size - waiting), lead + frames - written);
                    if (free > 0)
                    {
                        // The silent start and the voice go into separate packets.
                        bool quiet = written < lead;
                        if (quiet) free = Math.Min(free, lead - written);
                        render.GetBuffer((uint)free, out var target);
                        int copied = quiet ? 0 : clip.Copy(written - lead, target, free);
                        // A wiped clip leaves nothing to play.
                        render.ReleaseBuffer((uint)(quiet ? free : copied), quiet ? 2u : 0);
                        if (!quiet && copied < free) return;
                        written += free;
                    }
                    if (!started) { client.Start(); started = true; }
                    token.WaitHandle.WaitOne(10);
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(format);
                if (client != null)
                {
                    try { client.Stop(); }
                    catch (Exception) { /* The output may already be gone. */ }
                }
                if (render != null) Marshal.ReleaseComObject(render);
                if (client != null) Marshal.ReleaseComObject(client);
            }
        }

        public void Dispose() => stop.Cancel();

        [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IRender
        {
            void GetBuffer(uint frames, out IntPtr data);
            void ReleaseBuffer(uint frames, uint flags);
        }
    }
}
