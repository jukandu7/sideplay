using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Windows.Devices.Enumeration;

namespace Sideplay
{
    // Everything here is simulated. Nothing installs a package, asks for administrator
    // rights or registers a real phone.
    internal sealed class FakeSetup : CallSetup
    {
        internal SetupState Now = SetupState.Ready;
        internal string Result = "";
        internal int Installs;
        internal override SetupState Read() => Now;
        internal override Task<string> Install() { Installs++; return Task.FromResult(Result); }
    }

    internal sealed class FakePhone : ICallPhone
    {
        private volatile bool registered;
        internal volatile CallInfo[] Now = new CallInfo[0];
        internal volatile bool Hang, Broken, ConnectFails, NoLine;
        internal DeviceAccessStatus Access = DeviceAccessStatus.Allowed;
        internal int Moves, Registers, Reads, SlowRegister;

        public bool Registered { get => registered; set => registered = value; }
        public Task<DeviceAccessStatus> Request() => Task.FromResult(Access);
        public void Register() { Thread.Sleep(SlowRegister); Interlocked.Increment(ref Registers); registered = true; }
        public void Unregister() => registered = false;
        public Task<bool> Connect() => Task.FromResult(!ConnectFails);
        public Task<bool> FindLine() => Task.FromResult(!NoLine);
        public Task Move(string call) { Interlocked.Increment(ref Moves); return Task.CompletedTask; }

        public Task<CallInfo[]> Calls()
        {
            Interlocked.Increment(ref Reads);
            if (Hang) return new TaskCompletionSource<CallInfo[]>().Task;
            if (Broken) throw new InvalidOperationException("Simulated failure");
            return Task.FromResult(Now);
        }
    }

    internal static class LinkTests
    {
        private static void Require(bool condition, string label)
        {
            if (!condition) throw new Exception("Call link test failed: " + label);
        }

        private static async Task Until(Func<bool> ready, string label)
        {
            for (int i = 0; !ready() && i < 300; i++) await Task.Delay(10);
            Require(ready(), "timed out: " + label);
        }

        private static CallInfo[] Call(string id, bool here = false, bool live = true) => new[] { new CallInfo(id, live, here) };

        private static CallLink Link(Func<string, ICallPhone> open, Func<Task> sweep = null)
        {
            var ui = Dispatcher.CurrentDispatcher;
            return new CallLink(a => ui.InvokeAsync(a), id => Task.FromResult(open(id)), sweep,
                TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(20));
        }

        internal static async Task Run()
        {
            CheckSetup();
            await CheckCalls();
            await CheckFailures();
            await CheckPanel();
            await CheckMedia();
        }

        // Pretend removals. The check never removes the real package.
        private static void CheckRemoval()
        {
            var limit = TimeSpan.FromMilliseconds(150);
            int removed = 0;
            Task Remove() { removed++; return Task.CompletedTask; }
            bool closed = false;
            Require(CallRemoval.Finish(t => closed = true, () => false, () => { Require(closed, "wait for the old copy"); return Remove(); }, limit) == null && removed == 1, "removed");
            Require(CallRemoval.Finish(t => false, () => false, Remove, limit) == CallRemoval.Blocked && removed == 1, "the old copy stays open");
            Require(CallRemoval.Finish(t => true, () => true, Remove, limit) == CallRemoval.Blocked && removed == 1, "never remove from inside the package");
            Require(CallRemoval.Finish(t => true, () => false, () => throw new System.Runtime.InteropServices.COMException("No", unchecked((int)0x80073CFA)), limit).Contains("0x80073CFA"), "say why it failed");
            var never = new TaskCompletionSource<bool>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Require(CallRemoval.Finish(t => true, () => false, () => never.Task, limit) == CallRemoval.Slow && clock.ElapsedMilliseconds < 2000, "stop waiting");

            // A launch during the removal returns at once and is answered when the new copy is ready.
            string name = @"Local\Sideplay.Check." + Guid.NewGuid().ToString("N");
            Require(!Program.ShowRunning(new string[0], name), "nothing is running");
            using (var show = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, name))
            {
                clock.Restart();
                CallRemoval.Finish(t => true, () => false, () =>
                {
                    Require(Program.ShowRunning(new string[0], name), "launch during the removal");
                    return Task.CompletedTask;
                }, limit);
                Require(clock.ElapsedMilliseconds < 1000 && show.WaitOne(0), "the launch is remembered");
                Require(Program.ShowRunning(new[] { StartupSetting.TrayArgument }, name) && !show.WaitOne(0), "a tray start stays quiet");
            }
            Console.WriteLine("Simulated call setup removal, failure, timeout and launch passed.");
        }

