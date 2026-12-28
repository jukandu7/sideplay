using System;
using System.Linq;
using Microsoft.Win32;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Windows.Media.Devices;

namespace Sideplay
{
    // Call audio is manual and independent of media playback and its retry loop.
    internal sealed class CallPanel : IDisposable
    {
        private readonly Window window;
        private readonly string title;
        private readonly Button options, action;
        private readonly FrameworkElement details;
        private readonly TextBlock status, devices, caret;
        private readonly Func<string, string, Task<CallRoute>> find;
        private readonly Func<Task<CallRoute.Microphone[]>> listMics;
        private readonly ComboBox microphones;
        private readonly Button refreshMics;
        private readonly string preferencesKey;
        private const string MicSetting = "CallMicrophone";
        private string preferredMic;
        private bool loadingMics;
        private readonly Action<CallRoute, CancellationToken, Action> run;
        private readonly Action changed;
        private CallRoute preview;
        private string phone;
        private CancellationTokenSource session;
        private int revision;
        private bool disposed;
        private bool Expanded => details.Visibility == Visibility.Visible;
        internal bool Busy => session != null;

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
            refreshMics = (Button)window.FindName("RefreshMics");
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(preferencesKey))
                    preferredMic = key?.GetValue(MicSetting) as string ?? "";
            }
            catch (Exception) { preferredMic = null; }
            microphones.SelectionChanged += MicChanged;
            refreshMics.Click += (s, e) => Refresh();
            options = (Button)window.FindName("CallOptions");
            action = (Button)window.FindName("CallAction");
            details = (FrameworkElement)window.FindName("CallDetails");
            status = (TextBlock)window.FindName("CallStatus");
            devices = (TextBlock)window.FindName("CallDevices");
            caret = (TextBlock)window.FindName("CallChevron");
            options.Click += (s, e) =>
            {
                if (Busy) return;
                details.Visibility = Expanded ? Visibility.Collapsed : Visibility.Visible;
                caret.Text = Expanded ? "\uE70E" : "\uE70D";
                Refresh();
                if (Expanded)
                    window.Dispatcher.InvokeAsync(() =>
                    {
                        if (disposed || !Expanded || !window.IsVisible) return;
                        var area = SystemParameters.WorkArea;
                        if (window.Top >= area.Top && window.Top < area.Bottom && window.Left >= area.Left &&
                            window.Left < area.Right && window.Top + window.ActualHeight > area.Bottom)
                            window.Top = Math.Max(area.Top, area.Bottom - window.ActualHeight);
                        action.BringIntoView();
                    }, System.Windows.Threading.DispatcherPriority.Loaded);
            };
            action.Click += async (s, e) =>
            {
                if (Busy) Stop();
                else if (preview == null) Refresh();
                else await Start();
            };
            window.IsVisibleChanged += VisibilityChanged;
            Microsoft.Win32.SystemEvents.SessionSwitch += SessionChanged;
            Microsoft.Win32.SystemEvents.PowerModeChanged += PowerChanged;
            MediaDevice.DefaultAudioCaptureDeviceChanged += InputChanged;
            MediaDevice.DefaultAudioRenderDeviceChanged += OutputChanged;
        }

        internal void Select(string id)
        {
            if (phone == id) return;
            phone = id;
            Stop();
            Refresh();
        }

        private void SessionChanged(object sender, Microsoft.Win32.SessionSwitchEventArgs e) => DevicesChanged();

        private void PowerChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            if (e.Mode == Microsoft.Win32.PowerModes.Suspend) DevicesChanged();
        }

        private void MicChanged(object sender, SelectionChangedEventArgs e)
        {
            if (disposed || loadingMics || Busy || !(microphones.SelectedItem is CallRoute.Microphone mic)) return;
            preferredMic = mic.Id;
            Refresh(reloadMics: false);
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(preferencesKey))
                    key.SetValue(MicSetting, preferredMic, RegistryValueKind.String);
            }
            catch (Exception ex)
            {
                MessageBox.Show(window, "Microphone changed for this session only. " + ex.Message,
                    "Sideplay", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void InputChanged(object sender, DefaultAudioCaptureDeviceChangedEventArgs args) =>
            window.Dispatcher.InvokeAsync(() =>
            {
                if (disposed) return;
                if (preferredMic == "") Stop();
                if (!Busy) Refresh();
            });
        private void OutputChanged(object sender, DefaultAudioRenderDeviceChangedEventArgs args) => DevicesChanged();

        private void DevicesChanged() => window.Dispatcher.InvokeAsync(() =>
        {
            if (disposed) return;
            Stop();
            Refresh();
        });

        private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!window.IsVisible) Stop();
            else Refresh();
        }

        private async void Refresh(bool reloadMics = true)
        {
            int request = ++revision;
            preview = null;
            if (!Expanded || disposed || Busy) return;
            devices.Text = "";
            action.Content = "Check again";
            action.IsEnabled = false;
            status.Text = "Checking audio devices…";
            refreshMics.IsEnabled = true;
            microphones.IsEnabled = !reloadMics;
            try
            {
                if (reloadMics)
                {
                    var choices = await listMics();
                    if (request != revision) return;
                    loadingMics = true;
                    try
                    {
                        microphones.ItemsSource = choices;
                        microphones.SelectedItem = choices.FirstOrDefault(m => m.Id == preferredMic);
                    }
                    finally { loadingMics = false; }
                    microphones.IsEnabled = choices.Length > 0;
                }
                if (microphones.SelectedItem == null)
                {
                    status.Text = microphones.Items.Count == 0 ? "No PC microphone found. Connect one and refresh." :
                        "Choose a microphone. Your previous input isn’t available.";
                    return;
                }
                if (phone == null)
                {
                    status.Text = "Select a paired phone first.";
                    return;
                }
                var route = await find(phone, preferredMic);
                if (request != revision) return;
                preview = route;
                devices.Text = $"Output   {route.OutputName}";
                status.Text = $"Choose {Environment.MachineName} in the call’s audio menu. Use headphones to avoid echo. Stop here when your call ends.";
                action.Content = "Start call audio with mic";
            }
            catch (Exception ex)
            {
                if (request == revision) status.Text = Error(ex);
            }
            finally
            {
                if (request == revision) action.IsEnabled = true;
            }
        }

        private static string Error(Exception ex)
        {
            if (ex is UnauthorizedAccessException)
                return "Windows denied audio access. Check microphone access for desktop apps in Windows settings.";
            if (ex is InvalidOperationException) return ex.Message;
            return $"Call audio unavailable. Check Bluetooth and your Windows audio devices. (0x{ex.HResult:X8})";
        }

        private async Task Start()
        {
            if (disposed || !Expanded || !window.IsVisible || Busy || phone == null) return;
            var approved = preview;
            var current = session = new CancellationTokenSource();
            var token = current.Token;
            ++revision;
            options.IsEnabled = microphones.IsEnabled = refreshMics.IsEnabled = false;
            action.Content = "Cancel";
            status.Text = "Opening call audio…";
            changed();
            string message = null;
            try
            {
                // Refuse a substituted phone or microphone between preview and consent.
                var route = await find(phone, preferredMic);
                token.ThrowIfCancellationRequested();
                if (!approved.Matches(route))
                    throw new InvalidOperationException("Audio devices changed. Check again before starting.");
                await Task.Factory.StartNew(() => run(route, token, () => window.Dispatcher.InvokeAsync(() =>
                {
                    if (disposed || session != current || token.IsCancellationRequested) return;
                    window.Title = title + " · Call mic on";
                    status.Text = "Mic on. Hanging up on your phone may leave the mic on. Click Stop call audio or close with X when you finish.";
                    action.Content = "Stop call audio";
                    action.Foreground = Brushes.LightSalmon;
                })), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { message = Error(ex); }
            finally
            {
                session = null;
                current.Dispose();
                if (!disposed)
                {
                    window.Title = title;
                    options.IsEnabled = microphones.IsEnabled = refreshMics.IsEnabled = true;
                    action.ClearValue(Control.ForegroundProperty);
                    action.IsEnabled = true;
                    if (message == null) Refresh();
                    else
                    {
                        preview = null;
                        devices.Text = "";
                        status.Text = message;
                        action.Content = "Check again";
                    }
                    changed();
                }
            }
        }

        internal void Stop()
        {
            if (!Busy) return;
            session.Cancel();
            action.Content = "Stopping…";
            action.IsEnabled = false;
        }

        public void Dispose()
        {
            disposed = true;
            ++revision;
            Stop();
            window.IsVisibleChanged -= VisibilityChanged;
            Microsoft.Win32.SystemEvents.SessionSwitch -= SessionChanged;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= PowerChanged;
            MediaDevice.DefaultAudioCaptureDeviceChanged -= InputChanged;
            MediaDevice.DefaultAudioRenderDeviceChanged -= OutputChanged;
        }
    }
}
