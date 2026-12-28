using System;
using System.Linq;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;
using Windows.Media.Devices;

namespace Sideplay
{
    // Match the phone by its Windows container, never by a display name or
    // by taking the first available hands-free device.
    internal sealed class CallRoute
    {
        private const string Container = "System.Devices.ContainerId";
        private const string Instance = "System.Devices.DeviceInstanceId";
        private const string Parent = "System.Devices.Parent";
        private const string Prefix = @"SWD\MMDEVAPI\";
        private const string AudioEndpoints = "System.Devices.ClassGuid:=\"{c166523c-fe0c-4a94-a586-f1a80cfbbf3e}\"";
        internal const string Unavailable = "No hands-free connection for this phone. Choose this PC in the call’s audio menu, then try again.";

        internal readonly string PhoneInput, PhoneOutput, Mic, Output, MicName, OutputName;

        internal CallRoute(string phoneInput, string phoneOutput, string mic, string output, string micName, string outputName)
        {
            PhoneInput = phoneInput;
            PhoneOutput = phoneOutput;
            Mic = mic;
            Output = output;
            MicName = micName;
            OutputName = outputName;
        }

        internal bool Matches(CallRoute other) => other != null && PhoneInput == other.PhoneInput &&
            PhoneOutput == other.PhoneOutput && Mic == other.Mic && Output == other.Output;

        internal sealed class Endpoint
        {
            internal string Id, ParentId;
            internal Guid Group;

            internal static Endpoint Read(DeviceInformation device)
            {
                if (device == null) return null;
                device.Properties.TryGetValue(Container, out var group);
                device.Properties.TryGetValue(Parent, out var parent);
                device.Properties.TryGetValue(Instance, out var instance);
                Guid.TryParse(group?.ToString(), out var container);
                string id = device.Kind == DeviceInformationKind.Device ? device.Id : instance as string;
                return new Endpoint { Group = container, ParentId = parent as string,
                    Id = id != null && id.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) ? id.Substring(Prefix.Length) : null };
            }
        }

        internal static CallRoute Match(Guid phone, Endpoint[] devices, Endpoint mic, Endpoint output,
                                        string micName, string outputName, Func<string, int> flow)
        {
            if (phone == Guid.Empty) throw new InvalidOperationException(Unavailable);
            var pair = devices.Where(d => d.Group == phone && d.Id != null &&
                d.ParentId?.StartsWith(@"BTHHFENUM\BthHFPAudio\", StringComparison.OrdinalIgnoreCase) == true).ToArray();
            if (pair.Length != 2 || !string.Equals(pair[0].ParentId, pair[1].ParentId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(Unavailable);
            var input = pair.FirstOrDefault(d => flow(d.Id) == 1);
            var render = pair.FirstOrDefault(d => flow(d.Id) == 0);
            if (input == null || render == null) throw new InvalidOperationException(Unavailable);
            if (mic?.Id == null || output?.Id == null || mic.Group == phone || output.Group == phone ||
                mic.Id == input.Id || output.Id == render.Id || mic.Id == output.Id)
                throw new InvalidOperationException("Choose a PC microphone and headphones in Windows sound settings.");
            return new CallRoute(input.Id, render.Id, mic.Id, output.Id, micName, outputName);
        }

        internal sealed class Microphone
        {
            // An empty preference follows Windows. A specific interface ID pins that mic.
            public string Id { get; }
            public string Name { get; }

            internal Microphone(string id, string name) { Id = id; Name = name; }
        }

        internal static async Task<Microphone[]> Microphones()
        {
            var devices = await DeviceInformation.FindAllAsync(MediaDevice.GetAudioCaptureSelector());
            var inputs = devices.Where(d => d.IsEnabled)
                .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(d => new Microphone(d.Id, d.Name)).ToList();
            var defaultId = MediaDevice.GetDefaultAudioCaptureId(AudioDeviceRole.Default);
            var current = inputs.FirstOrDefault(m => m.Id == defaultId);
            if (current != null)
                inputs.Insert(0, new Microphone("", "Windows default · " + current.Name));
            return inputs.ToArray();
        }

        internal static async Task<CallRoute> Find(string source, string preferredMic)
        {
            var phone = Endpoint.Read(await DeviceInformation.CreateFromIdAsync(source, new[] { Container }));
            if (phone == null || phone.Group == Guid.Empty) throw new InvalidOperationException(Unavailable);
            var endpoints = await DeviceInformation.FindAllAsync(AudioEndpoints, new[] { Parent, Container },
                DeviceInformationKind.Device);
            var micId = string.IsNullOrEmpty(preferredMic)
                ? MediaDevice.GetDefaultAudioCaptureId(AudioDeviceRole.Default) : preferredMic;
            var outputId = MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default);
            var props = new[] { Container, Instance };
            var mic = string.IsNullOrEmpty(micId) ? null : await DeviceInformation.CreateFromIdAsync(micId, props);
            if (mic == null || !mic.IsEnabled)
                throw new InvalidOperationException("Microphone unavailable. Choose another microphone or reconnect it.");
            var output = string.IsNullOrEmpty(outputId) ? null : await DeviceInformation.CreateFromIdAsync(outputId, props);
            return Match(phone.Group, endpoints.Select(Endpoint.Read).ToArray(), Endpoint.Read(mic), Endpoint.Read(output),
                mic?.Name, output?.Name, CallAudio.DataFlow);
        }
    }
}
