using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.ApplicationModel.Calls;
using Windows.Media.Devices;

namespace Sideplay
{
    // Windows carries phone calls. This panel only reports them: it never opens
    // the microphone or the phone's hands-free devices, which can block a call.
    internal sealed class CallPanel : IDisposable
    {
        private readonly Window window;
        private readonly FrameworkElement details;
        private readonly TextBlock summary, caret, error;
        private readonly ComboBox mics;
        private readonly Action changed;
        private readonly Func<bool> isCallActive;
        private readonly Func<Task<MicList>> listMics;
        private readonly Action<string> setMic;
        private readonly DispatcherTimer timer;
        private bool checking, loading, changing, disposed;
        private int micRequest;
        private bool Expanded => details.Visibility == Visibility.Visible;
        internal bool Active { get; private set; }
        internal bool Watching => timer.IsEnabled;

        internal CallPanel(Window window, Action changed, Func<bool> isCallActive = null,
                           Func<Task<MicList>> listMics = null, Action<string> setMic = null, TimeSpan? interval = null)
        {
            this.window = window;
            this.changed = changed;
            this.isCallActive = isCallActive ?? WindowsCallActive;
            this.listMics = listMics ?? DefaultMic.List;
            this.setMic = setMic ?? DefaultMic.Set;
            details = (FrameworkElement)window.FindName("CallDetails");
            summary = (TextBlock)window.FindName("CallSummary");
            caret = (TextBlock)window.FindName("CallChevron");
            error = (TextBlock)window.FindName("CallError");
            mics = (ComboBox)window.FindName("CallMic");
            ((TextBlock)window.FindName("CallHelp")).Text =
                $"Windows handles phone calls. During a call, choose {Environment.MachineName} in your phone’s audio list.";
            mics.SelectionChanged += MicPicked;
            // Scrolling over the closed list must not change the mic for every app.
            mics.PreviewMouseWheel += (s, e) => { if (!mics.IsDropDownOpen) e.Handled = true; };
            ((Button)window.FindName("CallOptions")).Click += (s, e) => Toggle();
            Paint();
            MediaDevice.DefaultAudioCaptureDeviceChanged += InputChanged;
            timer = new DispatcherTimer { Interval = interval ?? TimeSpan.FromSeconds(2) };
            timer.Tick += async (s, e) => await Check();
            timer.Start();
            _ = RefreshMics();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool WindowsCallActive() => PhoneCallManager.IsCallActive;

        private void Toggle()
        {
            details.Visibility = Expanded ? Visibility.Collapsed : Visibility.Visible;
            caret.Text = Expanded ? "\uE70E" : "\uE70D";
            if (!Expanded) return;
            _ = RefreshMics();
            window.Dispatcher.InvokeAsync(() =>
            {
                if (disposed || !Expanded || !window.IsVisible) return;
                var area = SystemParameters.WorkArea;
                if (window.Top >= area.Top && window.Top < area.Bottom && window.Left >= area.Left &&
                    window.Left < area.Right && window.Top + window.ActualHeight > area.Bottom)
                    window.Top = Math.Max(area.Top, area.Bottom - window.ActualHeight);
                details.BringIntoView();
            }, DispatcherPriority.Loaded);
        }

        // An unreadable state counts as no call, so the indicator never sticks on.
        internal async Task Check()
        {
            if (checking || disposed) return;
            checking = true;
            bool active = false;
            try { active = await Task.Run(isCallActive); }
            catch (Exception) { }
            finally { checking = false; }
            if (disposed || active == Active) return;
            Active = active;
            Paint();
            changed();
        }

        private void Paint()
        {
            summary.Text = Active ? "Call active" : "Handled by Windows";
            summary.Foreground = Active ? Brushes.SpringGreen : (Brush)window.Resources["Muted"];
        }

        private void InputChanged(object sender, DefaultAudioCaptureDeviceChangedEventArgs args) =>
            window.Dispatcher.InvokeAsync(() => _ = RefreshMics());

        // Only shows what Windows reports. Changes made here never write back.
        internal async Task RefreshMics()
        {
            if (disposed || changing) return;
            int request = ++micRequest;
            MicList found = null;
            try { found = await listMics(); }
            catch (Exception) { }
            if (disposed || changing || request != micRequest) return;
            loading = true;
            try
            {
                mics.ItemsSource = found?.Items;
                mics.SelectedItem = found?.Items.FirstOrDefault(m =>
                    string.Equals(m.Id, found.CurrentId, StringComparison.OrdinalIgnoreCase));
                mics.IsEnabled = found?.Items.Length > 0;
            }
            finally { loading = false; }
        }

        private async void MicPicked(object sender, SelectionChangedEventArgs args)
        {
            if (disposed || loading || changing || !(mics.SelectedItem is Microphone mic)) return;
            changing = true;
            mics.IsEnabled = false;
            bool failed = false;
            try { await Task.Run(() => setMic(mic.Id)); }
            catch (Exception) { failed = true; }
            changing = false;
            if (disposed) return;
            error.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
            await RefreshMics();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            timer.Stop();
            MediaDevice.DefaultAudioCaptureDeviceChanged -= InputChanged;
        }
    }
}
