using System;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;
using Windows.Media.Devices;

namespace Sideplay
{
    // Reads the phone's Windows input and finds its mixer entry. Opens no audio stream.
    internal sealed class PhoneSound : IPhoneSound
    {
        private readonly string input;

        private PhoneSound(string input) { this.input = input; }

        internal static async Task<IPhoneSound> Open(string source)
        {
            string input = await PhoneMeter.FindId(source);
            return input == null ? null : new PhoneSound(input);
        }

        public float Level()
        {
            // A meter from before can keep an old value, so each reading takes a new one.
            using (var meter = new PhoneMeter(input)) return meter.Read();
        }

        // Windows shows the phone's input as plugged in only while the phone sends.
        public bool Streams()
        {
            var topology = AudioDevice.Activate<ITopology>(input);
            IConnector near = null, far = null;
            object jack = null;
            try
            {
                topology.GetConnector(0, out near);
                near.GetConnectedTo(out far);
                var id = typeof(IJack).GUID;
                ((IPart)far).Activate(23, ref id, out jack);
                ((IJack)jack).GetCount(out int count);
                for (int i = 0; i < count; i++)
                {
                    ((IJack)jack).Get(i, out var state);
                    if (state.Connected != 0) return true;
                }
                return false;
            }
            finally { Release(jack, far, near, topology); }
        }

        private static void Release(params object[] items)
        {
            foreach (var item in items) if (item != null) Marshal.ReleaseComObject(item);
        }

        // Windows plays the phone through an entry on the output. Its ID ends with the phone's input.
        internal static bool Belongs(string session, string input)
        {
            var match = Regex.Match(input ?? "", @"\{[0-9a-f-]{36}\}$", RegexOptions.IgnoreCase);
            return match.Success && session != null && session.IndexOf(match.Value.Trim('{', '}'), StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public string Seen { get; private set; } = "nothing";

        public IMixerEntry Entry()
        {
            Seen = "nothing";
            string main = MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default) ?? "";
            var found = DeviceInformation.FindAllAsync(MediaDevice.GetAudioRenderSelector()).AsTask().GetAwaiter().GetResult();
            foreach (var device in found)
            {
                var id = Regex.Match(device.Id, @"\{0\.0\.0\.[0-9]{8}\}\.\{[0-9a-f-]{36}\}", RegexOptions.IgnoreCase);
                if (!id.Success) continue;
                try
                {
                    AudioDevice.Activate<IManager>(id.Value).GetSessions(out var list);
                    list.GetCount(out int count);
                    for (int i = 0; i < count; i++)
                    {
                        list.GetSession(i, out var session);
                        ((IControl)session).GetState(out int state);
                        ((IControl)session).GetId(out string name);
                        // 1 is active. Older entries can linger on other outputs.
                        if (!Belongs(name, input)) continue;
                        if (state == 1) return new MixerEntry((IVolume)session);
                        string output = main.IndexOf(id.Value, StringComparison.OrdinalIgnoreCase) >= 0 ? "the default output" : "another output";
                        Seen = (Seen == "nothing" ? "" : Seen + "; ") + $"{(state == 0 ? "inactive" : "closed")} on {output}";
                    }
                }
                catch (COMException) { /* This output is just going away. */ }
            }
            return null;
        }

        private sealed class MixerEntry : IMixerEntry
        {
            private readonly IVolume volume;
            internal MixerEntry(IVolume volume) { this.volume = volume; }
            public bool Muted
            {
                get { volume.GetMute(out bool muted); return muted; }
                set => volume.SetMute(value, IntPtr.Zero);
            }
        }

        // Unused slots preserve the native vtable order.
        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IManager
        {
            void GetControl();
            void GetVolume();
            void GetSessions(out ISessions sessions);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISessions
        {
            void GetCount(out int count);
            void GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
        }

        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IControl
        {
            void GetState(out int state);
            void GetName();
            void SetName();
            void GetIcon();
            void SetIcon();
            void GetGroup();
            void SetGroup();
            void Register();
            void Unregister();
            void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IVolume
        {
            void SetVolume();
            void GetVolume();
            void SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, IntPtr context);
            void GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
        }

        [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITopology
        {
            void GetConnectorCount();
            void GetConnector(int index, out IConnector connector);
        }

        [ComImport, Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IConnector
        {
            void GetConnectorType();
            void GetDataFlow();
            void ConnectTo();
            void Disconnect();
            void IsConnected();
            void GetConnectedTo(out IConnector connector);
        }

        [ComImport, Guid("AE2DE0E4-5BCA-4F2D-AA46-5D13F8FDB3A9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPart
        {
            void GetName();
            void GetLocalId();
            void GetGlobalId();
            void GetPartType();
            void GetSubType();
            void GetInterfaceCount();
            void GetInterface();
            void GetIncoming();
            void GetOutgoing();
            void GetTopology();
            void Activate(int context, ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        }

        [ComImport, Guid("4509F757-2D46-4637-8E62-CE7DB944F57B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IJack
        {
            void GetCount(out int count);
            void Get(int index, out JackState state);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JackState { internal int Channels, Color, Shape, Place, Kind, Port, Connected; }
    }
}
