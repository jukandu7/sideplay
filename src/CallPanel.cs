using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Windows.Media.Devices;

namespace Sideplay
{
    internal sealed class CallPanel : IDisposable
    {
        private readonly Window window;
        private readonly string title;
        private readonly FrameworkElement details;
        private readonly TextBlock status, summary, caret;
        private readonly CheckBox useMic;
        private readonly ComboBox microphones;
        private readonly Func<string, string, Task<CallRoute>> find;
        private readonly Func<Task<CallRoute.Microphone[]>> listMics;
        private readonly Action<CallRoute, CancellationToken, Action> run;
        private readonly Action changed;
        private readonly string preferencesKey;
        private const string MicSetting = "CallMicrophone";
        private const string EnabledSetting = "UseMicWhenConnected";
        private string preferredMic;
        private string phone;
        private bool connected, loadingMics, disposed, locked, suspended;
        private int listRevision;
        private CancellationTokenSource session;
        private string error, liveMic;
        private bool retry;
        private bool Expanded => details.Visibility == Visibility.Visible;
        internal bool Busy => session != null;
        internal bool Live { get; private set; }
        internal bool Enabled => useMic.IsChecked == true;
        private bool Wanted => !disposed && connected && phone != null && Enabled && !locked && !suspended;

        internal CallPanel(Window window, Action changed, Func<string, string, Task<CallRoute>> find = null,
                           Action<CallRoute, CancellationToken, Action> run = null,
                           Func<Task<CallRoute.Microphone[]>> listMics = null,
                           string preferencesKey = @"Software\Sideplay")
        {
            this.window = window;
            title = window.Title;
            this.changed = changed;
            this.find = find ?? CallRoute.Find;
            this.run = run ?? CallAudio.Run;
            this.listMics = listMics ?? CallRoute.Microphones;
            this.preferencesKey = preferencesKey;
            microphones = (ComboBox)window.FindName("CallMic");
            useMic = (CheckBox)window.FindName("UseCallMic");
            details = (FrameworkElement)window.FindName("CallDetails");
            status = (TextBlock)window.FindName("CallStatus");
            summary = (TextBlock)window.FindName("CallSummary");
            caret = (TextBlock)window.FindName("CallChevron");
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(preferencesKey))
                {
                    preferredMic = key?.GetValue(MicSetting) as string ?? "";
                    useMic.IsChecked = (key?.GetValue(EnabledSetting) ?? 1) is int value && value == 1;
                }
            }
            catch (Exception) { useMic.IsChecked = false; preferredMic = null; }

