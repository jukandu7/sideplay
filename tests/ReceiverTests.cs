using System;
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
            public bool Open { get; private set; }
            public Task<string> Start() => Result.Task;
            public void Dispose() => Disposed = true;
            internal void Succeed() { Open = true; Result.SetResult(null); }
            internal void Drop() { Open = false; Changed?.Invoke(); }
        }

        private static void Require(bool condition, string label)
        {
            if (!condition) throw new Exception("Failed: " + label);
        }

        public static async Task Run()
        {
            Fake latest = null;
            var timer = new TaskCompletionSource<bool>();
            var receiver = new Receiver(action => action(), id => latest = new Fake(), (t, token) => timer.Task);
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
            await CheckPhonePicker();
            await CheckClosing();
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
            });
            using (var panel = new PanelController(window, false, receiver))
            {
                var iphone = new PlaybackSource("ios", "iPhone");
                var galaxy = new PlaybackSource("android-a", "Galaxy");
                var pixel = new PlaybackSource("android-b", "Pixel");
                panel.ShowSources(new[] { iphone, pixel, galaxy });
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
            var receiver = new Receiver(action => action(), id => device);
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
