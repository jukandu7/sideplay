using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;

namespace Sideplay
{
    internal interface ILevel : IDisposable
    {
        float Read();
    }

    // Read the existing Windows peak meter. No recording client or default device is opened.
    internal sealed class PhoneMeter : ILevel
    {
        private const string EndpointFilter = "System.Devices.ClassGuid:=\"{c166523c-fe0c-4a94-a586-f1a80cfbbf3e}\"";
        private const string Instance = "System.Devices.DeviceInstanceId";
        private const string Parent = "System.Devices.Parent";
        private const string Container = "System.Devices.ContainerId";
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
            string id = await FindId(sourceId);
            return id == null ? null : new PhoneMeter(id);
        }

        internal static async Task<string> FindId(string sourceId)
        {
            var source = await DeviceInformation.CreateFromIdAsync(sourceId, new[] { Instance });
            if (source == null || !source.Properties.TryGetValue(Instance, out var instance)) return null;
            var endpoints = await DeviceInformation.FindAllAsync(EndpointFilter, new[] { Parent }, DeviceInformationKind.Device);
            foreach (var endpoint in endpoints)
            {
                if (!endpoint.Properties.TryGetValue(Parent, out var parent)) continue;
                string id = MatchEndpoint(instance as string, parent as string, endpoint.Id);
                if (id != null) return id;
            }
            return null;
        }

        // The phone's hands-free input carries the other people on a call. It belongs to the same phone.
        internal static string MatchCall(Guid phone, Guid device, string parent, string deviceId)
        {
            if (phone == Guid.Empty || phone != device || parent == null || !parent.StartsWith(@"BTHHFENUM\", StringComparison.OrdinalIgnoreCase)
                || !deviceId.StartsWith(DevicePrefix + "{0.0.1.", StringComparison.OrdinalIgnoreCase)) return null;
            return deviceId.Substring(DevicePrefix.Length);
        }

        private static Guid Group(DeviceInformation device)
        {
            object value = null;
            device?.Properties.TryGetValue(Container, out value);
            Guid.TryParse(value?.ToString(), out var group);
            return group;
        }

        public static async Task<PhoneMeter> FindCall(string sourceId)
        {
            var phone = Group(await DeviceInformation.CreateFromIdAsync(sourceId, new[] { Container }));
            var endpoints = await DeviceInformation.FindAllAsync(EndpointFilter, new[] { Parent, Container }, DeviceInformationKind.Device);
            foreach (var endpoint in endpoints)
            {
                endpoint.Properties.TryGetValue(Parent, out var parent);
                string id = MatchCall(phone, Group(endpoint), parent as string, endpoint.Id);
                if (id != null) return new PhoneMeter(id);
            }
            return null;
        }

        internal PhoneMeter(string id) { meter = AudioDevice.Activate<IAudioMeterInformation>(id); }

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

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            void GetPeakValue(out float peak);
        }
    }
}
