using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Sideplay
{
    internal interface IMicLevel : IDisposable
    {
        float Level { get; }
        bool Failed { get; }
    }

    // Shows the microphone level during a test, or while Windows uses the mic for a call.
    // Only the test opens the mic, for a few seconds. Nothing is recorded.
    internal sealed class MicTest : IDisposable
    {
        internal const string Idle = "Click Test mic and speak. The wave moves when your mic hears you.";
        internal const string Listening = "Speak now…";
        internal const string Heard = "Your mic is working.";
        internal const string Quiet = "No sound from this mic. Check its mute button or pick another mic.";
        internal const string Failed = "Windows couldn’t open this mic. Allow it for desktop apps in Settings > Privacy & security > Microphone, or pick another mic.";
        internal const string Faint = "Your mic is on, but only faint sound is coming in. Speak closer or pick another mic.";
        internal const string InCall = "This is your mic level during the call. It shows what this PC picks up.";

        private readonly Window window;
        private readonly FrameworkElement area;
        private readonly Path wave;
        private readonly Button button;
        private readonly TextBlock text;
        private readonly Func<bool, IMicLevel> open;
        private readonly TimeSpan limit, patience;
        private readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        private readonly Stopwatch clock = new Stopwatch();
        private WaveHistory history = new WaveHistory();
        private IMicLevel level;
        private SpeechCheck speech = new SpeechCheck();
        private bool call, callHere, disposed;

        // True only while Sideplay itself holds the microphone open.
        internal bool Testing { get; private set; }
        internal bool Watching => level != null;

        internal MicTest(Window window, FrameworkElement area, Func<bool, IMicLevel> open = null,
                         TimeSpan? limit = null, TimeSpan? patience = null)
        {
            this.window = window;
            this.area = area;
            this.open = open ?? (test => new MicLevel(test));
            this.limit = limit ?? TimeSpan.FromSeconds(15);
            this.patience = patience ?? TimeSpan.FromSeconds(4);
            wave = (Path)window.FindName("MicWave");
            button = (Button)window.FindName("MicTest");
            text = (TextBlock)window.FindName("MicResult");
            wave.Data = history.Draw();
            text.Text = Idle;
            button.Click += Clicked;
            timer.Tick += Tick;
            window.IsVisibleChanged += VisibilityChanged;
            window.StateChanged += StateChanged;
        }

        private bool Visible => area.Visibility == Visibility.Visible && window.IsVisible && window.WindowState != WindowState.Minimized;
        private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => Update();
        private void StateChanged(object sender, EventArgs e) => Update();

        private void Clicked(object sender, RoutedEventArgs e)
        {
            if (Testing) Finish();
            else if (!call) Start(true);
        }

        // A call always takes the mic. Sideplay lets go of it first.
        internal void SetCall(bool active, bool here)
        {
            if (active == call && here == callHere) return;
            call = active;
            callHere = here;
            Update();
        }

        // Call when the details open or close, or the window hides.
        internal void Update()
        {
            if (disposed) return;
            if (Testing && (call || !Visible)) Stop(Idle);
            if (callHere && Visible) { if (level == null) Start(false); }
            else if (!Testing && level != null) Stop(Idle);
            button.IsEnabled = !call;
        }

        // Follow a new default microphone without extending the test.
        internal void MicChanged()
        {
            if (level == null) { if (!disposed) text.Text = Idle; return; }
            level.Dispose();
            level = open(Testing);
            speech = new SpeechCheck();
        }

        private void Start(bool test)
        {
            Testing = test;
            speech = new SpeechCheck();
            history = new WaveHistory();
            level = open(test);
            clock.Restart();
            text.Text = test ? Listening : InCall;
            button.Content = test ? "Stop" : "Test mic";
            timer.Start();
        }

        private void Finish() => Stop(Result(Idle));

        private string Result(string early) => speech.Heard ? Heard : clock.Elapsed < patience ? early : speech.Silent ? Quiet : Faint;

        private void Stop(string message)
        {
            timer.Stop();
            level?.Dispose();
            level = null;
            Testing = false;
            history = new WaveHistory();
            wave.Data = history.Draw();
            text.Text = message;
            button.Content = "Test mic";
        }

        private void Tick(object sender, EventArgs e)
        {
            if (level.Failed)
            {
                Stop(Testing ? Failed : Idle);
                return;
            }
            var now = clock.Elapsed;
            float peak = level.Level;
            if (history.Push(peak, now.TotalSeconds)) wave.Data = history.Draw(now.TotalSeconds);
            if (!Testing) return;
            speech.Add(peak, now.TotalSeconds);
            text.Text = Result(Listening);
            if (now >= limit) Finish();
        }

        public void Dispose()
        {
            if (disposed) return;
            Stop(Idle);
            disposed = true;
            button.Click -= Clicked;
            timer.Tick -= Tick;
            window.IsVisibleChanged -= VisibilityChanged;
            window.StateChanged -= StateChanged;
        }
    }

    // Tells speech from room noise. Speech rises well above the quietest moment and
    // comes and goes, while a fan or hum stays level.
    internal sealed class SpeechCheck
    {
        private const double Moment = .1;
        private readonly List<float> moments = new List<float>();
        private float peak;
        private double end = double.NaN;
        internal bool Heard { get; private set; }
        internal bool Silent => moments.All(m => m < .002f);

        internal void Add(float level, double seconds)
        {
            if (double.IsNaN(end)) end = seconds + Moment;
            peak = Math.Max(peak, level);
            if (seconds < end) return;
            moments.Add(peak);
            peak = 0;
            end = seconds + Moment;
            // At least 12 dB above the background, for about a third of a second in total.
            // The mic reads zero until it opens, so the first real moment is not background.
            var real = moments.SkipWhile(m => m == 0).Skip(1).ToArray();
            if (real.Length < 4) return;
            float needed = Math.Max(.02f, real.Min() * 4);
            if (real.Count(m => m >= needed) >= 3) Heard = true;
        }
    }

    // Windows only measures a mic that is in use. A test keeps it in use by opening a
    // stream and throwing every packet away unread. All COM objects stay on this thread.
    internal sealed class MicLevel : IMicLevel
    {
        private readonly ManualResetEvent stop = new ManualResetEvent(false);
        private readonly bool test;
        private volatile float level;
        private volatile bool failed;
        public float Level => level;
        public bool Failed => failed;

        internal MicLevel(bool test)
        {
            this.test = test;
            new Thread(Run) { IsBackground = true, Name = "Mic level" }.Start();
        }

        private void Run()
        {
            Stream stream = null;
            PhoneMeter meter = null;
            try
            {
                // The mic Windows used for calls in a live test.
                string id = DefaultMic.Read(0) ?? throw new InvalidOperationException("No microphone");
                if (test) stream = new Stream(id);
                meter = new PhoneMeter(id);
                while (!stop.WaitOne(10))
                {
                    stream?.Discard();
                    level = meter.Read();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Mic level unavailable: " + ex.Message);
                failed = true;
            }
            finally
            {
                meter?.Dispose();
                stream?.Dispose();
                stop.Dispose();
            }
        }

        public void Dispose()
        {
            try { stop.Set(); }
            catch (ObjectDisposedException) { /* The thread already ended. */ }
        }

        private sealed class Stream : IDisposable
        {
            private IClient client;
            private ICapture capture;

            internal Stream(string id)
            {
                var devices = (IDevices)new Enumerator();
                IDevice device = null;
                IntPtr format = IntPtr.Zero;
                try
                {
                    devices.GetDevice(id, out device);
                    var iid = typeof(IClient).GUID;
                    device.Activate(ref iid, 23, IntPtr.Zero, out client);
                    client.MixFormat(out format);
                    client.Initialize(0, 0, TimeSpan.FromMilliseconds(200).Ticks, 0, format, IntPtr.Zero);
                    iid = typeof(ICapture).GUID;
                    client.GetService(ref iid, out capture);
                    client.Start();
                }
                catch { Dispose(); throw; }
                finally
                {
                    if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format);
                    if (device != null) Marshal.ReleaseComObject(device);
                    Marshal.ReleaseComObject(devices);
                }
            }

            internal void Discard()
            {
                while (true)
                {
                    capture.Next(out uint waiting);
                    if (waiting == 0) return;
                    capture.GetBuffer(out _, out uint frames, out _, IntPtr.Zero, IntPtr.Zero);
                    capture.ReleaseBuffer(frames);
                    if (frames == 0) return;
                }
            }

            public void Dispose()
            {
                if (capture != null)
                {
                    try { client.Stop(); }
                    catch (COMException) { /* The mic may already be gone. */ }
                    Marshal.ReleaseComObject(capture);
                }
                if (client != null) Marshal.ReleaseComObject(client);
                capture = null;
                client = null;
            }
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class Enumerator { }

        // Unused slots preserve the native vtable order.
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevices
        {
            void EnumAudioEndpoints();
            void GetDefaultAudioEndpoint();
            void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevice
        {
            void Activate(ref Guid id, int context, IntPtr options, [MarshalAs(UnmanagedType.Interface)] out IClient result);
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IClient
        {
            void Initialize(int mode, uint flags, long duration, long period, IntPtr format, IntPtr session);
            void BufferSize();
            void Latency();
            void Padding();
            void IsFormatSupported();
            void MixFormat(out IntPtr format);
            void Period();
            void Start();
            void Stop();
            void Reset();
            void SetEventHandle();
            void GetService(ref Guid id, [MarshalAs(UnmanagedType.Interface)] out ICapture service);
        }

        [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICapture
        {
            void GetBuffer(out IntPtr data, out uint frames, out uint flags, IntPtr position, IntPtr time);
            void ReleaseBuffer(uint frames);
            void Next(out uint frames);
        }
    }
}
