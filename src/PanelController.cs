using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Windows.Media.Devices;
using Forms = System.Windows.Forms;

namespace Sideplay
{
    internal enum AfterExit { Nothing, Reopen, RemoveCalls }

    internal sealed class PanelController : IDisposable
    {
        // Application.Current is cleared before Program.Main disposes this controller.
        private readonly Application application = Application.Current;
        private readonly Window window;
        private readonly Receiver receiver;
        private readonly SignalWave wave;
        private readonly CallPanel calls;
        private readonly CallLink link;
        private readonly SoundGuard guard;
        internal AfterExit Next { get; private set; }
        internal bool WasConnected { get; private set; }
        private readonly StartupSetting startup;
        private readonly CheckBox startWithWindows;
        private readonly ComboBox phones;
        private readonly Button action;
        private readonly Forms.NotifyIcon tray;
        private readonly Forms.ToolStripMenuItem trayAction;
        private readonly System.Windows.Threading.DispatcherTimer linkCheck =
            new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        private readonly LastSession memory;
        // The finder reports new phones by itself. This only repeats a scan that failed.
        private readonly System.Windows.Threading.DispatcherTimer rescan = new System.Windows.Threading.DispatcherTimer();
        internal TimeSpan ScanLimit = TimeSpan.FromSeconds(10), ScanGap = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan LongestGap = TimeSpan.FromMinutes(2);
        private readonly PhoneFinder finder;
        private bool restore, scanAgain, filling;
        private readonly ObservableCollection<PlaybackSource> rows = new ObservableCollection<PlaybackSource>();
        private static readonly PlaybackSource PairRow = new PlaybackSource(null, "Pair a device", "Pair");
        internal Func<bool> ConfirmSwitch, OnCall;
        internal Action OpenPairing, OpenUpdate;
        internal Action<bool> CallHere;
        private readonly Button update;
        private readonly System.Windows.Threading.DispatcherTimer updateCheck =
            new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromDays(1) };
        private NoPhone reason;
        private string lastOutcome;
        private readonly System.Drawing.Icon icon;
        private bool scanning;
        private bool refreshAfterPairing;
        private bool disposed;
        private bool exiting;
        private int outputRequest;
        private string notice;

        private T Get<T>(string name) where T : FrameworkElement => (T)window.FindName(name);
        private PlaybackSource Phone => phones.SelectedItem as PlaybackSource;
        private bool Empty => rows.All(r => r.Kind != "Phone");
        private void Post(Action act) => window.Dispatcher.InvokeAsync(() => { if (!disposed) act(); });

