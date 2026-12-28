using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Sideplay
{
    internal static class FinderTests
    {
        private const string Address = "&0&001122334455_C00000000#{x}\\SNK";
        private static readonly PlaybackSource Old = new PlaybackSource("BTHENUM#a" + Address, "iPhone");
        private static readonly PlaybackSource Renewed = new PlaybackSource("BTHENUM#b" + Address, "iPhone");
        private static readonly PlaybackSource Other = new PlaybackSource("BTHENUM#c&0&AABBCCDDEEFF_C00000000#{x}\\SNK", "Galaxy");

        private sealed class FakeFinder : PhoneFinder
        {
            internal Func<Task<FoundPhones>> Next = () => Task.FromResult(new FoundPhones(new PlaybackSource[0]));
            internal int Scans;
            internal override bool Watching => true;
            internal override void Watch() { }
            internal override Task<FoundPhones> Find(string remembered) { Scans++; return Next(); }
            internal void Show(params PlaybackSource[] phones) => Say(NoPhone.NotPaired, phones);
            internal void Say(NoPhone reason, params PlaybackSource[] phones)
            {
                Next = () => Task.FromResult(new FoundPhones(phones, reason));
                Changed();
            }
        }

        private sealed class FakePlayback : IPlayback
        {
            internal bool Up = true, Hang, Disposed;
            public event Action Changed;
            public bool Open => Up;
            public Task<string> Start() => Hang ? new TaskCompletionSource<string>().Task : Task.FromResult(Up ? null : "Refused");
            public void Dispose() => Disposed = true;
            internal void Drop() { Up = false; Changed?.Invoke(); }
        }

        private static void Require(bool condition, string label)
        {
            if (!condition) throw new Exception("Phone list test failed: " + label);
        }

        private static async Task Until(Func<bool> ready, string label)
        {
            for (int i = 0; !ready() && i < 200; i++) await Task.Delay(10);
            Require(ready(), label);
        }

        private sealed class Stage : IDisposable
        {
            internal readonly Window Window = Program.LoadWindow();
            internal readonly FakeFinder Finder = new FakeFinder();
            internal readonly Receiver Receiver;
            internal readonly PanelController Panel;
            internal FakePlayback Device;
            internal string Opened;
            internal T Get<T>(string name) => (T)(object)Window.FindName(name);
            internal ComboBox Phones => Get<ComboBox>("Phones");
            internal Button Action => Get<Button>("Action");
            internal string Hint => Get<TextBlock>("Hint").Text;
            internal PlaybackSource[] Rows => Phones.Items.OfType<PlaybackSource>().ToArray();
            internal int Count => Rows.Count(p => p.Kind == "Phone");
            internal bool Paired;
            // Without phones the list still opens, says why and offers pairing.
            internal bool Empty => Phones.IsEnabled && Rows.Length == 2 && Rows[0].Kind == "Note" && Rows[1].Kind == "Pair" && Phones.SelectedItem == null;

            // Waits between attempts never end, so a retry stays in progress.
            internal Stage(string key, bool up = true, bool hang = false)
            {
                Receiver = new Receiver(act => act(), id => { Opened = id; return Device = new FakePlayback { Up = up, Hang = hang }; },
                    (time, token) => time.TotalSeconds < 2 ? Task.CompletedTask : new TaskCompletionSource<bool>().Task);
                Panel = new PanelController(Window, false, Receiver, memory: new LastSession(key), phoneFinder: Finder) { OpenPairing = () => Paired = true };
            }

            internal void Click() => Action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            public void Dispose() { Panel.Exit(); Panel.Dispose(); }
        }

        internal static async Task Run()
        {
            Require(PhoneFinder.Same(Old.Id, Renewed.Id) && !PhoneFinder.Same(Old.Id, Other.Id) && !PhoneFinder.Same(null, null) &&
                PhoneFinder.Address("simulated") == null, "match a phone by its address");
            string key = @"Software\SideplayTest-" + Guid.NewGuid().ToString("N");
            try
            {
                var memory = new LastSession(key);
                memory.Save(Old.Id, true);
                await Late(key);
                await Troubled(key);
                await Picking(key);
                await Listing(key);
                await Calling(key);
                await Ending(key);
            }
            finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(key, false); }
            CheckLog();
        }

        private static async Task Late(string key)
        {
            using (var stage = new Stage(key))
            {
                stage.Finder.Next = () => Task.FromResult(new FoundPhones(new PlaybackSource[0], NoPhone.Off));
                await stage.Panel.Scan();
                Require(stage.Empty && stage.Get<TextBlock>("Status").Text == "Bluetooth off" && stage.Hint.StartsWith("Bluetooth is off"), "say Bluetooth is off");
                stage.Finder.Say(NoPhone.Forgotten);
                await Until(() => stage.Hint.StartsWith("Windows no longer has your phone paired"), "say the phone is no longer paired");
                Require(stage.Empty && stage.Action.IsEnabled && (string)stage.Action.Content == "Pair a device" && !stage.Receiver.Busy, "offer pairing");
                await Check.Render(stage.Window, @"obj\empty.png");
                // Any number of empty looks, as if minutes passed, and still no guess.
                for (int i = 0; i < 20; i++) await stage.Panel.Scan();
                stage.Finder.Show(Other);
                await Until(() => stage.Count == 1, "list another phone");
                Require(!stage.Receiver.Busy && !stage.Empty && stage.Phones.IsEnabled, "another phone never replaces the last one");
                // Paired again with a new ID.
                stage.Finder.Show(Other, Renewed);
                await Until(() => stage.Receiver.State == Phase.Connected, "a late phone connects by itself");
                Require(stage.Opened == Renewed.Id && stage.Phones.SelectedItem == Renewed && new LastSession(key).Phone == Renewed.Id, "keep the new ID");
                var link = stage.Device;
                stage.Finder.Show(Renewed);
                await Until(() => stage.Count == 1, "update the list while connected");
                Require(stage.Receiver.State == Phase.Connected && stage.Device == link && !link.Disposed && stage.Phones.SelectedItem == Renewed, "without touching the link");
                stage.Click();
                stage.Finder.Show(Renewed, Other);
                await Until(() => stage.Count == 2, "list a new phone without the refresh button");
                Require(!stage.Receiver.Busy && !new LastSession(key).Connected, "Disconnect is respected when phones change");
            }
            using (var stage = new Stage(key))
            {
                stage.Finder.Show(Renewed);
                await Until(() => stage.Count == 1, "list after Disconnect");
                Require(!stage.Receiver.Busy, "Disconnect is respected on the next start");
            }
            Console.WriteLine("Simulated late Bluetooth, new pairing, empty list and remembered Disconnect passed.");
        }

        private static async Task Troubled(string key)
        {
            new LastSession(key).Save(Old.Id, true);
            using (var stage = new Stage(key))
            {
                stage.Panel.ScanLimit = TimeSpan.FromMilliseconds(40);
                stage.Panel.ScanGap = TimeSpan.FromMilliseconds(40);
                stage.Finder.Next = () => new TaskCompletionSource<FoundPhones>().Task;
                await stage.Panel.Scan();
                Require(stage.Empty && stage.Action.IsEnabled && stage.Hint.StartsWith("Windows is slow"), "a hanging scan frees the window");
                stage.Finder.Next = () => Task.FromException<FoundPhones>(new InvalidOperationException("Simulated"));
                await Until(() => stage.Hint.StartsWith("Windows couldn’t list phones"), "a failed scan says so");
                stage.Finder.Next = () => Task.FromResult(new FoundPhones(new[] { Old }));
                await Until(() => stage.Receiver.State == Phase.Connected, "looking again recovers and reconnects");
            }
            using (var stage = new Stage(key, hang: true))
            {
                stage.Receiver.OpenLimit = TimeSpan.FromMilliseconds(40);
                stage.Finder.Show(Old, Other);
                await Until(() => stage.Receiver.State == Phase.Waiting && stage.Device.Disposed, "a hanging connection ends");
                stage.Click();
                Require(!stage.Receiver.Busy && !new LastSession(key).Connected, "Cancel is respected");
                stage.Finder.Show(Old);
                await Until(() => stage.Count == 1, "list after Cancel");
                Require(!stage.Receiver.Busy, "no restart after Cancel");
                stage.Click();
                await Until(() => !stage.Receiver.Busy, "a manual connection that hangs ends");
                Require(stage.Hint.StartsWith("Windows took too long"), "say why");
            }
            Console.WriteLine("Simulated hanging and failing scans, hanging connection and Cancel passed.");
        }

        private static async Task Picking(string key)
        {
            new LastSession(key).Save(Old.Id, true);
            using (var stage = new Stage(key, up: false))
            {
                stage.Finder.Show(Old, Other);
                await Until(() => stage.Receiver.State == Phase.Waiting, "retry the last phone");
                Require(stage.Phones.IsEnabled && stage.Phones.SelectedItem == Old, "the list opens during a restore");
                await stage.Panel.Scan();
                Require(stage.Receiver.Busy && stage.Phones.SelectedItem == Old, "an unchanged scan disturbs nothing");
                stage.Phones.SelectedItem = Other;
                Require(!stage.Receiver.Busy && (string)stage.Action.Content == "Connect" && !new LastSession(key).Connected, "picking another phone cancels");
                await stage.Panel.Scan();
                Require(!stage.Receiver.Busy && stage.Phones.SelectedItem == Other, "the picked phone stays");
            }
            // The last phone is missing and the user picks another before it returns.
            new LastSession(key).Save(Old.Id, true);
            using (var stage = new Stage(key))
            {
                var third = new PlaybackSource("BTHENUM#d&0&0123456789AB_C00000000#{x}\\SNK", "Pixel");
                stage.Finder.Show(Other, third);
                await Until(() => stage.Count == 2, "list the others");
                stage.Phones.SelectedItem = third;
                stage.Finder.Show(Other, third, Old);
                await Until(() => stage.Count == 3, "the last phone returns");
                Require(!stage.Receiver.Busy && stage.Phones.SelectedItem == third, "never in place of a picked phone");
            }
            Console.WriteLine("Simulated picking during a restore passed.");
        }

        private static async Task Listing(string key)
        {
            new LastSession(key).Save(Old.Id, true);
            using (var stage = new Stage(key))
            {
                Require(stage.Empty, "opens before the first scan");
                bool answer = false;
                int asked = 0;
                stage.Panel.ConfirmSwitch = () => { asked++; return answer; };
                stage.Finder.Show(Old, Other);
                await Until(() => stage.Receiver.State == Phase.Connected, "connect");
                var link = stage.Device;
                Require(stage.Phones.IsEnabled && stage.Rows.Length == 3 && ((PickerLook)stage.Phones.DataContext).Connected, "the list opens while connected and marks the phone");
                await Check.RenderList(stage.Window, @"obj\list.png");

                // The pair row opens pairing and changes nothing.
                stage.Phones.SelectedItem = stage.Rows[2];
                await Until(() => stage.Paired, "the pair row opens pairing");
                Require(stage.Phones.SelectedItem == Old && stage.Receiver.State == Phase.Connected && stage.Device == link, "and keeps the phone");
                stage.Phones.SelectedItem = Old;
                Require(stage.Device == link && !link.Disposed, "picking the connected phone changes nothing");

                // Keys and the wheel open the closed list or do nothing.
                foreach (var key2 in new[] { Key.Left, Key.Right, Key.Home, Key.End, Key.PageDown, Key.PageUp })
                    Require(Picker.Closed(stage.Phones, key2) && !stage.Phones.IsDropDownOpen, "keys leave a closed list alone");
                Require(!Picker.Closed(stage.Phones, Key.Tab), "Tab still moves on");
                var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
                stage.Phones.RaiseEvent(wheel);
                Require(wheel.Handled && stage.Phones.SelectedItem == Old && !stage.Phones.IsTextSearchEnabled, "the wheel never switches phones");

                // A scan with the list open keeps it open and keeps the choice.
                stage.Window.ShowInTaskbar = stage.Window.ShowActivated = false;
                stage.Window.Opacity = 0;
                stage.Window.Show();
                Require(Picker.Closed(stage.Phones, Key.Down) && stage.Phones.IsDropDownOpen, "a key opens the list");
                await stage.Panel.Scan();
                Require(stage.Phones.IsDropDownOpen && stage.Phones.SelectedItem == Old, "an unchanged scan keeps it open");
                stage.Finder.Show(Old, new PlaybackSource("new", "Android"), Other);
                await Until(() => stage.Count == 3, "list a new phone while open");
                Require(stage.Phones.IsDropDownOpen && stage.Phones.SelectedItem == Old && stage.Rows[0].Name == "Android" && stage.Device == link, "still open and unchanged");
                stage.Phones.IsDropDownOpen = false;

                // Picking another phone switches at once.
                stage.Phones.SelectedItem = Other;
                await Until(() => stage.Receiver.State == Phase.Connected && stage.Opened == Other.Id, "switch while connected");
                Require(link.Disposed && asked == 0 && new LastSession(key).Phone == Other.Id && new LastSession(key).Connected, "close the old link first and remember the new phone");
            }
            Console.WriteLine("Simulated phone list, pair row, keys, wheel, open list and switching passed.");
        }

        // During a call the switch needs a yes.
        private static async Task Calling(string key)
        {
            new LastSession(key).Save(Old.Id, true);
            using (var stage = new Stage(key))
            {
                bool answer = false;
                int asked = 0;
                stage.Panel.OnCall = () => true;
                stage.Panel.ConfirmSwitch = () => { asked++; return answer; };
                stage.Finder.Show(Old, Other);
                await Until(() => stage.Receiver.State == Phase.Connected, "connect");
                var link = stage.Device;
                stage.Phones.SelectedItem = Other;
                await Until(() => asked == 1, "ask during a call");
                Require(stage.Phones.SelectedItem == Old && !link.Disposed, "no keeps the call");
                answer = true;
                stage.Phones.SelectedItem = Other;
                await Until(() => stage.Opened == Other.Id && stage.Receiver.State == Phase.Connected, "yes switches");
                Require(asked == 2 && link.Disposed && stage.Phones.SelectedItem == Other, "after one question");
            }
            Console.WriteLine("Simulated switching during a call passed.");
        }

        private static async Task Ending(string key)
        {
            new LastSession(key).Save(Old.Id, true);
            using (var stage = new Stage(key))
            {
                stage.Finder.Show(Old);
                await Until(() => stage.Receiver.State == Phase.Connected, "connect before the session ends");
                stage.Panel.EndSession();
                Require(stage.Device.Disposed && !stage.Receiver.Busy && new LastSession(key).Connected, "shutdown releases audio and remembers the connection");
            }
        }

        private static void CheckLog()
        {
            CallLog.Location = Path.Combine(Path.GetTempPath(), "SideplayTest-" + Guid.NewGuid().ToString("N"), "steps.log");
            try
            {
                for (int i = 0; i < CallLog.Most + 5; i++) CallLog.Run("step " + i, () => { });
                try { CallLog.Run("register", () => throw new InvalidOperationException("Secret name")); }
                catch (InvalidOperationException) { }
                var lines = File.ReadAllLines(CallLog.Location);
                Require(lines.Length == CallLog.Most && lines[lines.Length - 1].EndsWith("register failed 0x80131509") &&
                    !string.Join("", lines).Contains("Secret"), "a short log without messages");
            }
            finally
            {
                Directory.Delete(Path.GetDirectoryName(CallLog.Location), true);
                CallLog.Location = null;
            }
            Console.WriteLine("Simulated session end and step log passed.");
        }
    }
}