        private static void CheckSetup()
        {
            const string here = @"C:\Apps\Sideplay";
            Require(CallSetup.Resolve(false, false, here, here) == SetupState.Unsupported, "older Windows");
            Require(CallSetup.Resolve(true, false, null, here) == SetupState.Needed &&
                CallSetup.Resolve(true, false, "", here) == SetupState.Needed, "not installed");
            Require(CallSetup.Resolve(true, false, @"D:\Old", here) == SetupState.Needed, "moved to another folder");
            Require(CallSetup.Resolve(true, false, @"c:\apps\sideplay\", here) == SetupState.Stuck, "installed without identity");
            Require(CallSetup.Resolve(true, true, here, here) == SetupState.Ready, "ready");
            Require(CallSetup.ShouldRelaunch(new[] { "--tray" }, SetupState.Stuck), "relaunch once");
            Require(!CallSetup.ShouldRelaunch(new[] { "--tray", CallSetup.PackagedArgument }, SetupState.Stuck), "never relaunch twice");
            foreach (var state in new[] { SetupState.Unsupported, SetupState.Needed, SetupState.Ready })
                Require(!CallSetup.ShouldRelaunch(new string[0], state), "no relaunch when " + state);
            Require(!CallSetup.HasIdentity(), "the check runs without a package identity");
            CheckRemoval();
            Console.WriteLine("Simulated setup states and relaunch guard passed.");
        }

        private static async Task CheckCalls()
        {
            FakePhone first = new FakePhone { Registered = true }, second = new FakePhone();
            bool swept = false, sweptFirst = false;
            using (var link = Link(id => { sweptFirst = swept; return id == "a" ? first : second; },
                async () => { await Task.Delay(30); swept = true; }))
            {
                link.Follow("a");
                Require(link.State == CallState.Connecting, "connecting");
                await Until(() => link.State == CallState.Ready, "ready");
                Require(sweptFirst && first.Registered && first.Registers == 1, "leftover registration is replaced");

                first.Now = Call("1");
                await Until(() => link.State == CallState.OnPhone && first.Moves == 1, "ask once");
                await Task.Delay(80);
                Require(first.Moves == 1, "one request per call");
                first.Now = Call("1", here: true);
                await Until(() => link.State == CallState.Here, "on this PC");
                first.Now = Call("1");
                await Until(() => link.State == CallState.OnPhone, "moved back");
                await Task.Delay(80);
                Require(first.Moves == 1, "leave a call the user moved back");
                first.Now = new CallInfo[0];
                await Until(() => link.State == CallState.Ready, "ended");

                first.Now = Call("2", here: true);
                await Until(() => link.State == CallState.Here, "answered here");
                first.Now = Call("2");
                await Until(() => link.State == CallState.OnPhone, "picked the phone");
                first.Now = Call("3", live: false);
                await Until(() => link.State == CallState.Ready, "held call");
                Require(first.Moves == 1, "no request for a call that began here or is held");
                first.Now = Call("4");
                await Until(() => first.Moves == 2, "next call");

                link.Follow("b");
                await Until(() => link.State == CallState.Ready && second.Registered, "switched phone");
                Require(!first.Registered, "release the previous phone");
                link.Follow(null);
                Require(link.State == CallState.Off, "off after disconnect");
                await Until(() => !second.Registered, "release on disconnect");
                link.Follow("b");
                await Until(() => second.Registered && link.State == CallState.Ready, "reconnect");
            }
            Require(!second.Registered, "release on exit");
            Console.WriteLine("Simulated call moves, moving back, phone switch, disconnect and exit passed.");
        }

        private static async Task CheckFailures()
        {
            foreach (var access in new[] { DeviceAccessStatus.DeniedBySystem, DeviceAccessStatus.DeniedByUser })
            {
                var refused = new FakePhone { Access = access };
                using (var link = Link(id => refused))
                {
                    link.Follow("a");
                    await Until(() => link.State == CallState.Problem, "refused");
                    Require(link.Problem == (access == DeviceAccessStatus.DeniedBySystem ? CallLink.Denied : CallLink.Refused) &&
                        refused.Registers == 0, "refusal message without registering");
                }
            }

            var phone = new FakePhone();
            using (var link = Link(id => phone))
            {
                link.Follow("a");
                await Until(() => link.State == CallState.Ready, "ready before a hang");
                phone.Hang = true;
                await Until(() => phone.Registers >= 2, "start over after repeated timeouts");
                phone.Hang = false;
                await Until(() => link.State == CallState.Ready, "recover after timeouts");
                phone.Broken = true;
                await Until(() => link.State == CallState.Problem, "give up");
                Require(link.Problem == CallLink.Failed && !phone.Registered, "released after giving up");
            }

            foreach (var broken in new[] { new FakePhone { ConnectFails = true }, new FakePhone { NoLine = true } })
                using (var link = Link(id => broken))
                {
                    link.Follow("a");
                    await Until(() => link.State == CallState.Problem, "no connection or line");
                    Require(!broken.Registered && broken.Registers == 3, "three tries, then released");
                }

            var slow = new FakePhone { SlowRegister = 400 };
            using (var link = Link(id => slow))
            {
                link.Follow("a");
                await Task.Delay(50);
                link.Follow(null);
            }
            await Until(() => slow.Registers > 0 && !slow.Registered, "undo a late registration");

            var stuck = new FakePhone();
            var closing = Link(id => stuck);
            closing.Follow("a");
            await Until(() => closing.State == CallState.Ready, "ready before exit");
            stuck.Hang = true;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            closing.Dispose();
            Require(clock.ElapsedMilliseconds < 1000 && !stuck.Registered, "exit is quick while Windows hangs");
            Console.WriteLine("Simulated refusals, timeouts, recovery, late registration and quick exit passed.");
        }

        private static async Task CheckPanel()
        {
            var window = Program.LoadWindow();
            T Get<T>(string name) where T : FrameworkElement => (T)window.FindName(name);
            string Summary() => Get<TextBlock>("CallSummary").Text;
            bool Shown(string name) => Get<FrameworkElement>(name).Visibility == Visibility.Visible;
            var setup = new FakeSetup { Now = SetupState.Needed };
            int reopened = 0, removed = 0;
            using (var panel = new CallPanel(window, () => { }, () => false, () => Task.FromResult(new MicList(new Microphone[0], "")),
                id => { }, TimeSpan.FromHours(1), setup, null, () => reopened++, () => removed++))
            {
                Require(Summary() == "Setup needed" && Shown("CallSetup") && !Shown("CallRemove"), "setup needed");
                await panel.Install();
                Require(reopened == 0 && !Shown("CallProblem") && Get<Button>("CallSetup").IsEnabled, "a declined prompt stays quiet");
                setup.Result = "Simulated failure";
                await panel.Install();
                Require(reopened == 0 && Shown("CallProblem") && Summary() == "Needs attention", "show a setup failure");
                setup.Result = null;
                Get<Button>("CallSetup").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => reopened == 1, "reopen after setup");
                Require(setup.Installs == 3, "one install per click");
            }

            window = Program.LoadWindow();
            using (var panel = new CallPanel(window, () => { }, () => false, () => Task.FromResult(new MicList(new Microphone[0], "")),
                id => { }, TimeSpan.FromHours(1), new FakeSetup { Now = SetupState.Unsupported }))
                Require(Summary() == "Needs Windows 11" && !Shown("CallSetup") && !Shown("CallRemove"), "older Windows");

            window = Program.LoadWindow();
            var phone = new FakePhone();
            using (var link = Link(id => phone))
            using (var panel = new CallPanel(window, () => { }, () => false, () => Task.FromResult(new MicList(new Microphone[0], "")),
                id => { }, TimeSpan.FromHours(1), new FakeSetup(), link, null, () => removed++))
            {
                Require(Summary() == "Connect your phone" && !Shown("CallSetup") && Shown("CallRemove"), "set up");
                link.Follow("a");
                await Until(() => Summary() == "Ready for calls", "ready text");
                phone.Now = Call("1");
                await Until(() => Summary() == "Call on the phone" && panel.Active, "phone text");
                phone.Now = Call("1", here: true);
                await Until(() => Summary() == "Call on this PC" && panel.Active, "PC text");
                phone.Now = new CallInfo[0];
                await Until(() => Summary() == "Ready for calls" && !panel.Active, "ended text");
                Get<Button>("CallRemove").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(removed == 1, "remove");
            }
            Console.WriteLine("Simulated setup button, status text and removal request passed.");
        }

        private sealed class Music : IPlayback
        {
            public event Action Changed { add { } remove { } }
            public bool Open { get; private set; }
            public Task<string> Start() { Open = true; return Task.FromResult<string>(null); }
            public void Dispose() => Open = false;
        }

        private static async Task CheckMedia()
        {
            var window = Program.LoadWindow();
            var ui = Dispatcher.CurrentDispatcher;
            var receiver = new Receiver(a => ui.InvokeAsync(a), id => new Music(), (time, token) => Task.CompletedTask);
            int opens = 0;
            using (var panel = new PanelController(window, false, receiver, callSetup: new FakeSetup(),
                openCalls: id => { opens++; throw new InvalidOperationException("Simulated call failure"); }))
            {
                panel.ShowSources(new[] { new PlaybackSource("a", "Phone") });
                Require(opens == 0, "calls wait for music");
                receiver.Connect("a");
                await Until(() => receiver.State == Phase.Connected && opens > 0, "music connects");
                await Task.Delay(100);
                Require(receiver.State == Phase.Connected && ((TextBlock)window.FindName("Status")).Text == "Connected",
                    "a call failure leaves music connected");
                receiver.Stop();
                Require(receiver.State == Phase.Idle, "music disconnects");
                panel.Exit();
            }
            Console.WriteLine("Simulated music with failing calls passed.");
        }
    }
}
