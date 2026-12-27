using System;
using System.Linq;
using System.Threading.Tasks;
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
        public bool Open => connection.State == AudioPlaybackConnectionState.Opened;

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
            try { connection.StateChanged -= StateChanged; }
            finally { connection.Dispose(); }
        }
    }

    internal static class Bluetooth
    {
        public static async Task<DeviceInformation[]> Sources()
        {
            var devices = await DeviceInformation.FindAllAsync(AudioPlaybackConnection.GetDeviceSelector());
            return devices.OrderByDescending(d => d.Name.IndexOf("iPhone", StringComparison.OrdinalIgnoreCase) >= 0)
                          .ThenBy(d => d.Name).ToArray();
        }

        public static async Task<string> Output()
        {
            var id = MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default);
            if (string.IsNullOrEmpty(id)) return null;
            return (await DeviceInformation.CreateFromIdAsync(id))?.Name;
        }
    }
}
