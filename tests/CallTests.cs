using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Endpoint = Sideplay.CallRoute.Endpoint;
using Microphone = Sideplay.CallRoute.Microphone;

namespace Sideplay
{
    internal static class CallTests
    {
        private static void Require(bool condition, string label)
        {
            if (!condition) throw new Exception("Call test failed: " + label);
        }

        private static void Reject(Action test)
        {
            try { test(); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Expected an unavailable route.");
        }

        private static CallRoute CheckMatching()
        {
            var phone = Guid.NewGuid();
            var other = Guid.NewGuid();
            const string parent = @"BTHHFENUM\BthHFPAudio\sample";
            var incoming = new Endpoint { Id = "incoming", ParentId = parent, Group = phone };
            var outgoing = new Endpoint { Id = "outgoing", ParentId = parent, Group = phone };
            var music = new Endpoint { Id = "media", ParentId = @"BTHENUM\A2DP", Group = phone };
            var extra = new Endpoint { Id = "other", ParentId = parent, Group = other };
            var mic = new Endpoint { Id = "headset input", Group = other };
            var output = new Endpoint { Id = "headset output", Group = other };
            CallRoute Match(params Endpoint[] devices) => CallRoute.Match(phone, devices, mic, output,
                "Mic", "Headphones", id => id == "incoming" ? 1 : 0);
            var route = Match(music, outgoing, extra, incoming);
            Require(route.PhoneInput == incoming.Id && route.PhoneOutput == outgoing.Id &&
                route.Mic == mic.Id && route.Output == output.Id, "isolate phone and directions");
            Reject(() => Match(incoming, extra));
            Reject(() => Match(incoming, outgoing, outgoing));
            Reject(() => Match(music, outgoing));
            outgoing.ParentId += "2";
            Reject(() => Match(incoming, outgoing));
            outgoing.ParentId = parent;
            mic.Group = phone;
            Reject(() => Match(incoming, outgoing));
            return route;
        }

        private sealed class Sink : CallAudio.IRender
        {
            internal IntPtr Buffer;
            internal uint Requested, Released, Flags;
            public void GetBuffer(uint frames, out IntPtr data) { Requested = frames; data = Buffer; }
            public void ReleaseBuffer(uint frames, uint flags) { Released = frames; Flags = flags; }
        }

        private static void CheckPackets()
        {
            var data = Marshal.AllocHGlobal(8);
            var sink = new Sink { Buffer = Marshal.AllocHGlobal(8) };
            try
            {
                Marshal.WriteInt64(data, 0x1020304050607080L);
                Marshal.WriteInt64(sink.Buffer, 0);
                CallAudio.WritePacket(sink, data, 4, 0, 2, CancellationToken.None);
                Require(sink.Requested == 2 && sink.Released == 2 && sink.Flags == 0 &&
                    Marshal.ReadInt64(sink.Buffer) == 0x50607080, "copy only available PCM frames");
                CallAudio.WritePacket(sink, IntPtr.Zero, 4, 2, 4, CancellationToken.None);
                Require(sink.Released == 4 && sink.Flags == 2, "silent packet");
                sink.Requested = 0;
                CallAudio.WritePacket(sink, data, 4, 0, 0, CancellationToken.None);
                CallAudio.WritePacket(sink, data, 4, 0, 4, new CancellationToken(true));
                Require(sink.Requested == 0, "no writes when full or canceled");
            }
            finally
            {
                Marshal.FreeHGlobal(data);
                Marshal.FreeHGlobal(sink.Buffer);
            }
        }

        private static async Task Until(Func<bool> ready)
        {
            for (int i = 0; !ready() && i < 200; i++) await Task.Delay(10);
            Require(ready(), "timed out waiting for a call transition");
        }

        internal static async Task Run()
        {
            string key = @"Software\SideplayTest-" + Guid.NewGuid().ToString("N");
            try
            {
                await CheckControls(key);
                await CheckPicker(key);
            }
            finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(key, false); }
        }

