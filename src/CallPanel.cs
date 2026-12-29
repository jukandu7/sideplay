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
    // Windows carries phone calls. This panel shows their state and the one-time setup.
    // It never opens the phone's hands-free devices, which can block a call. Only the mic test opens the mic,
    // and never during a call.
    internal sealed class CallPanel : IDisposable
    {
        private readonly Window window;
        private readonly FrameworkElement details;
        private readonly TextBlock summary, caret, error, help, problem;
        private readonly Button install, remove, update;
        private readonly string fix;
        private readonly CallSetup setup;
        private readonly CallLink link;
        private readonly Action reopen;
        private readonly MicTest test;
        private string setupProblem;
        private readonly ComboBox mics;
        private readonly Action changed;
        private readonly Func<bool> isCallActive;
        private readonly Func<Task<MicList>> listMics;
        private readonly Action<string> setMic;
        private readonly DispatcherTimer timer;
        private bool checking, loading, changing, installing, disposed;
        private int micRequest;
        private bool Expanded => details.Visibility == Visibility.Visible;
        private bool windowsCall, wasHere;
        private string notedMic;
        internal SetupState Setup { get; private set; }
        internal bool Active => windowsCall || link?.State == CallState.Here || link?.State == CallState.OnPhone;
        internal bool Watching => timer.IsEnabled;

        internal CallPanel(Window window, Action changed, Func<bool> isCallActive = null,
                           Func<Task<MicList>> listMics = null, Action<string> setMic = null, TimeSpan? interval = null,
                           CallSetup setup = null, CallLink link = null, Action reopen = null, Action remove = null,
                           Func<bool, IMicLevel> openMic = null, string trouble = null, Func<MicClip, IMicPlayer> playMic = null,
                           string windowsBuild = null, Action openUpdates = null)
        {
            this.window = window;
            this.changed = changed;
            this.isCallActive = isCallActive ?? WindowsCallActive;
            this.listMics = listMics ?? DefaultMic.List;
            this.setMic = setMic ?? DefaultMic.Set;
            this.setup = setup ?? new CallSetup();
            this.link = link;
            this.reopen = reopen;
            setupProblem = trouble;
            Setup = this.setup.Read();
            details = (FrameworkElement)window.FindName("CallDetails");
            summary = (TextBlock)window.FindName("CallSummary");
            caret = (TextBlock)window.FindName("CallChevron");
            error = (TextBlock)window.FindName("CallError");
            mics = (ComboBox)window.FindName("CallMic");
            help = (TextBlock)window.FindName("CallHelp");
            problem = (TextBlock)window.FindName("CallProblem");
            install = (Button)window.FindName("CallSetup");
            this.remove = (Button)window.FindName("CallRemove");
            update = (Button)window.FindName("CallUpdate");
            fix = CallFix.For(windowsBuild ?? Program.WindowsBuild());
            update.ToolTip = $"Install {fix} or a newer update, then restart this PC";
            update.Click += (s, e) => (openUpdates ?? CallFix.Open)();
            install.Click += async (s, e) => await Install();
            this.remove.Click += (s, e) => remove?.Invoke();
            if (link != null) link.Changed += LinkChanged;
            mics.SelectionChanged += MicPicked;
            ((Button)window.FindName("CallOptions")).Click += (s, e) => Toggle();
            test = new MicTest(window, details, openMic, play: playMic) { Shown = LockMics };
            Paint();
            if (trouble != null) Toggle();
            StartTimes.App.Step("call state");
            MediaDevice.DefaultAudioCaptureDeviceChanged += InputChanged;
            StartTimes.App.Step("watching the mic");
            timer = new DispatcherTimer { Interval = interval ?? TimeSpan.FromSeconds(2) };
            timer.Tick += async (s, e) => await Check();
            timer.Start();
            NoteMic("default mic at start");
            // Once the window's own thread is ready, so the list comes back to it.
            window.Dispatcher.InvokeAsync(RefreshMics);
        }

        // Writes the default mic to the step log, off the UI thread and only when it is news.
        private void NoteMic(string when, bool always = false) => Task.Run(() =>
        {
            string now = DefaultMic.Summary();
            lock (setup)
            {
                if (!always && now == notedMic) return;
                notedMic = now;
                CallLog.Write(when + ": " + now);
            }
        });

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool WindowsCallActive() => PhoneCallManager.IsCallActive;

        private void Toggle()
        {
            details.Visibility = Expanded ? Visibility.Collapsed : Visibility.Visible;
            caret.Text = Expanded ? "\uE70E" : "\uE70D";
            test.Update();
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
            if (disposed || active == windowsCall) return;
            windowsCall = active;
            Paint();
            changed();
        }

        private void LinkChanged()
        {
            if (disposed) return;
            bool here = link.State == CallState.Here;
            if (here && !wasHere) NoteMic("default mic as the call came here", true);
            wasHere = here;
            Paint();
            changed();
        }

        internal async Task Install()
        {
            if (installing || disposed) return;
            installing = true;
            setupProblem = null;
            Paint();
            string result;
            try { result = await setup.Install(); }
            catch (Exception ex) { result = $"Windows couldn’t set up calls. (0x{ex.HResult:X8})"; }
            installing = false;
            if (disposed) return;
            if (result == null) { reopen?.Invoke(); return; }
            // An empty result means the user said no, which needs no message.
            setupProblem = result;
            Setup = setup.Read();
            Paint();
        }

        private void Paint()
        {
            var state = link?.State ?? CallState.Off;
            test.SetCall(Active, state == CallState.Here);
            bool ready = Setup == SetupState.Ready;
            string trouble = string.IsNullOrEmpty(setupProblem) ? link?.Problem : setupProblem;
            bool outdated = fix != null && string.IsNullOrEmpty(setupProblem) && CallFix.Explains(trouble);
            if (outdated) trouble = CallFix.Text(fix);
            summary.Text = state == CallState.Here ? "Call on this PC" : state == CallState.OnPhone ? "Call on the phone" :
                windowsCall ? "Call active" : trouble != null ? "Needs attention" :
                Setup == SetupState.Unsupported ? "Needs Windows 11" : !ready ? "Setup needed" :
                state == CallState.Ready ? "Ready for calls" : state == CallState.Connecting ? "Connecting" : "Connect your phone";
            summary.Foreground = Active ? Brushes.SpringGreen : trouble != null ? Brushes.SandyBrown : (Brush)window.Resources["Muted"];
            help.Text = ready ? $"Regular phone calls can play here. If a call stays on your phone, choose {Environment.MachineName} in its audio list." :
                Setup == SetupState.Unsupported ? "Phone calls need Windows 11. Music works without it." :
                Setup == SetupState.Stuck ? "Calls are set up but didn’t start. Exit Sideplay and open it again, or set up calls again." :
                "Hear regular phone calls through your headphones. Windows asks for permission once, then Sideplay reopens.";
            problem.Text = trouble;
            problem.Visibility = trouble != null ? Visibility.Visible : Visibility.Collapsed;
            update.Visibility = outdated ? Visibility.Visible : Visibility.Collapsed;
            install.Visibility = Setup == SetupState.Needed || Setup == SetupState.Stuck ? Visibility.Visible : Visibility.Collapsed;
            install.IsEnabled = !installing;
            install.Content = installing ? "Setting up…" : "Set up calls";
            remove.Visibility = ready || Setup == SetupState.Stuck ? Visibility.Visible : Visibility.Collapsed;
            remove.IsEnabled = !installing;
        }

        private void InputChanged(object sender, DefaultAudioCaptureDeviceChangedEventArgs args) =>
            window.Dispatcher.InvokeAsync(() =>
            {
                if (disposed) return;
                NoteMic("default mic changed" + (Active ? " during a call" : ""));
                test.MicChanged();
                _ = RefreshMics();
            });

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
                LockMics();
            }
            finally { loading = false; }
        }

        // The mic stays the same until a test and its playback are over.
        private void LockMics()
        {
            if (test.Busy) mics.IsDropDownOpen = false;
            mics.IsEnabled = mics.Items.Count > 0 && !changing && !test.Busy;
        }

        private async void MicPicked(object sender, SelectionChangedEventArgs args)
        {
            if (disposed || loading || changing || !(mics.SelectedItem is Microphone mic)) return;
            changing = true;
            LockMics();
            bool failed = false;
            try { await Task.Run(() => setMic(mic.Id)); }
            catch (Exception) { failed = true; }
            CallLog.Write("mic picked in Sideplay: " + DefaultMic.Code(mic.Id) + (failed ? ", failed" : ""));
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
            test.Dispose();
            if (link != null) link.Changed -= LinkChanged;
            MediaDevice.DefaultAudioCaptureDeviceChanged -= InputChanged;
        }
    }
}