        public PanelController(Window window, bool enableTray = true, Receiver playbackReceiver = null,
                               StartupSetting startupSetting = null,
                               bool connectOnce = false, CallSetup callSetup = null,
                               Func<string, Task<ICallPhone>> openCalls = null,
                               string callProblem = null, LastSession memory = null, PhoneFinder phoneFinder = null, Updates updates = null)
        {
            this.window = window;
            this.memory = memory;
            finder = phoneFinder ?? new PhoneFinder();
            restore = connectOnce || memory?.Connected == true;
            phones = Get<ComboBox>("Phones");
            action = Get<Button>("Action");
            wave = new SignalWave(window, Get<System.Windows.Shapes.Path>("Signal"));
            startup = startupSetting ?? new StartupSetting();
            startWithWindows = Get<CheckBox>("StartWithWindows");
            RefreshStartup();
            StartTimes.App.Step("startup setting");
            startWithWindows.Click += ChangeStartup;
            receiver = playbackReceiver ?? new Receiver(Post, id => new Playback(id));
            // Without the package identity Windows refuses call access, so nothing is tried.
            if (openCalls != null) link = new CallLink(Post, openCalls);
            else if (CallSetup.HasIdentity()) link = new CallLink(Post, CallPhone.Open, CallPhone.Sweep);
            calls = new CallPanel(window, Paint, setup: callSetup, link: link, reopen: () => Leave(AfterExit.Reopen), remove: RemoveCalls, trouble: callProblem);
            StartTimes.App.Step("call panel");
            guard = new SoundGuard(() => calls.Active || link?.AnyCall == true);
            wave.SignalChanged += Paint;
            linkCheck.Tick += (s, e) => receiver.VerifyLink();
            receiver.Updated += message =>
            {
                if (receiver.State == Phase.Connected) memory?.Save(receiver.Source, true);
                notice = message;
                Paint();
            };
            rescan.Tick += async (s, e) => { rescan.Stop(); await Scan(); };
            action.Click += (s, e) => Toggle();
            phones.SelectionChanged += (s, e) => { if (!filling) PickPhone(e.RemovedItems.Count > 0 ? e.RemovedItems[0] as PlaybackSource : null); };
            OpenPairing = () => Launch("ms-settings:bluetooth");
            OnCall = () => calls.Active;
            ConfirmSwitch = () => MessageBox.Show(window, "You’re on a call. Switch phones anyway?\n\nThis disconnects the current phone, so the call won’t play on this PC anymore.",
                "Sideplay", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;
            rows.Add(new PlaybackSource(null, "Looking for phones…", "Note"));
            rows.Add(PairRow);
            phones.ItemsSource = rows;
            phones.DropDownOpened += async (s, e) => await Scan();
            Picker.Steady(phones);
            Picker.Steady(Get<ComboBox>("CallMic"));
            Get<Button>("Sound").Click += (s, e) => Launch("ms-settings:sound");
            // Disconnect or Cancel always ends it.
            receiver.Reconnect = true;
            window.Closing += OnClosing;
            application.SessionEnding += OnSessionEnding;
            window.Loaded += async (s, e) => await Task.WhenAll(UpdateOutput(), Scan());
            window.Activated += async (s, e) =>
            {
                RefreshStartup();
                await UpdateOutput();
                if (window.IsLoaded && (refreshAfterPairing || Empty)) await Scan();
            };
            MediaDevice.DefaultAudioRenderDeviceChanged += OutputChanged;
            StartTimes.App.Step("watching the output");
            if (phoneFinder != null)
            {
                finder.Changed = () => Post(() => _ = Scan());
                finder.Watch();
                StartTimes.App.Step("watching for phones");
            }

            update = Get<Button>("Update");
            update.Click += (s, e) => OpenUpdate();
            OpenUpdate = () => Launch(Updates.Download);
            if (updates != null)
            {
                updateCheck.Tick += (s, e) => _ = CheckUpdate(updates);
                updateCheck.Start();
                // Runs once the window's own thread is ready, so the answer comes back to it.
                window.Dispatcher.InvokeAsync(() => CheckUpdate(updates));
            }

            if (!enableTray) return;
            icon = System.Drawing.Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location);
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Show Sideplay", null, (s, e) => Post(Restore));
            trayAction = new Forms.ToolStripMenuItem("Connect", null, (s, e) => Post(Toggle));
            menu.Items.Add(trayAction);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Exit Sideplay", null, (s, e) => Post(Exit));
            tray = new Forms.NotifyIcon { Icon = icon, Text = "Sideplay", ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += (s, e) => { if (e.Button == Forms.MouseButtons.Left) Post(Restore); };
        }

        internal async Task CheckUpdate(Updates updates)
        {
            var newer = await updates.Newer();
            if (disposed || newer == null) return;
            update.Content = "Get Sideplay " + newer;
            update.Visibility = Visibility.Visible;
            updateCheck.Stop();
        }

        private void RefreshStartup()
        {
            try
            {
                startWithWindows.IsChecked = startup.Enabled;
                startWithWindows.IsEnabled = true;
                startWithWindows.ClearValue(ToolTipService.ShowOnDisabledProperty);
                startWithWindows.ToolTip = "Opens Sideplay in the system tray when you sign in, and reconnects your phone if it was connected.";
            }
            catch (Exception ex)
            {
                startWithWindows.IsEnabled = false;
                startWithWindows.IsChecked = null;
                ToolTipService.SetShowOnDisabled(startWithWindows, true);
                startWithWindows.ToolTip = "Couldn’t read your Windows startup setting. " + ex.Message;
            }
        }

        private void ChangeStartup(object sender, RoutedEventArgs e)
        {
            try { startup.Enabled = startWithWindows.IsChecked == true; }
            catch (Exception ex)
            {
                MessageBox.Show(window, "Couldn’t change your Windows startup setting. " + ex.Message,
                    "Sideplay", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            RefreshStartup();
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            if (exiting) return;
            e.Cancel = true;
            window.Hide();
        }

        private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e) => EndSession();

        // Windows is signing out or shutting down and can end Sideplay at any moment, so
        // calls and then audio are released before answering. Windows allows five seconds.
        // The saved connection stays, so the next start brings it back.
        internal void EndSession()
        {
            exiting = true;
            restore = false;
            CallLog.Write("session end");
            guard.Dispose();
            bool released = link?.Close(TimeSpan.FromSeconds(3)) ?? true;
            receiver.Stop();
            CallLog.Write(released ? "session end done" : "session end: calls not released in time");
        }

        internal void Exit()
        {
            exiting = true;
            window.Close();
        }

        private void Leave(AfterExit next)
        {
            Next = next;
            WasConnected = receiver.Busy;
            Exit();
        }

        private void RemoveCalls()
        {
            if (MessageBox.Show(window, "Remove call setup?\n\nPhone calls will no longer play on this PC. Music still works. " +
                    "Sideplay will close and reopen.\n\nTo set up calls again, you’ll need to approve one Windows prompt.",
                    "Sideplay", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            Get<TextBlock>("Hint").Text = Get<TextBlock>("CallSummary").Text = "Removing call setup…";
            // Let the text appear before the window closes.
            window.Dispatcher.InvokeAsync(() => { if (!disposed && !exiting) Leave(AfterExit.RemoveCalls); },
                System.Windows.Threading.DispatcherPriority.Background);
        }

        private void PairPhone()
        {
            refreshAfterPairing = true;
            OpenPairing();
        }

        private void Launch(string target)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(window, ex.Message, "Sideplay"); }
        }

        public void Restore()
        {
            if (disposed) return;
            window.Show();
            window.WindowState = WindowState.Normal;
            window.Activate();
        }

        private void OutputChanged(object sender, DefaultAudioRenderDeviceChangedEventArgs args)
            => Post(() => _ = UpdateOutput());

        internal async Task UpdateOutput()
        {
            var request = ++outputRequest;
            string output;
            try { output = await Bluetooth.Output() ?? "Choose a Windows output"; }
            catch (Exception) { output = "Check Windows sound settings"; }
            if (!disposed && request == outputRequest) Get<TextBlock>("Output").Text = output;
        }

        internal void ShowSources(PlaybackSource[] sources)
        {
            var sorted = sources.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            PlaybackSource Match(string id) => sorted.FirstOrDefault(d => d.Id == id) ?? sorted.FirstOrDefault(d => PhoneFinder.Same(d.Id, id));
            // Only the last phone comes back. Without one, a single listed phone is clear enough.
            bool connect = restore && !receiver.Busy;
            var last = !connect ? null : memory?.Phone != null ? Match(memory.Phone) : sorted.Length == 1 ? sorted[0] : null;
            filling = true;
            try
            {
                var id = receiver.Busy ? receiver.Source : Phone?.Id ?? memory?.Phone;
                FillRows(sorted);
                sorted = rows.Where(r => r.Kind == "Phone").ToArray();
                phones.SelectedItem = Match(last?.Id ?? id) ?? (receiver.Busy ? null : sorted.FirstOrDefault());
            }
            finally { filling = false; }
            if (!connect) { Paint(); return; }
            // Keep waiting for the last phone, however late Bluetooth is.
            restore = last == null && (memory?.Phone != null || sorted.Length == 0);
            if (last != null) receiver.Connect(last.Id, restore: true);
            Paint();
        }

        // Only changed rows are touched, so the list can be open meanwhile.
        private void FillRows(PlaybackSource[] sorted)
        {
            var wanted = (sorted.Length > 0 ? sorted : new[] { new PlaybackSource(null, Why(), "Note") }).Concat(new[] { PairRow }).ToArray();
            bool Equal(PlaybackSource a, PlaybackSource b) => a.Id == b.Id && a.Name == b.Name && a.Kind == b.Kind;
            foreach (var old in rows.Where(r => !wanted.Any(w => Equal(r, w))).ToArray()) rows.Remove(old);
            for (int i = 0; i < wanted.Length; i++)
                if (i >= rows.Count || !Equal(rows[i], wanted[i])) rows.Insert(i, wanted[i]);
            while (rows.Count > wanted.Length) rows.RemoveAt(rows.Count - 1);
        }

        private void Choose(PlaybackSource phone)
        {
            filling = true;
            try { phones.SelectedItem = phone; }
            finally { filling = false; }
        }

        // The user's own choice always wins over the phone from the last session.
        private void PickPhone(PlaybackSource before)
        {
            var picked = Phone;
            if (picked == null) { Paint(); return; }
            if (picked.Kind != "Phone")
            {
                Choose(before);
                // After the list has closed.
                if (picked.Kind == "Pair") Post(PairPhone);
                return;
            }
            var old = receiver.Busy ? receiver.Source : restore ? memory?.Phone : null;
            if (PhoneFinder.Same(old, picked.Id)) { Paint(); return; }
            if (receiver.State == Phase.Connected && OnCall())
            {
                Choose(before);
                Post(() =>
                {
                    if (!ConfirmSwitch() || !rows.Contains(picked)) return;
                    Choose(picked);
                    Switch(old, picked);
                });
                return;
            }
            Switch(old, picked);
        }

        // From a connected phone the new one opens at once. Otherwise the user clicks Connect.
        private void Switch(string old, PlaybackSource picked)
        {
            bool connected = receiver.State == Phase.Connected;
            notice = null;
            restore = false;
            if (old != null) memory?.Save(old, false);
            if (receiver.Busy) receiver.Stop();
            if (connected) receiver.Connect(picked.Id);
            Paint();
        }

        private void RescanLater()
        {
            rescan.Stop();
            rescan.Interval = ScanGap;
            ScanGap = TimeSpan.FromTicks(Math.Min(ScanGap.Ticks * 2, LongestGap.Ticks));
            rescan.Start();
        }

        internal async Task Scan()
        {
            if (disposed) return;
            if (scanning) { scanAgain = true; return; }
            refreshAfterPairing = false;
            scanning = true;
            scanAgain = false;
            rescan.Stop();
            if (!receiver.Busy) notice = null;
            Paint();
            try
            {
                var find = finder.Find(memory?.Phone);
                if (await Task.WhenAny(find, Task.Delay(ScanLimit)) != find)
                {
                    _ = find.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    throw new TimeoutException();
                }
                var found = await find;
                if (disposed) return;
                if (found.Sources.Length > 0) ScanGap = TimeSpan.FromSeconds(5);
                string outcome = found.Sources.Length > 0 ? "phones listed" : "no phone: " + found.Reason;
                if (outcome != lastOutcome) CallLog.Write(lastOutcome = outcome);
                reason = found.Reason;
                ShowSources(found.Sources);
                if (found.Sources.Length == 0 && (reason == NoPhone.NoBluetooth || !finder.Watching)) RescanLater();
            }
            catch (Exception ex)
            {
                // Phones already listed stay usable.
                if (disposed) return;
                RescanLater();
                if (!receiver.Busy) notice = ex is TimeoutException ? "Windows is slow to list phones. Sideplay keeps looking." :
                    $"Windows couldn’t list phones. Sideplay keeps looking. (0x{ex.HResult:X8})";
            }
            finally
            {
                scanning = false;
                if (!disposed)
                {
                    Paint();
                    if (scanAgain) _ = Scan();
                }
            }
        }

        private void Toggle()
        {
            if (!receiver.Busy && Phone == null) { PairPhone(); return; }
            // A click is the user's own choice, so nothing from the last session overrides it.
            restore = false;
            if (receiver.Busy)
            {
                memory?.Save(receiver.Source, false);
                receiver.Stop();
            }
            else receiver.Connect(Phone.Id);
        }

        private string Why() =>
            reason == NoPhone.Off ? "Bluetooth is off" : reason == NoPhone.NoBluetooth ? "No Bluetooth found" :
            reason == NoPhone.Forgotten ? "Your phone is no longer paired" : reason == NoPhone.NoAudio ? "No audio from your phone yet" : "No paired phone";

        private string Missing() =>
            reason == NoPhone.Off ? "Bluetooth is off. Turn it on in Windows and your phone will appear here." :
            reason == NoPhone.NoBluetooth ? "Windows can’t find Bluetooth on this PC. Your phone will appear here when it’s ready." :
            reason == NoPhone.Forgotten ? "Windows no longer has your phone paired. In your phone’s Bluetooth settings, forget this PC. Then click Pair a device." :
            reason == NoPhone.NoAudio ? "Your phone is paired, but Windows offers no audio from it yet. If it doesn’t appear soon, pair it again." :
            "Pair your Android phone or iPhone in Windows. It will appear here by itself.";

        internal static string TrayText(bool callActive, string state) =>
            "Sideplay · " + (callActive ? "Call active · " : "") + state;

        private void Paint()
        {
            if (disposed) return;
            bool idle = !receiver.Busy;
            bool connected = receiver.State == Phase.Connected;
            linkCheck.IsEnabled = connected;
            link?.Follow(connected ? receiver.Source : null);
            wave.SetSource(connected ? receiver.Source : null);
            guard?.Follow(connected ? receiver.Source : null);
            // Nobody talking on a call is no fault.
            bool call = connected && link?.State == CallState.Here;
            wave.SetCall(call ? receiver.Source : null);
            CallHere?.Invoke(link?.State == CallState.Here);
            bool silent = connected && !call && wave.State == SignalState.Silent;
            bool receiving = connected && wave.State == SignalState.Receiving;
            bool empty = Empty, searching = scanning && idle && empty;
            bool warning = silent || (idle && (Phone == null || notice != null) && !searching);
            var state = searching ? "Searching" : silent ? "No signal" : receiving ? "Receiving audio" :
                connected ? "Connected" :
                receiver.State == Phase.Waiting && !receiver.Restoring ? "Retrying" : !idle ? "Connecting" :
                notice != null && !empty ? "Disconnected" : !empty ? "Ready" : reason == NoPhone.Off ? "Bluetooth off" : "No phone";

            Get<TextBlock>("Status").Text = state;
            Get<System.Windows.Shapes.Ellipse>("Light").Fill = warning ? Brushes.SandyBrown :
                connected ? Brushes.SpringGreen : idle ? (Brush)window.Resources["Mint"] : Brushes.LightSkyBlue;
            Get<System.Windows.Shapes.Path>("Signal").Opacity = connected ? 1 : .74;
            Get<TextBlock>("Hint").Text = searching ? "Looking for paired audio sources…" :
                silent ? $"Bluetooth is connected. If media is playing, select {Environment.MachineName} on your phone or disconnect and reconnect." :
                connected && !call && wave.State == SignalState.Unchanged ? "The phone’s audio level hasn’t changed. If you can’t hear playback, disconnect and reconnect." :
                receiving ? "Phone audio is reaching Windows. If you can’t hear it, check the output below and the volume mixer." : notice ??
                (empty ? Missing() :
                "Hear your phone and game through the same headphones.");
            // The list opens at any time. This is what it shows without a selection, and the connected mark.
            var look = new PickerLook(searching ? "Looking for phones…" : empty ? "No phone found" : "Select a phone", connected);
            if (!look.Equals(phones.DataContext)) phones.DataContext = look;
            bool pair = idle && empty && !searching;
            action.Content = pair ? reason == NoPhone.Off ? "Open Bluetooth settings" : "Pair a device" :
                idle ? "Connect" : connected ? "Disconnect" : "Cancel";
            action.IsEnabled = receiver.Busy || pair || Phone != null;
            action.Background = idle ? (Brush)window.Resources["Mint"] : new SolidColorBrush(Color.FromRgb(52, 62, 83));
            action.Foreground = idle ? new SolidColorBrush(Color.FromRgb(12, 38, 44)) : Brushes.White;
            if (tray != null)
            {
                tray.Text = TrayText(calls.Active, state);
                trayAction.Text = (string)action.Content;
                trayAction.Enabled = action.IsEnabled;
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            window.Closing -= OnClosing;
            application.SessionEnding -= OnSessionEnding;
            guard.Dispose();
            calls.Dispose();
            link?.Dispose();
            linkCheck.Stop();
            updateCheck.Stop();
            rescan.Stop();
            finder.Dispose();
            wave.SignalChanged -= Paint;
            wave.Dispose();
            receiver.Stop();
            MediaDevice.DefaultAudioRenderDeviceChanged -= OutputChanged;
            tray?.ContextMenuStrip.Dispose();
            tray?.Dispose();
            icon?.Dispose();
        }
    }
}
