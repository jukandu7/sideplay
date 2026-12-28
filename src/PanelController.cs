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
        // Bluetooth can need a while after sign-in before Windows lists the phone.
        private readonly System.Windows.Threading.DispatcherTimer rescan =
            new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        private bool restore;
        private int rescans = 6;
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
                               string callProblem = null, LastSession memory = null)
        {
            this.window = window;
            this.memory = memory;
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
            };
            rescan.Tick += async (s, e) => { rescan.Stop(); if (restore) await Scan(); };
            action.Click += (s, e) => Toggle();
            phones.SelectionChanged += (s, e) => { notice = null; Paint(); };
            Get<Button>("Refresh").Click += async (s, e) => await Scan();
            Get<Button>("Pair").Click += (s, e) =>
            {
                refreshAfterPairing = true;
                Launch("ms-settings:bluetooth");
            };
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

        private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e) => exiting = true;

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
            var id = Phone?.Id ?? memory?.Phone;
            var sorted = sources.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            phones.ItemsSource = sorted;
            phones.SelectedItem = sorted.FirstOrDefault(d => d.Id == id) ?? sorted.FirstOrDefault();
            if (!restore) return;
            // Only the last phone comes back. Without one, a single listed phone is clear enough.
            var last = memory?.Phone != null ? sorted.FirstOrDefault(d => d.Id == memory.Phone) : sorted.Length == 1 ? sorted[0] : null;
            restore = last == null && memory?.Phone != null;
            if (last == null) { RescanLater(); return; }
            phones.SelectedItem = last;
            receiver.Connect(last.Id, restore: true);
        }

        private void RescanLater()
        {
            if (restore && rescans-- > 0) rescan.Start();
            else restore = false;
        }

        internal async Task Scan()
        {
            if (scanning || receiver.Busy || disposed) return;
            refreshAfterPairing = false;
            scanning = true;
            notice = null;
            Paint();
            try
            {
                var sources = await Bluetooth.Sources();
                if (!disposed) ShowSources(sources);
            }
            catch (Exception ex)
            {
                RescanLater();
                phones.ItemsSource = null;
                notice = $"Windows couldn’t list phones. Check Bluetooth and refresh. (0x{ex.HResult:X8})";
            }
            finally
            {
                scanning = false;
                if (!disposed) Paint();
            }
        }

        private void Toggle()
        {
            // A click is the user's own choice, so nothing from the last session overrides it.
            restore = false;
            if (receiver.Busy)
            {
                memory?.Save(receiver.Source, false);
                receiver.Stop();
            }
            else if (Phone != null && !scanning) receiver.Connect(Phone.Id);
        }

        internal static string TrayText(bool callActive, string state) =>
            "Sideplay · " + (callActive ? "Call active · " : "") + state;

        private void Paint()
        {
            if (disposed) return;
            bool idle = !receiver.Busy;
            bool connected = receiver.State == Phase.Connected;
            linkCheck.IsEnabled = connected;
            link?.Follow(connected ? Phone?.Id : null);
            wave.SetSource(connected ? Phone?.Id : null);
            bool silent = connected && wave.State == SignalState.Silent;
            bool receiving = connected && wave.State == SignalState.Receiving;
            bool warning = silent || (idle && (Phone == null || notice != null) && !scanning);
            var state = scanning ? "Searching" : silent ? "No signal" : receiving ? "Receiving audio" :
                connected ? "Connected" :
                receiver.State == Phase.Waiting && !receiver.Restoring ? "Retrying" : !idle ? "Connecting" :
                notice != null ? "Disconnected" : Phone == null ? "No phone" : "Ready";

            Get<TextBlock>("Status").Text = state;
            Get<System.Windows.Shapes.Ellipse>("Light").Fill = warning ? Brushes.SandyBrown :
                connected ? Brushes.SpringGreen : idle ? (Brush)window.Resources["Mint"] : Brushes.LightSkyBlue;
            Get<System.Windows.Shapes.Path>("Signal").Opacity = connected ? 1 : .74;
            Get<TextBlock>("Hint").Text = scanning ? "Looking for paired audio sources…" :
                silent ? $"Bluetooth is connected. If media is playing, select {Environment.MachineName} on your phone or disconnect and reconnect." :
                connected && wave.State == SignalState.Unchanged ? "The phone’s audio level hasn’t changed. If you can’t hear playback, disconnect and reconnect." :
                receiving ? "Phone audio is reaching Windows. If you can’t hear it, check the output below and the volume mixer." : notice ??
                (Phone == null ? "Pair your Android phone or iPhone in Windows Bluetooth settings, then refresh." :
                "Hear your phone and game through the same headphones.");
            phones.IsEnabled = idle && !scanning && Phone != null;
            Get<Button>("Refresh").IsEnabled = idle && !scanning;
            Get<Button>("Refresh").Visibility = Get<Button>("Pair").Visibility =
                connected ? Visibility.Collapsed : Visibility.Visible;
            action.Content = idle ? "Connect" : connected ? "Disconnect" : "Cancel";
            action.IsEnabled = receiver.Busy || (!scanning && Phone != null);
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
