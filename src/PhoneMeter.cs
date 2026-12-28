using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;

namespace Sideplay
{
    // Read the existing Windows peak meter. No recording client or default device is opened.
    internal sealed class PhoneMeter : IDisposable
    {
        private const string EndpointFilter = "System.Devices.ClassGuid:=\"{c166523c-fe0c-4a94-a586-f1a80cfbbf3e}\"";
        private const string Instance = "System.Devices.DeviceInstanceId";
        private const string Parent = "System.Devices.Parent";
        private const string DevicePrefix = @"SWD\MMDEVAPI\";
        private IAudioMeterInformation meter;

        internal static string MatchEndpoint(string source, string parent, string deviceId)
        {
            if (string.IsNullOrEmpty(source) || !string.Equals(source, parent, StringComparison.OrdinalIgnoreCase)
                || !deviceId.StartsWith(DevicePrefix, StringComparison.OrdinalIgnoreCase)) return null;
            return deviceId.Substring(DevicePrefix.Length);
        }

        // The A2DP input is a child of the selected Bluetooth playback interface's
        // device. The phone's hands-free and media endpoints have different parents.
        public static async Task<PhoneMeter> Find(string sourceId)
        {
            var source = await DeviceInformation.CreateFromIdAsync(sourceId, new[] { Instance });
            if (source == null || !source.Properties.TryGetValue(Instance, out var instance)) return null;
            var endpoints = await DeviceInformation.FindAllAsync(EndpointFilter, new[] { Parent }, DeviceInformationKind.Device);
            foreach (var endpoint in endpoints)
            {
                if (!endpoint.Properties.TryGetValue(Parent, out var parent)) continue;
                string id = MatchEndpoint(instance as string, parent as string, endpoint.Id);
                if (id != null) return new PhoneMeter(id);
            }
            return null;
        }

        internal PhoneMeter(string id)
        {
            var devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            IMMDevice device = null;
            try
            {
                devices.GetDevice(id, out device);
                var iid = typeof(IAudioMeterInformation).GUID;
                const int clsctxAll = 23;
                device.Activate(ref iid, clsctxAll, IntPtr.Zero, out meter);
            }
            finally
            {
                if (device != null) Marshal.ReleaseComObject(device);
                Marshal.ReleaseComObject(devices);
            }
        }

        public float Read()
        {
            meter.GetPeakValue(out float value);
            return value;
        }

        public void Dispose()
        {
            if (meter != null) Marshal.ReleaseComObject(meter);
            meter = null;
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumerator { }

        // Only the leading COM methods through the needed slot are declared.
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            void EnumAudioEndpoints(int flow, uint states, out IntPtr collection);
            void GetDefaultAudioEndpoint(int flow, int role, out IMMDevice endpoint);
            void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice endpoint);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            void Activate(ref Guid id, int context, IntPtr options, [MarshalAs(UnmanagedType.Interface)] out IAudioMeterInformation result);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            void GetPeakValue(out float peak);
        }
    }
}
