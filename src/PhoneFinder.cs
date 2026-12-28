using System;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Media.Audio;

namespace Sideplay
{
    // Why the phone list is empty.
    internal enum NoPhone { NotPaired, Forgotten, NoAudio, Off, NoBluetooth }

    internal sealed class FoundPhones
    {
        internal readonly PlaybackSource[] Sources;
        internal readonly NoPhone Reason;
        internal FoundPhones(PlaybackSource[] sources, NoPhone reason = NoPhone.NotPaired) { Sources = sources; Reason = reason; }
    }

    // Lists phones, and says when Windows adds or removes one, however late that is.
    internal class PhoneFinder : IDisposable
    {
        internal Action Changed;
        internal virtual bool Watching => watcher != null;
        private volatile DeviceWatcher watcher;
        private Radio radio;
        private bool disposed;

        internal virtual void Watch()
        {
            if (disposed) return;
            try
            {
                var next = DeviceInformation.CreateWatcher(AudioPlaybackConnection.GetDeviceSelector());
                next.Added += (s, e) => Changed?.Invoke();
                next.Removed += (s, e) => Changed?.Invoke();
                next.Updated += (s, e) => Changed?.Invoke();
                // Windows can abort a watcher, for example when a service restarts.
                next.Stopped += async (s, e) =>
                {
                    if (watcher != next) return;
                    watcher = null;
                    await Task.Delay(TimeSpan.FromSeconds(15));
                    Watch();
                    Changed?.Invoke();
                };
                watcher = next;
                next.Start();
            }
            catch (Exception ex)
            {
                watcher = null;
                Debug.WriteLine("Phone watcher unavailable: " + ex.Message);
            }
        }

        // Off the UI thread, so a slow Windows call never blocks the window.
        internal virtual Task<FoundPhones> Find(string remembered) => Task.Run(async () =>
        {
            var sources = await Bluetooth.Sources();
            return new FoundPhones(sources, sources.Length > 0 ? NoPhone.NotPaired : await Explain(remembered));
        });

        private async Task<NoPhone> Explain(string remembered)
        {
            var found = (await Radio.GetRadiosAsync()).FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            if (found == null) return NoPhone.NoBluetooth;
            if (radio == null && !disposed)
            {
                radio = found;
                radio.StateChanged += RadioChanged;
            }
            if (found.State != RadioState.On) return NoPhone.Off;
            string address = Address(remembered);
            if (address == null) return NoPhone.NotPaired;
            var paired = await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true));
            return paired.Any(d => d.Id.Replace(":", "").EndsWith(address, StringComparison.OrdinalIgnoreCase))
                ? NoPhone.NoAudio : NoPhone.Forgotten;
        }

        private void RadioChanged(Radio sender, object args) => Changed?.Invoke();

        // The phone's Bluetooth address inside a Windows audio source ID.
        internal static string Address(string id)
        {
            var match = Regex.Match(id ?? "", "&([0-9A-F]{12})_C", RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value : null;
        }

        // Pairing again can give the same phone a new ID.
        internal static bool Same(string a, string b) => a != null && b != null &&
            (string.Equals(a, b, StringComparison.OrdinalIgnoreCase) ||
             (Address(a) != null && string.Equals(Address(a), Address(b), StringComparison.OrdinalIgnoreCase)));

        public virtual void Dispose()
        {
            disposed = true;
            Changed = null;
            var old = watcher;
            watcher = null;
            try { old?.Stop(); }
            catch (Exception) { /* Already stopped by Windows. */ }
            if (radio != null) radio.StateChanged -= RadioChanged;
        }
    }
}
