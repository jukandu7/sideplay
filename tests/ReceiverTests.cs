using System;
using System.Threading.Tasks;
using System.Windows;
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
            await CheckClosing();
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
