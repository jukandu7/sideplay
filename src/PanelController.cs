using System;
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
        private void Post(Action act) => window.Dispatcher.InvokeAsync(() => { if (!disposed) act(); });

        public PanelController(Window window, bool enableTray = true, Receiver playbackReceiver = null,
                               StartupSetting startupSetting = null,
                               bool connectOnce = false, CallSetup callSetup = null,
                               Func<string, Task<ICallPhone>> openCalls = null,
                               string callProblem = null, LastSession memory = null, PhoneFinder phoneFinder = null)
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
            startWithWindows.Click += ChangeStartup;
            receiver = playbackReceiver ?? new Receiver(Post, id => new Playback(id));
            // Without the package identity Windows refuses call access, so nothing is tried.
            if (openCalls != null) link = new CallLink(Post, openCalls);
            else if (CallSetup.HasIdentity()) link = new CallLink(Post, CallPhone.Open, CallPhone.Sweep);
            calls = new CallPanel(window, Paint, setup: callSetup, link: link, reopen: () => Leave(AfterExit.Reopen), remove: RemoveCalls, trouble: callProblem);
            wave.SignalChanged += Paint;
            linkCheck.Tick += (s, e) => receiver.VerifyLink();
            receiver.Updated += message =>
            {
                if (receiver.State == Phase.Connected) memory?.Save(receiver.Source, true);
                notice = message;
                Paint();
                // Something changed while the phone was connected.
                if (scanAgain && !scanning && receiver.State != Phase.Connected) Post(() => _ = Scan());
            };
            rescan.Tick += async (s, e) => { rescan.Stop(); await Scan(); };
            action.Click += (s, e) => Toggle();
            phones.SelectionChanged += (s, e) => { if (!filling) PickPhone(); };
            Get<Button>("Refresh").Click += async (s, e) => await Scan();
            Get<Button>("NoPhones").Click += async (s, e) => await Scan();
            Get<Button>("Pair").Click += (s, e) => PairPhone();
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
                if (window.IsLoaded && (refreshAfterPairing || phones.Items.Count == 0)) await Scan();
            };
            MediaDevice.DefaultAudioRenderDeviceChanged += OutputChanged;
            if (phoneFinder != null)
            {
                finder.Changed = () => Post(() => _ = Scan());
                finder.Watch();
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
            Launch("ms-settings:bluetooth");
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
                // An unchanged list stays as it is, so it can be open meanwhile.
                var shown = phones.ItemsSource as PlaybackSource[];
                var id = receiver.Busy ? receiver.Source : Phone?.Id ?? memory?.Phone;
                if (shown == null || !shown.Select(d => (d.Id, d.Name)).SequenceEqual(sorted.Select(d => (d.Id, d.Name))))
                    phones.ItemsSource = sorted;
                else sorted = shown;
                phones.SelectedItem = Match(last?.Id ?? id) ?? (receiver.Busy ? null : sorted.FirstOrDefault());
            }
            finally { filling = false; }
            if (!connect) { Paint(); return; }
            // Keep waiting for the last phone, however late Bluetooth is.
            restore = last == null && (memory?.Phone != null || sorted.Length == 0);
            if (last != null) receiver.Connect(last.Id, restore: true);
            Paint();
        }

        // The user's own choice always wins over the phone from the last session.
        private void PickPhone()
        {
            notice = null;
            var old = receiver.Busy ? receiver.Source : restore ? memory?.Phone : null;
            if (Phone != null && !PhoneFinder.Same(old, Phone.Id))
            {
                restore = false;
                if (old != null) memory?.Save(old, false);
                if (receiver.Busy) receiver.Stop();
            }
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
            if (scanning || receiver.State == Phase.Connected) { scanAgain = true; return; }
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
                if (receiver.State != Phase.Connected) ShowSources(found.Sources);
                else scanAgain = true;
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
                    if (scanAgain && receiver.State != Phase.Connected) _ = Scan();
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
            bool silent = connected && wave.State == SignalState.Silent;
            bool receiving = connected && wave.State == SignalState.Receiving;
            bool empty = phones.Items.Count == 0, searching = scanning && idle && empty;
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
                connected && wave.State == SignalState.Unchanged ? "The phone’s audio level hasn’t changed. If you can’t hear playback, disconnect and reconnect." :
                receiving ? "Phone audio is reaching Windows. If you can’t hear it, check the output below and the volume mixer." : notice ??
                (empty ? Missing() :
                "Hear your phone and game through the same headphones.");
            // The list opens at any time except while connected. Without phones it offers another look.
            phones.IsEnabled = !connected && !empty;
            phones.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            Get<Button>("NoPhones").Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            Get<TextBlock>("NoPhonesText").Text = searching ? "Looking for phones…" : "No phone found";
            bool pair = idle && empty && !searching;
            Get<Button>("Refresh").IsEnabled = !connected && !scanning;
            Get<Button>("Refresh").Visibility = Get<Button>("Pair").Visibility =
                connected || empty ? Visibility.Collapsed : Visibility.Visible;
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
            calls.Dispose();
            link?.Dispose();
            linkCheck.Stop();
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
