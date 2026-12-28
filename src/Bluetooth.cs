using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Media.Audio;
using Windows.Media.Devices;

namespace Sideplay
{
    internal interface IPlayback : IDisposable
    {
        event Action Changed;
        bool Open { get; }
        Task<string> Start();
    }

    internal sealed class Playback : IPlayback
    {
        private readonly AudioPlaybackConnection connection;
        public event Action Changed;
        private bool disposed;
        public bool Open => !disposed && connection.State == AudioPlaybackConnectionState.Opened;

        public Playback(string id)
        {
            connection = AudioPlaybackConnection.TryCreateFromId(id);
            if (connection == null) throw new InvalidOperationException("Device unavailable");
            connection.StateChanged += StateChanged;
        }

        private void StateChanged(AudioPlaybackConnection sender, object args) => Changed?.Invoke();

        public async Task<string> Start()
        {
            await connection.StartAsync();
            if (disposed) throw new OperationCanceledException();
            var result = await connection.OpenAsync();
            switch (result.Status)
            {
                case AudioPlaybackConnectionOpenResultStatus.Success:
                    return null;
                case AudioPlaybackConnectionOpenResultStatus.RequestTimedOut:
                    return "Timed out. Bring the phone closer and check Bluetooth.";
                case AudioPlaybackConnectionOpenResultStatus.DeniedBySystem:
                    return "Windows denied the connection. Check Bluetooth settings.";
                default:
                    var code = result.ExtendedError?.HResult.ToString("X8");
                    return "Couldn’t connect. Check Bluetooth and close other receiver apps." +
                        (code == null ? "" : " (0x" + code + ")");
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { connection.StateChanged -= StateChanged; }
            finally { connection.Dispose(); }
        }
    }

    internal sealed class PlaybackSource
    {
        public string Id { get; }
        public string Name { get; }

        // Phone, Pair for the row that opens pairing, or Note for a line of text.
        public string Kind { get; }

        public PlaybackSource(string id, string name, string kind = "Phone")
        {
            Id = id;
            Name = name;
            Kind = kind;
        }

        // Screen readers use this.
        public override string ToString() => Name;
    }

    internal static class Bluetooth
    {
        public static async Task<PlaybackSource[]> Sources()
        {
            var devices = await DeviceInformation.FindAllAsync(AudioPlaybackConnection.GetDeviceSelector(), new[] { Container });
            var names = devices.Count == 0 ? new Dictionary<Guid, string>() : await PhoneNames();
            return devices.Select(d => new PlaybackSource(d.Id, PickName(Group(d, Container), d.Name, names))).ToArray();
        }

        private const string Container = "System.Devices.ContainerId", PairedContainer = "System.Devices.Aep.ContainerId";

        // The audio source keeps a generic name such as "iPhone". The paired Bluetooth
        // device carries the name set on the phone, and shares its Windows container.
        private static async Task<Dictionary<Guid, string>> PhoneNames()
        {
            var names = new Dictionary<Guid, string>();
            try
            {
                var paired = await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true), new[] { PairedContainer });
                foreach (var device in paired) names[Group(device, PairedContainer)] = device.Name;
            }
            catch (Exception ex) { Debug.WriteLine("Phone names unavailable: " + ex.Message); }
            return names;
        }

        internal static string PickName(Guid container, string fallback, IDictionary<Guid, string> names) =>
            container != Guid.Empty && names.TryGetValue(container, out var name) && !string.IsNullOrWhiteSpace(name) ? name : fallback;

        private static Guid Group(DeviceInformation device, string property)
        {
            device.Properties.TryGetValue(property, out var value);
            Guid.TryParse(value?.ToString(), out var group);
            return group;
        }

        public static async Task<string> Output()
        {
            var id = MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default);
            if (string.IsNullOrEmpty(id)) return null;
            return (await DeviceInformation.CreateFromIdAsync(id))?.Name;
        }
    }
}