        private static async Task CheckPicker(string key)
        {
            var route = CheckMatching();
            var system = new Microphone("", "Windows default");
            var usb = new Microphone("usb-id", "USB mic");
            var other = new Microphone("other-id", "USB mic");
            var choices = new[] { system, usb, other };
            string opened = null;
            Task<CallRoute> Find(string phone, string mic) => Task.FromResult(new CallRoute(
                route.PhoneInput, route.PhoneOutput, mic == "" ? route.Mic : mic, route.Output, "Mic", "Headphones"));
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var window = Program.LoadWindow();
                window.Opacity = 0;
                window.ShowInTaskbar = false;
                window.ShowActivated = false;
                var picker = (ComboBox)window.FindName("CallMic");
                void Click(string id) => ((Button)window.FindName(id)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                using (var panel = new CallPanel(window, () => { }, Find, (path, token, started) =>
                    {
                        opened = path.Mic;
                        started();
                        token.WaitHandle.WaitOne(5000);
                    }, () => Task.FromResult(choices), key))
                {
                    window.Show();
                    panel.Select("phone");
                    Click("CallOptions");
                    if (attempt == 0)
                    {
                        Require(picker.SelectedItem == system, "follow default initially");
                        picker.SelectedItem = usb;
                        Require(opened == null, "selection does not open mic");
                        Click("CallAction");
                        await Until(() => window.Title.Contains("mic on"));
                        Require(opened == usb.Id && !picker.IsEnabled, "use chosen mic and lock while forwarding");
                        Click("CallAction");
                        await Until(() => !panel.Busy);
                        Require(picker.IsEnabled && picker.SelectedItem == usb, "unlock on stop");
                        choices = new[] { system, other, usb };
                    }
                    else
                    {
                        Require(picker.SelectedItem == usb, "restore saved ID across restart and reorder");
                        choices = new[] { system, other };
                        Click("RefreshMics");
                        Require(picker.SelectedItem == null, "missing mic never falls back by name or default");
                        Click("CallAction");
                        Require(!panel.Busy, "no start without a selected microphone");
                        picker.SelectedItem = system;
                        Click("CallAction");
                        await Until(() => window.Title.Contains("mic on"));
                        Require(opened == route.Mic, "return to default");
                        panel.Stop();
                        await Until(() => !panel.Busy);
                    }
                    window.Close();
                }
            }
            Console.WriteLine("Mic selection, persistence, unplug, default and stop passed.");
        }

        private static async Task CheckControls(string key)
        {
            var route = CheckMatching();
            CheckPackets();
            var next = route;
            int starts = 0;
            var window = Program.LoadWindow();
            var title = window.Title;
            window.Opacity = 0;
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            var action = (Button)window.FindName("CallAction");
            void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using (var panel = new CallPanel(window, () => { }, (id, mic) => Task.FromResult(next),
                (path, token, started) =>
                {
                    Interlocked.Increment(ref starts);
                    started();
                    token.WaitHandle.WaitOne(5000);
                }, () => Task.FromResult(new[] { new Microphone("", "Default") }), key))
            {
                window.Show();
                panel.Select("phone");
                Click((Button)window.FindName("CallOptions"));
                Require(starts == 0 && action.IsEnabled && !panel.Busy, "preview never starts mic");
                next = new CallRoute(route.PhoneInput, route.PhoneOutput, "new mic", route.Output, "Mic", "Headphones");
                Click(action);
                Require(starts == 0 && !panel.Busy, "block substituted mic");
                next = route;
                Click(action);
                Click(action);
                await Until(() => window.Title.Contains("mic on"));
                Require(panel.Busy && starts == 1, "explicit start only");
                Click(action);
                await Until(() => !panel.Busy);
                Require(window.Title == title, "stop clears mic indicator");
                Click(action);
                await Until(() => starts == 2);
                window.Hide();
                await Until(() => !panel.Busy);
                window.Show();
                Require(starts == 2 && window.Title == title, "hide stops mic and restore never resumes");
                Click(action);
                await Until(() => starts == 3);
                panel.Select("another phone");
                await Until(() => !panel.Busy);
                Require(starts == 3, "changing phones stops forwarding");
                window.Close();
            }
            Console.WriteLine("Call route isolation, packet copying, silence, opt-in, stop, hide and device changes passed.");
        }
    }
}
