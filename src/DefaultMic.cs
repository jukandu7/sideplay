using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;
using Windows.Media.Audio;
using Windows.Media.Devices;

namespace Sideplay
{
    internal sealed class Microphone
    {
        public string Id { get; }
        public string Name { get; }

        internal Microphone(string id, string name) { Id = id; Name = name; }
    }

    internal sealed class MicList
    {
        internal readonly Microphone[] Items;
        internal readonly string CurrentId;

        internal MicList(Microphone[] items, string currentId) { Items = items; CurrentId = currentId; }
    }

    // Lists microphones and changes the Windows default. Never opens an audio stream.
    internal static class DefaultMic
    {
        private const string Container = "System.Devices.ContainerId";
        // Console, multimedia and communications.
        internal static readonly int[] Roles = { 0, 1, 2 };

        internal static async Task<MicList> List()
        {
            var props = new[] { Container };
            var phones = await DeviceInformation.FindAllAsync(AudioPlaybackConnection.GetDeviceSelector(), props);
            var inputs = await DeviceInformation.FindAllAsync(MediaDevice.GetAudioCaptureSelector(), props);
            var hidden = new HashSet<Guid>(phones.Select(Group));
            var items = inputs.Where(d => d.IsEnabled && !IsPhone(Group(d), hidden))
                .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(d => new Microphone(d.Id, d.Name)).ToArray();
            // Windows used this default, not the communications one, in a live call test.
            return new MicList(items, MediaDevice.GetDefaultAudioCaptureId(AudioDeviceRole.Default));
        }

        private static Guid Group(DeviceInformation device)
        {
            device.Properties.TryGetValue(Container, out var value);
            Guid.TryParse(value?.ToString(), out var group);
            return group;
        }

        // A phone's hands-free input shares a Windows container with its media source.
        internal static bool IsPhone(Guid input, ICollection<Guid> phones) =>
            input != Guid.Empty && phones.Contains(input);

        internal static string EndpointId(string deviceId)
        {
            var match = Regex.Match(deviceId ?? "", @"\{0\.0\.1\.[0-9]{8}\}\.\{[0-9a-f-]{36}\}", RegexOptions.IgnoreCase);
            if (!match.Success) throw new ArgumentException("Not a Windows microphone.");
            return match.Value;
        }

        internal static void Set(string deviceId) => Change(EndpointId(deviceId), Read, Write);

        // Change every role, or put back the ones already changed.
        internal static void Change(string id, Func<int, string> read, Action<string, int> write)
        {
            var earlier = Roles.Select(read).ToArray();
            int done = 0;
            try { for (; done < Roles.Length; done++) write(id, Roles[done]); }
            catch (Exception)
            {
                while (--done >= 0)
                {
                    if (earlier[done] == null) continue;
                    try { write(earlier[done], Roles[done]); }
                    catch (Exception) { /* Still restore the other roles. */ }
                }
                throw;
            }
        }

        internal static string Read(int role)
        {
            var devices = (IDevices)new Enumerator();
            IDevice device = null;
            try
            {
                int result = devices.GetDefault(1, role, out device);
                if (result == unchecked((int)0x80070490)) return null; // No microphone holds this role.
                Marshal.ThrowExceptionForHR(result);
                device.GetId(out string id);
                return id;
            }
            finally
            {
                if (device != null) Marshal.ReleaseComObject(device);
                Marshal.ReleaseComObject(devices);
            }
        }

        internal static void Write(string id, int role)
        {
            var policy = (IPolicyConfig)new PolicyConfig();
            try { policy.SetDefaultEndpoint(id, role); }
            finally { Marshal.ReleaseComObject(policy); }
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class Enumerator { }

        [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
        private class PolicyConfig { }

        // Unused slots preserve the native vtable order.
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevices
        {
            void EnumAudioEndpoints();
            [PreserveSig] int GetDefault(int flow, int role, out IDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevice
        {
            void Activate();
            void OpenPropertyStore();
            void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        // Undocumented by Microsoft, but used by common audio switchers.
        [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPolicyConfig
        {
            void GetMixFormat();
            void GetDeviceFormat();
            void ResetDeviceFormat();
            void SetDeviceFormat();
            void GetProcessingPeriod();
            void SetProcessingPeriod();
            void GetShareMode();
            void SetShareMode();
            void GetPropertyValue();
            void SetPropertyValue();
            void SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        }
    }
}
