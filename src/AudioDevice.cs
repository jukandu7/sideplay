using System;
using System.Runtime.InteropServices;

namespace Sideplay
{
    // The only place that declares the Windows audio device objects. Windows hands out one
    // shared enumerator per app, and .NET ties it to the first class that asked for it. A
    // second declaration elsewhere then fails to cast until the garbage collector runs.
    internal static class AudioDevice
    {
        internal const int NotFound = unchecked((int)0x80070490);

        // The default microphone for a role, or null if there is none.
        internal static string DefaultMic(int role) => Default(1, role);

        internal static string DefaultOutput() => Default(0, 0);

        private static string Default(int flow, int role)
        {
            int result = Devices().GetDefault(flow, role, out var device);
            if (result == NotFound) return null;
            Marshal.ThrowExceptionForHR(result);
            try
            {
                device.GetId(out string id);
                return id;
            }
            finally { Marshal.ReleaseComObject(device); }
        }

        internal static T Activate<T>(string id) where T : class
        {
            Devices().GetDevice(id, out var device);
            try
            {
                var iid = typeof(T).GUID;
                device.Activate(ref iid, 23, IntPtr.Zero, out object result);
                return (T)result;
            }
            finally { Marshal.ReleaseComObject(device); }
        }

        // Never released by hand: another thread may be using the same shared object.
        private static IDevices Devices() => (IDevices)new Enumerator();

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class Enumerator { }

        // Unused slots preserve the native vtable order.
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevices
        {
            void EnumAudioEndpoints();
            [PreserveSig] int GetDefault(int flow, int role, out IDevice device);
            void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevice
        {
            void Activate(ref Guid id, int context, IntPtr options, [MarshalAs(UnmanagedType.IUnknown)] out object result);
            void OpenPropertyStore();
            void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }
    }

    // Unused slots preserve the native vtable order.
    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        void Initialize(int mode, uint flags, long duration, long period, IntPtr format, IntPtr session);
        void BufferSize(out uint frames);
        void Latency();
        void Padding(out uint frames);
        void IsFormatSupported();
        void MixFormat(out IntPtr format);
        void Period();
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle();
        void GetService(ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }
}
