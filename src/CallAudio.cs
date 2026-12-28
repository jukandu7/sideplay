using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Sideplay
{
    // Two independent shared-mode WASAPI streams. No loopback, files or
    // system-wide routing changes. All COM objects stay on their opening thread.
    internal static class CallAudio
    {
        private const uint AutoConvert = 0x80000000, Quality = 0x08000000, EventCallback = 0x00040000;
        private const uint Silent = 2;
        private const int BytesPerFrame = 2;

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct WaveFormat
        {
            public ushort Tag, Channels;
            public uint Rate, ByteRate;
            public ushort BlockAlign, Bits, Extra;
        }

        internal static int DataFlow(string id)
        {
            var device = GetDevice(id);
            try
            {
                device.State(out int state);
                if (state != 1) return -1;
                ((IEndpoint)device).GetDataFlow(out int flow);
                return flow;
            }
            finally { Marshal.ReleaseComObject(device); }
        }

        private static IDevice GetDevice(string id)
        {
            var list = (IDevices)new Enumerator();
            try
            {
                list.GetDevice(id, out var device);
                return device;
            }
            finally { Marshal.ReleaseComObject(list); }
        }

        // Transfer one packet. Silence from WASAPI can have a null data pointer.
        internal static void WritePacket(IRender render, IntPtr data, uint frames, uint flags,
                                         uint available, CancellationToken token)
        {
            if (available == 0 || frames == 0 || token.IsCancellationRequested) return;
            uint count = Math.Min(frames, available);
            render.GetBuffer(count, out IntPtr target);
            uint outputFlags = Silent;
            try
            {
                if ((flags & Silent) == 0 && data != IntPtr.Zero && !token.IsCancellationRequested)
                {
                    CopyMemory(target, data, new UIntPtr(checked(count * BytesPerFrame)));
                    outputFlags = 0;
                }
            }
            finally { render.ReleaseBuffer(count, outputFlags); }
        }

        private sealed class Port : IDisposable
        {
            private IDevice device;
            private IClient client;
            internal ICapture Capture;
            internal IRender Render;
            internal AutoResetEvent Ready;
            private uint capacity;
            private bool started;

            internal Port(string id, bool input)
            {
                try
                {
                    device = GetDevice(id);
                    Check();
                    var iid = typeof(IClient).GUID;
                    device.Activate(ref iid, 23, IntPtr.Zero, out client);
                    // Windows converts the 16 kHz mono PCM stream to each endpoint's mix format.
                    var format = new WaveFormat { Tag = 1, Channels = 1, Rate = 16000, ByteRate = 32000,
                        BlockAlign = BytesPerFrame, Bits = 16 };
                    client.Initialize(0, AutoConvert | Quality | (input ? EventCallback : 0),
                        TimeSpan.FromMilliseconds(60).Ticks, 0, ref format, IntPtr.Zero);
                    client.BufferSize(out capacity);
                    iid = input ? typeof(ICapture).GUID : typeof(IRender).GUID;
                    client.GetService(ref iid, out object service);
                    if (input)
                    {
                        Capture = (ICapture)service;
                        Ready = new AutoResetEvent(false);
                        client.SetEventHandle(Ready.SafeWaitHandle.DangerousGetHandle());
                    }
                    else Render = (IRender)service;
                }
                catch { Dispose(); throw; }
            }

            internal void Check()
            {
                device.State(out int state);
                if (state != 1) throw new InvalidOperationException("A call device disconnected.");
            }

            internal void Start()
            {
                client.Start();
                started = true;
            }

            internal void CopyTo(Port sink, CancellationToken token)
            {
                // Drain pending input without accumulating a backlog if the clocks drift.
                while (!token.IsCancellationRequested)
                {
                    Capture.Next(out uint packet);
                    if (packet == 0) return;
                    Capture.GetBuffer(out IntPtr data, out uint frames, out uint flags, IntPtr.Zero, IntPtr.Zero);
                    if (frames == 0) return;
                    try
                    {
                        sink.client.Padding(out uint queued);
                        if (queued < sink.capacity)
                            WritePacket(sink.Render, data, frames, flags, sink.capacity - queued, token);
                    }
                    finally { Capture.ReleaseBuffer(frames); }
                }
            }

            public void Dispose()
            {
                if (started)
                {
                    try { client.Stop(); }
                    catch (COMException) { /* The endpoint may already be gone. */ }
                }
                if (Capture != null) Marshal.ReleaseComObject(Capture);
                if (Render != null) Marshal.ReleaseComObject(Render);
                if (client != null) Marshal.ReleaseComObject(client);
                if (device != null) Marshal.ReleaseComObject(device);
                Ready?.Dispose();
            }
        }

        internal static void Run(CallRoute route, CancellationToken token, Action opened)
        {
            token.ThrowIfCancellationRequested();
            using (var phoneIn = new Port(route.PhoneInput, true))
            using (var phoneOut = new Port(route.PhoneOutput, false))
            using (var headphones = new Port(route.Output, false))
            using (var microphone = new Port(route.Mic, true))
            {
                token.ThrowIfCancellationRequested();
                phoneOut.Start();
                headphones.Start();
                phoneIn.Start();
                microphone.Start();
                opened();
                var waits = new WaitHandle[] { token.WaitHandle, phoneIn.Ready, microphone.Ready };
                var check = System.Diagnostics.Stopwatch.StartNew();
                while (WaitHandle.WaitAny(waits, 1000) != 0)
                {
                    if (check.ElapsedMilliseconds >= 1000)
                    {
                        phoneIn.Check();
                        phoneOut.Check();
                        microphone.Check();
                        headphones.Check();
                        check.Restart();
                    }
                    phoneIn.CopyTo(headphones, token);
                    microphone.CopyTo(phoneOut, token);
                }
            }
        }

        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
        private static extern void CopyMemory(IntPtr dest, IntPtr source, UIntPtr bytes);

        // Unused slots preserve the native vtable order.
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class Enumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevices
        {
            void EnumAudioEndpoints();
            void GetDefaultAudioEndpoint();
            void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevice
        {
            void Activate(ref Guid id, int context, IntPtr options, out IClient client);
            void OpenPropertyStore();
            void GetId();
            void State(out int state);
        }

        [ComImport, Guid("1BE09788-6894-4089-8586-9A2A6C265AC5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IEndpoint { void GetDataFlow(out int flow); }

        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IClient
        {
            void Initialize(int mode, uint flags, long duration, long period, ref WaveFormat format, IntPtr session);
            void BufferSize(out uint frames);
            void Latency();
            void Padding(out uint frames);
            void IsFormatSupported();
            void MixFormat();
            void Period();
            void Start();
            void Stop();
            void Reset();
            void SetEventHandle(IntPtr handle);
            void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICapture
        {
            void GetBuffer(out IntPtr data, out uint frames, out uint flags, IntPtr position, IntPtr time);
            void ReleaseBuffer(uint frames);
            void Next(out uint size);
        }

        [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IRender
        {
            void GetBuffer(uint frames, out IntPtr data);
            void ReleaseBuffer(uint frames, uint flags);
        }
    }
}
