using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.Calls;
using Windows.Devices.Enumeration;

namespace Sideplay
{
    // The real phone. Never dials, answers or ends a call, and reads no caller details.
    internal sealed class CallPhone : ICallPhone
    {
        private const string Container = "System.Devices.ContainerId";
        private readonly PhoneLineTransportDevice device;
        private PhoneLine line;
        private volatile Dictionary<string, PhoneCall> known = new Dictionary<string, PhoneCall>();

        private CallPhone(PhoneLineTransportDevice device) { this.device = device; }

        private static string Selector => PhoneLineTransportDevice.GetDeviceSelector(PhoneLineTransport.Bluetooth);

        // Match by the phone's Windows container, never by name or list order.
        internal static async Task<string> Find(string source)
        {
            var group = Group(await DeviceInformation.CreateFromIdAsync(source, new[] { Container }));
            if (group == Guid.Empty) return null;
            var found = await DeviceInformation.FindAllAsync(Selector, new[] { Container });
            return found.FirstOrDefault(d => Group(d) == group)?.Id;
        }

        private static Guid Group(DeviceInformation device)
        {
            object value = null;
            device?.Properties.TryGetValue(Container, out value);
            Guid.TryParse(value?.ToString(), out var group);
            return group;
        }

        internal static async Task<ICallPhone> Open(string source)
        {
            string id = await Find(source);
            var device = id == null ? null : PhoneLineTransportDevice.FromId(id);
            if (device == null) throw new InvalidOperationException("This phone offers no calls");
            return new CallPhone(device);
        }

        // Undo registrations left by a crash.
        internal static async Task Sweep()
        {
            foreach (var found in await DeviceInformation.FindAllAsync(Selector))
            {
                var device = PhoneLineTransportDevice.FromId(found.Id);
                // Windows wants access in this process before it accepts the release.
                if (device?.IsRegistered() == true && await device.RequestAccessAsync() == DeviceAccessStatus.Allowed)
                    CallLog.Run("release leftover", device.UnregisterApp);
            }
        }

        public bool Registered => device.IsRegistered();
        public async Task<DeviceAccessStatus> Request() => await device.RequestAccessAsync();
        public void Register() => CallLog.Run("register", device.RegisterApp);
        public void Unregister() => CallLog.Run("unregister", device.UnregisterApp);
        public async Task<bool> Connect() => await device.ConnectAsync();

        public async Task<bool> FindLine()
        {
            var store = await PhoneCallManager.RequestStoreAsync();
            var ids = new ConcurrentQueue<Guid>();
            var listed = new TaskCompletionSource<bool>();
            var watcher = store.RequestLineWatcher();
            watcher.LineAdded += (s, e) => ids.Enqueue(e.LineId);
            watcher.EnumerationCompleted += (s, e) => listed.TrySetResult(true);
            watcher.Start();
            await Task.WhenAny(listed.Task, Task.Delay(5000));
            // Stop can hang, so nothing waits for it.
            _ = Task.Run(() => { try { watcher.Stop(); } catch (Exception) { } });
            foreach (var id in ids)
            {
                var candidate = await PhoneLine.FromIdAsync(id);
                if (!string.Equals(candidate?.TransportDeviceId, device.DeviceId, StringComparison.OrdinalIgnoreCase)) continue;
                line = candidate;
                return true;
            }
            return false;
        }

        public async Task<CallInfo[]> Calls()
        {
            var result = await line.GetAllActivePhoneCallsAsync();
            if (result.OperationStatus != PhoneLineOperationStatus.Succeeded)
                throw new InvalidOperationException("Call list: " + result.OperationStatus);
            var calls = new Dictionary<string, PhoneCall>();
            var infos = new List<CallInfo>();
            foreach (var call in result.AllActivePhoneCalls)
            {
                var status = call.Status;
                bool live = status == PhoneCallStatus.Talking || status == PhoneCallStatus.Dialing;
                if (!live && status != PhoneCallStatus.Held && status != PhoneCallStatus.Incoming) continue;
                var audio = call.AudioDevice;
                calls[call.CallId] = call;
                // A ringing call is not on this PC yet, whatever it reports.
                infos.Add(new CallInfo(call.CallId, live, status != PhoneCallStatus.Incoming && audio == PhoneCallAudioDevice.LocalDevice,
                    status == PhoneCallStatus.Talking, $"{status}, {audio}"));
            }
            known = calls;
            return infos.ToArray();
        }

        // Only moves the sound of a call that is dialing or talking. Never answers a ringing one.
        public async Task<string> Move(string call)
        {
            if (!known.TryGetValue(call, out var found)) return "call gone";
            var status = found.Status;
            var before = found.AudioDevice;
            if (status != PhoneCallStatus.Talking && status != PhoneCallStatus.Dialing) return "not asked, " + status;
            var result = await found.ChangeAudioDeviceAsync(PhoneCallAudioDevice.LocalDevice);
            return $"{result}, {status}, {before} -> {found.AudioDevice}";
        }
    }
}
