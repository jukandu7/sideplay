using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Sideplay
{
    internal static class ReceiverTests
    {
        private sealed class Fake : IPlayback
        {
            internal readonly TaskCompletionSource<string> Result = new TaskCompletionSource<string>();
            internal bool Disposed;
            public event Action Changed;
            private bool open;
            public int StateReads;
            internal bool FailRead;
            public bool Open
            {
                get
                {
                    StateReads++;
                    if (FailRead) throw new InvalidOperationException("Transient read failure");
                    return open;
                }
            }
            public Task<string> Start() => Result.Task;
            public void Dispose() => Disposed = true;
            internal void Succeed() { open = true; Result.SetResult(null); }
            internal void Drop(bool notify = true) { open = false; if (notify) Changed?.Invoke(); }
        }

        private static void Require(bool condition, string label)
        {
            if (!condition) throw new Exception("Failed: " + label);
        }

        private static Task NoWait(TimeSpan duration, CancellationToken token) => Task.CompletedTask;

        public static async Task Run()
        {
            Fake latest = null;
            var timer = new TaskCompletionSource<bool>();
            var receiver = new Receiver(action => action(), id => latest = new Fake(), (t, token) => t.TotalSeconds >= 3 ? timer.Task : Task.CompletedTask);
            receiver.Reconnect = true;
            receiver.Connect("A");
            var first = latest;
            receiver.Stop();
            receiver.Connect("B");
            first.Succeed();
            await Dispatcher.Yield();
            Require(first.Disposed && receiver.State == Phase.Connecting, "ignore canceled completion");
            latest.Result.SetResult("Timed out");
            await Dispatcher.Yield();
            Require(!receiver.Busy && latest.Disposed, "first failure does not retry");
            receiver.Connect("B");
            latest.Succeed();
            await Dispatcher.Yield();
            first.Drop();
            Require(receiver.State == Phase.Connected, "ignore old events");
            latest.Drop();
            Require(receiver.State == Phase.Waiting && latest.Disposed, "reconnect after drop");
            timer.SetResult(true);
            await Dispatcher.Yield();
            Require(receiver.State == Phase.Connecting && !latest.Disposed, "retry timer");
            latest.Succeed();
            await Dispatcher.Yield();
            timer = new TaskCompletionSource<bool>();
            latest.Drop();
            receiver.Stop();
            timer.SetResult(true);
            await Dispatcher.Yield();
            Require(!receiver.Busy && latest.Disposed, "cancel pending retry");
            receiver.Reconnect = false;
            receiver.Connect("A");
            latest.Succeed();
            await Dispatcher.Yield();
            latest.Drop();
            Require(!receiver.Busy && latest.Disposed, "no automatic connection by default");
            Console.WriteLine("Simulated Bluetooth state tests passed.");
            await CheckQuickReconnect();
            CheckSilentLink();
            await CheckPhonePicker();
            await CheckClosing();
        }

        private static async Task CheckQuickReconnect()
        {
            Fake device = null;
            var gate = new TaskCompletionSource<bool>();
            TimeSpan pending = TimeSpan.Zero;
            int attempts = 0;
            var receiver = new Receiver(action => action(), id =>
            {
                Require(id == "phone", "retry the same device");
                attempts++;
                return device = new Fake();
            }, (duration, token) =>
            {
                pending = duration;
                gate = new TaskCompletionSource<bool>();
                return gate.Task;
            });

            receiver.Connect("phone");
            device.Succeed();
            await Dispatcher.Yield();
            Require(receiver.State == Phase.Connecting && pending.TotalSeconds == 1, "confirm before connected");
            gate.SetResult(true);
            await Dispatcher.Yield();
            Require(receiver.State == Phase.Connected, "confirmed link");
            receiver.Stop();
            receiver.Connect("phone");
            Require(attempts == 1 && pending.TotalSeconds > 0 && pending.TotalSeconds <= 2, "wait for teardown");
            gate.SetResult(true);
            await Dispatcher.Yield();
            Require(attempts == 2, "quick reconnect opens exactly once");
            device.Succeed();
            await Dispatcher.Yield();
            device.Drop();
            gate.SetResult(true);
            await Dispatcher.Yield();
            Require(receiver.State == Phase.Waiting && pending.TotalSeconds == 3, "recover a brief open");
            gate.SetResult(true);
            await Dispatcher.Yield();
            device.Succeed();
            await Dispatcher.Yield();
            device.Drop();
            gate.SetResult(true);
            await Dispatcher.Yield();
            Require(attempts == 3 && !receiver.Busy, "limit manual setup recovery to one retry");

            receiver.Reconnect = true;
            receiver.Connect("phone");
            gate.SetResult(true);
            await Dispatcher.Yield();
            foreach (int seconds in new[] { 3, 8, 15, 30, 30 })
            {
                // Windows can return success with State already closed.
                device.Result.SetResult(null);
                await Dispatcher.Yield();
                gate.SetResult(true);
                await Dispatcher.Yield();
                Require(receiver.State == Phase.Waiting && pending.TotalSeconds == seconds, "unstable open backoff");
                gate.SetResult(true);
                await Dispatcher.Yield();
            }
            device.Succeed();
            await Dispatcher.Yield();
            receiver.Stop();
            gate.SetResult(true);
            await Dispatcher.Yield();
            Require(!receiver.Busy && device.Disposed && device.StateReads == 0, "cancel before state read");
            int prior = attempts;
            receiver.Connect("phone");
            receiver.Stop();
            gate.SetResult(true);
            await Dispatcher.Yield();
            Require(!receiver.Busy && attempts == prior, "cancel during teardown");
            Console.WriteLine("Quick reconnect, early closure, backoff and cancellation passed.");
        }

        private static void CheckSilentLink()
        {
            var signal = new SignalMonitor(TimeSpan.Zero);
            Require(!signal.Observe(0, TimeSpan.FromSeconds(3)) && signal.State == SignalState.Unknown, "startup grace");
            Require(signal.Observe(0, TimeSpan.FromSeconds(4)) && signal.State == SignalState.Silent, "silent link");
            Require(signal.Observe(.1f, TimeSpan.FromSeconds(5)) && signal.State == SignalState.Receiving, "signal returns");
            Require(!signal.Observe(.3f, TimeSpan.FromSeconds(8)), "steady audio");
            Require(!signal.Observe(0, TimeSpan.FromSeconds(11)), "short gap");
            Require(signal.Observe(0, TimeSpan.FromSeconds(12)) && signal.State == SignalState.Silent, "pause");
            signal.Observe(.07f, TimeSpan.FromSeconds(13));
            Require(!signal.Observe(.07f, TimeSpan.FromSeconds(20)), "allow sustained peaks");
            Require(signal.Observe(.07f, TimeSpan.FromSeconds(21)) && signal.State == SignalState.Unchanged, "held meter");
            Require(signal.Observe(.08f, TimeSpan.FromSeconds(22)) && signal.State == SignalState.Receiving, "meter moves again");

            var window = Program.LoadWindow();
            var action = (Button)window.FindName("Action");
            var phone = new PlaybackSource("ios", "iPhone");
            Fake device = null;
            int attempts = 0;
            var receiver = new Receiver(action => action(), id =>
            {
                Require(id == phone.Id, "reopen the same phone");
                attempts++;
                device = new Fake();
                device.Succeed();
                return device;
            }, NoWait);
            using (var panel = new PanelController(window, false, receiver, connectOnce: true))
            {
                panel.ShowSources(new[] { phone });
                Require(receiver.State == Phase.Connected && attempts == 1, "explicit single phone connection");
                receiver.Reconnect = true;
                var original = device;
                receiver.VerifyLink();
                device.FailRead = true;
                receiver.VerifyLink();
                device.FailRead = false;
                Require(attempts == 1 && !device.Disposed, "keep an open or unconfirmed link");
                original.Drop(notify: false);
                receiver.VerifyLink();
                Require(original.Disposed && attempts == 2 && receiver.State == Phase.Connected, "recover missed closure");
                original.Drop();
                receiver.VerifyLink();
                Require(!device.Disposed && attempts == 2, "ignore stale drop after recovery");
                receiver.Reconnect = false;
                device.Drop(notify: false);
                receiver.VerifyLink();
                Require(device.Disposed && !receiver.Busy && attempts == 2, "respect disabled reconnect");
                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(receiver.State == Phase.Connected && attempts == 3, "manual connect");
                receiver.Reconnect = true;
                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                receiver.VerifyLink();
                panel.ShowSources(new[] { phone });
                Require(!receiver.Busy && attempts == 3, "manual disconnect stays disconnected");
                panel.Exit();
            }
            Console.WriteLine("Phone signal, pause, missed disconnects and manual controls passed.");
        }

        private static async Task CheckPhonePicker()
        {
            var window = Program.LoadWindow();
            var phones = (ComboBox)window.FindName("Phones");
            var action = (Button)window.FindName("Action");
            string opened = null;
            var receiver = new Receiver(post => post(), id =>
            {
                opened = id;
                var device = new Fake();
                device.Succeed();
                return device;
            }, NoWait);
            using (var panel = new PanelController(window, false, receiver, connectOnce: true))
            {
                var iphone = new PlaybackSource("ios", "iPhone");
                var galaxy = new PlaybackSource("android-a", "Galaxy");
                var pixel = new PlaybackSource("android-b", "Pixel");
                panel.ShowSources(new[] { iphone, pixel, galaxy });
                Require(opened == null, "never guess between multiple phones");
                Require(phones.Items.Count == 3 && phones.SelectedItem == galaxy, "alphabetical phone list");
                phones.SelectedItem = pixel;
                panel.ShowSources(new[] { iphone, new PlaybackSource(pixel.Id, "My phone"), galaxy });
                Require(((PlaybackSource)phones.SelectedItem).Id == pixel.Id, "keep selected Android ID on refresh");
                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Dispatcher.Yield();
                Require(opened == pixel.Id && receiver.State == Phase.Connected, "open selected Android source");
                receiver.Stop();
                phones.SelectedItem = iphone;
                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Dispatcher.Yield();
                Require(opened == iphone.Id && receiver.State == Phase.Connected, "switch to iPhone");
                panel.Exit();
            }
            Console.WriteLine("Simulated Android and iPhone selection, refresh and switching passed.");
        }

        private static async Task CheckClosing()
        {
            var device = new Fake();
            var receiver = new Receiver(action => action(), id => device, NoWait);
            var window = Program.LoadWindow();
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.Opacity = 0;
            bool closed = false;
            window.Closed += (s, e) => closed = true;
            using (var panel = new PanelController(window, false, receiver))
            {
                receiver.Connect("simulated");
                device.Succeed();
                await Dispatcher.Yield();
                for (int i = 0; i < 2; i++)
                {
                    window.Show();
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    Require(window.IsVisible, "restore hidden window");
                    window.Close();
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    Require(!window.IsVisible && !closed, "close hides the window");
                    Require(receiver.State == Phase.Connected && !device.Disposed, "playback survives closing");
                }
                panel.Exit();
                Require(closed, "tray exit closes the hidden window");
            }
            Require(device.Disposed, "exit releases playback");
            Console.WriteLine("Close, restore, close again and tray exit passed with simulated playback.");
        }
    }
}
