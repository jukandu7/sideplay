using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Sideplay
{
    internal static class CallTests
    {
        private static void Require(bool condition, string label)
        {
            if (!condition) throw new Exception("Call test failed: " + label);
        }

        private static async Task Until(Func<bool> ready)
        {
            for (int i = 0; !ready() && i < 200; i++) await Task.Delay(10);
            Require(ready(), "timed out waiting for a call update");
        }

        private static Task<MicList> NoMics() => Task.FromResult(new MicList(new Microphone[0], ""));

        internal static async Task Run()
        {
            await CheckIndicator();
            await CheckPolling();
            CheckRoles();
            await CheckMics();
        }

        private static async Task CheckIndicator()
        {
            var window = Program.LoadWindow();
            var title = window.Title;
            var summary = (TextBlock)window.FindName("CallSummary");
            Func<bool> read = () => false;
            int repaints = 0;
            var panel = new CallPanel(window, () => repaints++, () => read(),
                NoMics, id => { }, TimeSpan.FromHours(1), new FakeSetup());
            await panel.Check();
            Require(!panel.Active && summary.Text == "Connect your phone" && repaints == 0, "idle without a call");
            read = () => true;
            await panel.Check();
            await panel.Check();
            Require(panel.Active && summary.Text == "Call active" && repaints == 1, "show a call once");
            Require(window.Title == title, "title keeps only the version");
            read = () => throw new InvalidOperationException("Simulated API failure");
            await panel.Check();
            Require(!panel.Active && summary.Text == "Connect your phone" && repaints == 2, "clear after an API failure");
            read = () => true;
            await panel.Check();
            Require(panel.Active, "recover after an API failure");
            read = () => false;
            await panel.Check();
            Require(!panel.Active && repaints == 4, "clear when the call ends");

            using (var gate = new ManualResetEventSlim())
            {
                read = () => { gate.Wait(5000); return true; };
                var pending = panel.Check();
                panel.Dispose();
                gate.Set();
                await pending;
            }
            Require(!panel.Active && repaints == 4 && !panel.Watching, "ignore a late result after dispose");
            Require(PanelController.TrayText(true, "Connected") == "Sideplay · Call active · Connected" &&
                PanelController.TrayText(false, "Ready") == "Sideplay · Ready" &&
                PanelController.TrayText(true, "Receiving audio").Length < 64, "tray tooltip");
            Console.WriteLine("Simulated call indicator on, off, API failure, tray text and dispose passed.");
        }

        private static async Task CheckPolling()
        {
            int reads = 0;
            var panel = new CallPanel(Program.LoadWindow(), () => { },
                () => { Interlocked.Increment(ref reads); return true; },
                NoMics, id => { }, TimeSpan.FromMilliseconds(20), new FakeSetup());
            await Until(() => reads >= 2 && panel.Active);
            panel.Dispose();
            await Task.Delay(50);
            int stopped = reads;
            await Task.Delay(150);
            Require(reads == stopped, "polling stops on dispose");
            Console.WriteLine("Simulated call polling and stop passed.");
        }

        private static void CheckRoles()
        {
            var phone = Guid.NewGuid();
            Require(DefaultMic.IsPhone(phone, new[] { phone }) && !DefaultMic.IsPhone(Guid.NewGuid(), new[] { phone }) &&
                !DefaultMic.IsPhone(Guid.Empty, new[] { Guid.Empty }), "hide only the phone's own input");
            const string endpoint = "{0.0.1.00000000}.{01234567-89ab-cdef-0123-456789abcdef}";
            Require(DefaultMic.EndpointId(@"\\?\SWD#MMDEVAPI#" + endpoint + "#{interface}") == endpoint, "endpoint ID");
            bool rejected = false;
            try { DefaultMic.EndpointId(endpoint.Replace("0.0.1", "0.0.0")); }
            catch (ArgumentException) { rejected = true; }
            Require(rejected, "reject an output device");

            var roles = new[] { "a", "b", "c" };
            DefaultMic.Change("new", role => roles[role], (id, role) => roles[role] = id);
            Require(string.Join(",", roles) == "new,new,new", "change every role");
            for (int bad = 0; bad < 3; bad++)
            {
                roles = new[] { "a", "b", "c" };
                bool failed = false;
                try
                {
                    DefaultMic.Change("new", role => roles[role], (id, role) =>
                    {
                        if (role == bad) throw new InvalidOperationException("Simulated failure");
                        roles[role] = id;
                    });
                }
                catch (InvalidOperationException) { failed = true; }
                Require(failed && string.Join(",", roles) == "a,b,c", "roll back every changed role");
            }
            Console.WriteLine("Simulated default mic roles, rollback and phone input filter passed.");
        }

        private static async Task CheckMics()
        {
            var window = Program.LoadWindow();
            var picker = (ComboBox)window.FindName("CallMic");
            var error = (TextBlock)window.FindName("CallError");
            var details = (FrameworkElement)window.FindName("CallDetails");
            void Toggle() => ((Button)window.FindName("CallOptions")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            string Selected() => (picker.SelectedItem as Microphone)?.Id;
            string current = "usb";
            int writes = 0;
            bool fail = false;
            Task<MicList> List() => Task.FromResult(new MicList(new[] { new Microphone("headset", "Mic"),
                new Microphone("usb", "Mic"), new Microphone("webcam", "Webcam") }, current));
            Func<Task<MicList>> list = List;
            using (var panel = new CallPanel(window, () => { }, () => false, () => list(), id =>
                {
                    writes++;
                    if (fail) throw new InvalidOperationException("Simulated failure");
                    current = id;
                }, TimeSpan.FromHours(1), new FakeSetup(), openMic: MicTests.Pretend, playMic: MicTests.PretendPlay))
            {
                await panel.RefreshMics();
                Require(Selected() == "usb" && picker.IsEnabled && details.Visibility == Visibility.Collapsed, "show the Windows default");
                current = "webcam";
                Toggle();
                await panel.RefreshMics();
                Require(Selected() == "webcam" && details.Visibility == Visibility.Visible, "follow an outside change");
                current = "phone";
                await panel.RefreshMics();
                Require(picker.SelectedItem == null, "never guess when the default is not listed");
                Require(writes == 0, "loading and refreshing never change Windows");

                picker.SelectedIndex = 0;
                await Until(() => picker.IsEnabled && Selected() == "headset");
                Require(writes == 1 && current == "headset" && error.Visibility == Visibility.Collapsed, "a pick changes Windows once");
                fail = true;
                picker.SelectedIndex = 1;
                await Until(() => picker.IsEnabled && error.Visibility == Visibility.Visible);
                Require(writes == 2 && Selected() == "headset", "a failure shows a message and the real default");
                fail = false;
                picker.SelectedIndex = 1;
                await Until(() => picker.IsEnabled && Selected() == "usb");
                Require(writes == 3 && error.Visibility == Visibility.Collapsed, "a later pick clears the message");

                var slow = new TaskCompletionSource<MicList>();
                list = () => slow.Task;
                var stale = panel.RefreshMics();
                list = List;
                await panel.RefreshMics();
                slow.SetResult(new MicList(new Microphone[0], ""));
                await stale;
                Require(Selected() == "usb", "ignore a stale list");
                list = () => throw new InvalidOperationException("Simulated failure");
                await panel.RefreshMics();
                Require(!picker.IsEnabled && writes == 3, "unreadable list");
                list = List;
                await panel.RefreshMics();

                // A mic test locks the list until it is over.
                window.ShowActivated = false;
                window.ShowInTaskbar = false;
                window.Opacity = 0;
                window.Show();
                var test = (Button)window.FindName("MicTest");
                void Test() => test.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                double height = details.ActualHeight;
                picker.IsDropDownOpen = true;
                Test();
                Require(!picker.IsDropDownOpen && !picker.IsEnabled && (string)test.Content == "Stop", "a test closes and locks the list");
                await panel.RefreshMics();
                window.UpdateLayout();
                Require(!picker.IsEnabled && Selected() == "usb" && details.ActualHeight == height, "a refresh keeps it locked and nothing moves");
                await Check.Render(window, @"obj\mic-locked.png");
                Test();
                Require(picker.IsEnabled && (string)test.Content == "Test mic", "open again after the test");
                MicTests.Speak(true);
                Test();
                await Until(() => ((TextBlock)window.FindName("MicResult")).Text == MicTest.Heard);
                Test();
                Require(!picker.IsEnabled && (string)test.Content == "Stop", "locked during the playback too");
                Test();
                Require(picker.IsEnabled, "open again after the playback");
                MicTests.Speak(false);
                Test();
                window.Hide();
                Require(picker.IsEnabled, "hiding opens it again");
                Toggle();
                Require(details.Visibility == Visibility.Collapsed, "collapse");
            }
            Console.WriteLine("Simulated mic picks, outside changes, failure message and stale lists passed.");
        }
    }
}