            microphones.SelectionChanged += MicChanged;
            useMic.Click += (s, e) => SetEnabled(Enabled);
            ((Button)window.FindName("RefreshMics")).Click += (s, e) =>
            {
                RefreshMics();
                if (!Busy) Reconcile();
            };
            ((Button)window.FindName("CallOptions")).Click += (s, e) =>
            {
                details.Visibility = Expanded ? Visibility.Collapsed : Visibility.Visible;
                caret.Text = Expanded ? "\uE70E" : "\uE70D";
                if (!Expanded) return;
                RefreshMics();
                window.Dispatcher.InvokeAsync(() =>
                {
                    if (disposed || !Expanded || !window.IsVisible) return;
                    var area = SystemParameters.WorkArea;
                    if (window.Top >= area.Top && window.Top < area.Bottom && window.Left >= area.Left &&
                        window.Left < area.Right && window.Top + window.ActualHeight > area.Bottom)
                        window.Top = Math.Max(area.Top, area.Bottom - window.ActualHeight);
                    details.BringIntoView();
                }, System.Windows.Threading.DispatcherPriority.Loaded);
            };
            UpdateStatus();
            SystemEvents.SessionSwitch += SessionChanged;
            SystemEvents.PowerModeChanged += PowerChanged;
            MediaDevice.DefaultAudioCaptureDeviceChanged += InputChanged;
            MediaDevice.DefaultAudioRenderDeviceChanged += OutputChanged;
        }

        // Selection alone never opens a mic. Repaints (including the wave) must
        // not start duplicate streams or restart a stopped one.
        internal void Update(string id, bool isConnected)
        {
            if (disposed || (id == phone && connected == isConnected)) return;
            phone = id;
            connected = isConnected;
            Reconcile();
        }

        internal void RetryIfNeeded()
        {
            if (Wanted && retry && !Busy) Reconcile();
        }

        internal void SetEnabled(bool enabled)
        {
            if (disposed) return;
            useMic.IsChecked = enabled;
            Reconcile();
            Save(EnabledSetting, enabled ? 1 : 0, RegistryValueKind.DWord);
        }

        private void MicChanged(object sender, SelectionChangedEventArgs args)
        {
            if (disposed || loadingMics || !(microphones.SelectedItem is CallRoute.Microphone mic)) return;
            if (mic.Id == preferredMic) return;
            preferredMic = mic.Id;
            Reconcile();
            Save(MicSetting, preferredMic, RegistryValueKind.String);
        }

        private void Save(string name, object value, RegistryValueKind kind)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(preferencesKey))
                    key.SetValue(name, value, kind);
            }
            catch (Exception ex)
            {
                MessageBox.Show(window, "Call setting changed for this session only. " + ex.Message,
                    "Sideplay", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void Post(Action callback) =>
            window.Dispatcher.InvokeAsync(() => { if (!disposed) callback(); });

        private void SessionChanged(object sender, SessionSwitchEventArgs args) => Post(() =>
        {
            locked = args.Reason != SessionSwitchReason.SessionUnlock &&
                args.Reason != SessionSwitchReason.ConsoleConnect && args.Reason != SessionSwitchReason.RemoteConnect;
            Reconcile();
        });

        private void PowerChanged(object sender, PowerModeChangedEventArgs args) => Post(() =>
        {
            if (args.Mode == PowerModes.StatusChange) return;
            suspended = args.Mode == PowerModes.Suspend;
            Reconcile();
        });

        private void InputChanged(object sender, DefaultAudioCaptureDeviceChangedEventArgs args) => Post(() =>
        {
            if (preferredMic == "") Reconcile();
            RefreshMics();
        });

        private void OutputChanged(object sender, DefaultAudioRenderDeviceChangedEventArgs args) => Post(Reconcile);

        private async void RefreshMics()
        {
            if (!Expanded || disposed) return;
            int request = ++listRevision;
            microphones.IsEnabled = false;
            try
            {
                var choices = await listMics();
                if (request != listRevision || disposed) return;
                loadingMics = true;
                microphones.ItemsSource = choices;
                microphones.SelectedItem = choices.FirstOrDefault(m => m.Id == preferredMic);
                microphones.IsEnabled = choices.Length > 0;
            }
            catch (Exception)
            {
                if (!disposed && request == listRevision) status.Text = "Couldn’t list microphones. Click refresh to try again.";
            }
            finally { loadingMics = false; }
        }

        private void UpdateStatus()
        {
            window.Title = Live ? title + " · Call mic on" : title;
            summary.Text = Live ? "Mic on" : Busy ? (session.IsCancellationRequested ? "Stopping…" : "Starting…") : !Enabled ? "Mic off" :
                error != null ? "Mic unavailable" : locked || suspended ? "Mic paused" : "Mic starts with Connect";
            summary.Foreground = Live ? Brushes.LightSalmon : error != null ? Brushes.SandyBrown : (Brush)window.Resources["Muted"];
            status.Text = error ?? (Live ?
                $"{liveMic} stays on between calls and in the tray. Choose {Environment.MachineName} in the call’s audio menu." :
                Enabled ? "Connect starts your mic, even between calls and in the tray. Use headphones to avoid echo." :
                "Media only. Enable the mic to send call audio to your connected phone.");
        }

        private void Reconcile()
        {
            error = null;
            retry = false;
            // The old worker must release all four devices before a replacement starts.
            if (Busy) session.Cancel();
            else if (Wanted) { _ = Start(); return; }
            UpdateStatus();
            changed();
        }

        private async Task Start()
        {
            var current = session = new CancellationTokenSource();
            var token = current.Token;
            UpdateStatus();
            changed();
            try
            {
                string mic = preferredMic;
                if (mic == null) throw new InvalidOperationException("Choose a microphone to continue.");
                var choices = await listMics();
                token.ThrowIfCancellationRequested();
                if (!choices.Any(m => m.Id == mic))
                    throw new InvalidOperationException("Microphone unavailable. Reconnect it or choose another mic.");
                var route = await find(phone, mic);
                token.ThrowIfCancellationRequested();
                await Task.Factory.StartNew(() => run(route, token, () => Post(() =>
                {
                    if (session != current || token.IsCancellationRequested) return;
                    liveMic = route.MicName;
                    Live = true;
                    UpdateStatus();
                    changed();
                })), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    retry = !(ex is UnauthorizedAccessException);
                    error = ex is UnauthorizedAccessException ? "Check microphone access for desktop apps in Windows settings." :
                        ex is InvalidOperationException ? ex.Message :
                        $"Call audio unavailable. Check Bluetooth and your audio devices. (0x{ex.HResult:X8})";
                }
            }
            finally
            {
                bool restart = token.IsCancellationRequested && Wanted;
                session = null;
                Live = false;
                current.Dispose();
                if (!disposed)
                {
                    if (restart) Reconcile();
                    else { UpdateStatus(); changed(); }
                }
            }
        }

        public void Dispose()
        {
            disposed = true;
            session?.Cancel();
            SystemEvents.SessionSwitch -= SessionChanged;
            SystemEvents.PowerModeChanged -= PowerChanged;
            MediaDevice.DefaultAudioCaptureDeviceChanged -= InputChanged;
            MediaDevice.DefaultAudioRenderDeviceChanged -= OutputChanged;
        }
    }
}
