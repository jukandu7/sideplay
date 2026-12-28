using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Sideplay
{
    internal interface IMicLevel : IDisposable
    {
        float Level { get; }
        bool Ready { get; }
        bool Failed { get; }
        int Error { get; }
        // What a test heard. Null during a call.
        MicClip Clip { get; }
    }

    // Shows the microphone level during a test, or while Windows uses the mic for a call.
    // Only the test opens the mic, for a few seconds. Then it plays the voice back once and
    // forgets it. A call is never kept.
    internal sealed class MicTest : IDisposable
    {
        internal const string Idle = "";
        internal const string Opening = "Opening your mic…";
        internal const string Listening = "Speak now…";
        internal const string Heard = "Your mic is working.";
        internal const string Quiet = "No sound. Unmute it or pick another mic.";
        internal const string Faint = "Very faint. Speak closer or try another mic.";
        internal const string Playing = "Playing it back…";
        internal const string Changed = "Your mic changed. Try again.";
        internal const string InCall = "What your mic picks up on this call.";

        private readonly Window window;
        private readonly FrameworkElement area;
        private readonly MicBars bars;
        private readonly Button button;
        private readonly FrameworkElement row;
        private readonly TextBlock text, time;
        private readonly Brush quiet;
        private readonly Func<bool, IMicLevel> open;
        private readonly TimeSpan limit, patience;
        private readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        private readonly Stopwatch clock = new Stopwatch();
        private readonly Func<MicClip, IMicPlayer> play;
        private IMicLevel level;
        private IMicPlayer player;
        private MicClip clip;
        private readonly Func<string> current;
        private string outcome, tested;
        private SpeechCheck speech = new SpeechCheck();
        // Changing the mic raises several Windows events in a row.
        private readonly DispatcherTimer settle;
        private bool call, callHere, disposed, ready;

        // True only while Sideplay itself holds the microphone open.
        internal bool Testing { get; private set; }
        internal bool Replaying => player != null;
        internal bool Busy => Testing || Replaying;
        // Raised whenever the row is drawn again, so Busy may have changed.
        internal Action Shown;
        internal bool Watching => level != null;

        internal MicTest(Window window, FrameworkElement area, Func<bool, IMicLevel> open = null,
                         TimeSpan? limit = null, TimeSpan? patience = null, TimeSpan? settle = null,
                         Func<MicClip, IMicPlayer> play = null, Func<string> current = null)
        {
            this.current = current ?? (() => DefaultMic.Read(0));
            this.play = play ?? (heard => new MicPlayer(heard));
            this.window = window;
            this.area = area;
            this.open = open ?? (test => new MicLevel(test));
            this.limit = limit ?? TimeSpan.FromSeconds(MicClip.Longest);
            this.patience = patience ?? TimeSpan.FromSeconds(4);
            bars = new MicBars((Canvas)window.FindName("MicLevel"));
            button = (Button)window.FindName("MicTest");
            text = (TextBlock)window.FindName("MicResult");
            row = (FrameworkElement)window.FindName("MicRow");
            quiet = button.Background;
            time = (TextBlock)window.FindName("MicTime");
            Say(Idle);
            button.Click += Clicked;
            timer.Tick += Tick;
            this.settle = new DispatcherTimer { Interval = settle ?? TimeSpan.FromMilliseconds(300) };
            this.settle.Tick += Settled;
            window.IsVisibleChanged += VisibilityChanged;
            window.StateChanged += StateChanged;
        }

        private bool Visible => area.Visibility == Visibility.Visible && window.IsVisible && window.WindowState != WindowState.Minimized;
        private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => Update();
        private void StateChanged(object sender, EventArgs e) => Update();

        private void Clicked(object sender, RoutedEventArgs e)
        {
            if (Testing) Finish();
            else if (Replaying) Stop(outcome);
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
            if ((Testing || Replaying) && (call || !Visible)) Stop(Idle);
            if (callHere && Visible) { if (level == null) Start(false); }
            else if (!Testing && level != null) Stop(Idle);
            Show();
        }

        // Short messages sit under the bars. A reason for a failure gets the full width.
        private void Say(string message, bool wide = false)
        {
            text.Text = message;
            Grid.SetColumn(text, wide ? 0 : 2);
            Grid.SetColumnSpan(text, wide ? 3 : 1);
            text.Margin = new Thickness(0, wide ? 6 : 0, 0, 0);
        }

        // A call on this PC shows only the level. A call on the phone hides the row.
        private void Show()
        {
            row.Visibility = call && level == null ? Visibility.Collapsed : Visibility.Visible;
            button.Visibility = call ? Visibility.Collapsed : Visibility.Visible;
            bool busy = Busy;
            time.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            button.Content = busy ? "Stop" : "Test mic";
            AutomationProperties.SetName(button, Testing ? "Stop mic test" : Replaying ? "Stop playback" : "Test mic");
            button.Background = busy ? (Brush)window.Resources["Mint"] : quiet;
            button.Foreground = busy ? new SolidColorBrush(Color.FromRgb(12, 38, 44)) : (Brush)window.Resources["Mint"];
            Shown?.Invoke();
        }

        private void Count(double left) => time.Text = Math.Max(0, Math.Ceiling(left)) + " s";

        private string Current()
        {
            try { return current(); }
            catch (Exception) { return null; }
        }

        // The default microphone may have changed. Several Windows events count as one.
        internal void MicChanged()
        {
            if (disposed) return;
            if (Replaying) return;
            if (level == null) { Say(Idle); return; }
            settle.Stop();
            settle.Start();
        }

        private void Settled(object sender, EventArgs e)
        {
            settle.Stop();
            if (level == null) return;
            if (Testing)
            {
                // The news can also be about a pick just before the test.
                if (Current() != tested) Stop(Changed);
                return;
            }
            // A call goes on, so its bars follow the new mic.
            Close();
            Open();
        }

        internal static string Explain(int error)
        {
            string code = $" (0x{error:X8})";
            switch (unchecked((uint)error))
            {
                case 0x80070005: return "Windows blocked this mic. Allow it for desktop apps in Settings > Privacy & security > Microphone." + code;
                case 0x8889000A: return "Another app is using this mic. Close that app or pick another mic." + code;
                case 0x80070490: case 0x88890004: return "This mic isn’t connected. Plug it in or pick another mic." + code;
                default: return "Windows couldn’t open this mic. Try again or pick another mic." + code;
            }
        }

        private void Start(bool test)
        {
            Testing = test;
            Open();
            Show();
            timer.Start();
        }

        private void Open()
        {
            speech = new SpeechCheck();
            bars.Clear();
            ready = false;
            clock.Reset();
            Say(Testing ? Opening : InCall);
            Count(limit.TotalSeconds);
            if (Testing) tested = Current();
            level = open(Testing);
            clip = level.Clip;
        }

        // Closes the mic and plays back what it heard. Silence is not worth playing.
        private void Finish()
        {
            if (speech.Silent || clip == null || clip.Frames == 0)
            {
                Stop(ready && clock.Elapsed.TotalSeconds >= 1 ? Quiet : Result(Idle));
                return;
            }
            outcome = Result(Idle);
            settle.Stop();
            level.Dispose();
            level = null;
            Testing = false;
            bars.Clear();
            player = play(clip);
            clock.Restart();
            Count(player.Left);
            Say(Playing);
            Show();
        }

        private void Close()
        {
            level?.Dispose();
            level = null;
            player?.Dispose();
            player = null;
            clip?.Wipe();
            clip = null;
        }

        private string Result(string early) => speech.Heard ? Heard : clock.Elapsed < patience ? early : speech.Silent ? Quiet : Faint;

        private void Stop(string message, bool wide = false)
        {
            timer.Stop();
            settle.Stop();
            Close();
            Testing = false;
            bars.Clear();
            Say(message, wide);
            Show();
        }

        private void Replay()
        {
            if (player.Failed) { Stop($"Windows couldn’t play it back. (0x{player.Error:X8})", true); return; }
            if (player.Done) { Stop(outcome); return; }
            bars.Show(player.Level, clock.Elapsed.TotalSeconds);
            Count(player.Left);
        }

        private void Tick(object sender, EventArgs e)
        {
            if (Replaying) { Replay(); return; }
            if (level.Failed)
            {
                Stop(Testing ? Explain(level.Error) : Idle, Testing);
                return;
            }
            // The test time starts once the mic is really open.
            if (!ready)
            {
                if (!level.Ready) return;
                ready = true;
                clock.Restart();
            }
            var now = clock.Elapsed;
            float peak = level.Level;
            bars.Show(peak, now.TotalSeconds);
            if (!Testing) return;
            speech.Add(peak, now.TotalSeconds);
            Say(Result(Listening));
            Count((limit - now).TotalSeconds);
            if (now >= limit) Finish();
        }

        public void Dispose()
        {
            if (disposed) return;
            Stop(Idle);
            disposed = true;
            button.Click -= Clicked;
            timer.Tick -= Tick;
            settle.Tick -= Settled;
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

    internal interface IMicSource : IDisposable
    {
        float Read();
    }

    // Opens the mic and reads its level on a thread of its own, and tries again for a few
    // seconds if Windows refuses. Only one is open at a time.
    internal sealed class MicLevel : IMicLevel
    {
        // Playback takes a turn too, so it starts only after the mic has closed.
        internal static readonly SemaphoreSlim Turn = new SemaphoreSlim(1);
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly Func<IMicSource> open;
        private readonly TimeSpan patience, gap;
        private volatile float level;
        private volatile bool ready, failed;
        private volatile int error;
        public float Level => level;
        public bool Ready => ready;
        public bool Failed => failed;
        public int Error => error;

        public MicClip Clip { get; }

        internal MicLevel(bool test) : this(test ? new MicClip() : null) { }

        private MicLevel(MicClip clip) : this(() => new MicSource(clip)) { Clip = clip; }

        internal MicLevel(Func<IMicSource> open, TimeSpan? patience = null, TimeSpan? gap = null)
        {
            this.open = open;
            this.patience = patience ?? TimeSpan.FromSeconds(3);
            this.gap = gap ?? TimeSpan.FromMilliseconds(250);
            new Thread(Run) { IsBackground = true, Name = "Mic level" }.Start();
        }

        private void Run()
        {
            var token = stop.Token;
            var trying = Stopwatch.StartNew();
            error = unchecked((int)0x800705B4); // Timed out waiting for the last mic to close.
            while (!token.IsCancellationRequested)
            {
                bool mine = false;
                try
                {
                    var left = patience - trying.Elapsed;
                    mine = Turn.Wait(left > TimeSpan.Zero ? left : TimeSpan.Zero, token);
                    if (mine)
                        using (var source = open())
                            while (!token.IsCancellationRequested)
                            {
                                level = source.Read();
                                ready = true;
                                trying.Restart();
                                token.WaitHandle.WaitOne(10);
                            }
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    Debug.WriteLine("Mic level unavailable: " + ex.Message);
                    error = ex.HResult;
                    level = 0;
                }
                finally { if (mine) Turn.Release(); }
                if (token.IsCancellationRequested) return;
                if (trying.Elapsed + gap >= patience)
                {
                    failed = true;
                    return;
                }
                token.WaitHandle.WaitOne(gap);
            }
        }

        public void Dispose() => stop.Cancel();
    }

    // Windows only measures a mic that is in use. A test opens it and keeps what it hears in
    // the clip. Without a clip only the level is read. All COM objects stay on one thread.
    internal sealed class MicSource : IMicSource
    {
        private readonly Stream stream;
        private readonly PhoneMeter meter;
        private readonly MicClip clip;

        internal MicSource(MicClip clip)
        {
            this.clip = clip;
            // The mic Windows used for calls in a live test.
            string id = DefaultMic.Read(0) ?? throw new COMException("No microphone", AudioDevice.NotFound);
            try
            {
                if (clip != null) stream = new Stream(id, clip);
                meter = new PhoneMeter(id);
            }
            catch { Dispose(); throw; }
        }

        public float Read()
        {
            stream?.Collect();
            float level = meter.Read();
            clip?.Mark(level);
            return level;
        }

        public void Dispose()
        {
            meter?.Dispose();
            stream?.Dispose();
        }

        private sealed class Stream : IDisposable
        {
            private IAudioClient client;
            private ICapture capture;
            private readonly MicClip clip;

            internal Stream(string id, MicClip clip)
            {
                this.clip = clip;
                IntPtr format = IntPtr.Zero;
                try
                {
                    client = AudioDevice.Activate<IAudioClient>(id);
                    client.MixFormat(out format);
                    // The size of the extra part is stored after the 16 bytes every format has.
                    var shape = new byte[18 + Marshal.ReadInt16(format, 16)];
                    Marshal.Copy(format, shape, 0, shape.Length);
                    clip.Begin(shape);
                    client.Initialize(0, 0, TimeSpan.FromMilliseconds(200).Ticks, 0, format, IntPtr.Zero);
                    var iid = typeof(ICapture).GUID;
                    client.GetService(ref iid, out object service);
                    capture = (ICapture)service;
                    client.Start();
                }
                catch { Dispose(); throw; }
                finally { if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format); }
            }

            internal void Collect()
            {
                while (true)
                {
                    capture.Next(out uint waiting);
                    if (waiting == 0) return;
                    capture.GetBuffer(out var data, out uint frames, out uint flags, IntPtr.Zero, IntPtr.Zero);
                    // 2 marks silence.
                    clip.Add(data, (int)frames, (flags & 2) != 0);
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

        [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICapture
        {
            void GetBuffer(out IntPtr data, out uint frames, out uint flags, IntPtr position, IntPtr time);
            void ReleaseBuffer(uint frames);
            void Next(out uint frames);
        }
    }
}
