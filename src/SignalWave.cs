using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Sideplay
{
    // Bars travel from the phone to the headphones. Each keeps the height it got from the
    // sound level when it entered, so beats and pauses pass across.
    internal sealed class WaveHistory
    {
        internal const int Count = 31;
        internal const double Crossing = 1.8, Width = 228, Dot = 3.4;
        private const double Area = 64, Pitch = Width / Count, Tallest = 66;
        // Newest first: height from the level, and each bar's own share of it.
        private readonly double[] heights = new double[40], shares = new double[40];
        private double level, average, scroll, last = double.NaN;
        private int born;

        // Returns true while there is something to redraw.
        internal bool Push(float peak, double seconds)
        {
            // Time lost to a busy PC is skipped, not replayed.
            double dt = double.IsNaN(last) ? 0 : Math.Max(0, Math.Min(.1, seconds - last));
            last = seconds;
            double now = Loudness(peak);
            level += (now - level) * (1 - Math.Exp(-dt / (now > level ? .02 : .14)));
            average += (level - average) * (1 - Math.Exp(-dt / 1.5));
            double height = 1 - Math.Exp(-1.15 * (.62 * level + 1.5 * Math.Max(0, level - average)));
            if (now == 0 && height < .004) height = 0;
            // Once every bar is a dot, hold them still.
            if (now == 0 && height == 0 && Enumerable.Range(0, Count + 1).All(i => Height(i) <= Dot)) return false;
            scroll += dt * Count / Crossing;
            while (scroll >= 1)
            {
                scroll -= 1;
                Array.Copy(heights, 0, heights, 1, heights.Length - 1);
                Array.Copy(shares, 0, shares, 1, shares.Length - 1);
                heights[0] = height;
                shares[0] = .42 + .58 * Hash(++born);
            }
            return true;
        }

        // 0 to 1 over a fixed 36 dB, so quiet sound stays small.
        internal static double Loudness(float peak) =>
            peak > 0 ? Math.Max(0, Math.Min(1, 1 + 20 * Math.Log10(peak) / 36)) : 0;

        private static double Hash(int n)
        {
            double x = Math.Sin(n * 12.9898) * 43758.5453;
            return x - Math.Floor(x);
        }

        internal double Height(int i) => Math.Max(Dot, Tallest * heights[i] * shares[i]);

        internal Geometry Draw()
        {
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                for (int i = 0; i <= Count; i++)
                {
                    double x = (i + scroll - .5) * Pitch;
                    if (x < Dot / 2 || x > Width - Dot / 2) continue;
                    // The round ends add the bar's width to its length.
                    double half = Math.Max(.01, (Height(i) - Dot) / 2);
                    context.BeginFigure(new Point(x, Area / 2 - half), false, false);
                    context.LineTo(new Point(x, Area / 2 + half), true, false);
                }
            }
            geometry.Freeze();
            return geometry;
        }
    }

    internal sealed class WaveView
    {
        private readonly Path path;
        private WaveHistory history;

        internal WaveView(Path path)
        {
            this.path = path;
            Clear();
        }

        internal void Show(float peak, double seconds)
        {
            if (history.Push(peak, seconds)) path.Data = history.Draw();
        }

        internal void Clear()
        {
            history = new WaveHistory();
            path.Data = history.Draw();
        }
    }

    internal enum SignalState { Unknown, Receiving, Silent, Unchanged }

    // A pause and a stalled stream both read zero. Report the level, never
    // disconnect on silence, and tolerate brief gaps between sounds.
    internal sealed class SignalMonitor
    {
        private TimeSpan lastSignal;
        private TimeSpan lastChange;
        private float lastPeak;

        internal SignalMonitor(TimeSpan start) { lastSignal = start; }

        internal SignalState State { get; private set; }

        internal bool Observe(float peak, TimeSpan now)
        {
            var previous = State;
            // Windows can hold the last nonzero sample when the source stops.
            // A constant tone can also do this, so avoid assuming a disconnect.
            if (peak != lastPeak)
            {
                lastPeak = peak;
                lastChange = now;
            }
            if (peak > 0)
            {
                lastSignal = now;
                State = (now - lastChange).TotalSeconds >= 8 ? SignalState.Unchanged : SignalState.Receiving;
            }
            else if ((now - lastSignal).TotalSeconds >= 4)
                State = SignalState.Silent;
            return previous != State;
        }
    }

    internal sealed class SignalWave : IDisposable
    {
        private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(15);
        private static readonly TimeSpan Retry = TimeSpan.FromSeconds(3);
        private readonly Window window;
        private readonly WaveView view;
        private readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Render);
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private SignalMonitor monitor;
        internal event Action SignalChanged;
        internal SignalState State => monitor?.State ?? SignalState.Unknown;
        // Call audio comes in beside the music, on an input of its own.
        private ILevel meter, call;
        private readonly Func<string, System.Threading.Tasks.Task<ILevel>> findMusic, findCall;
        private string sourceId, callId;
        private float callPeak;
        internal float Level { get; private set; }
        private int revision, callRevision;

        public SignalWave(Window window, Path signal, Func<string, System.Threading.Tasks.Task<ILevel>> findMusic = null,
                          Func<string, System.Threading.Tasks.Task<ILevel>> findCall = null)
        {
            this.findMusic = findMusic ?? (async id => await PhoneMeter.Find(id));
            this.findCall = findCall ?? (async id => await PhoneMeter.FindCall(id));
            this.window = window;
            view = new WaveView(signal);
            timer.Tick += Tick;
            window.IsVisibleChanged += VisibilityChanged;
            window.StateChanged += StateChanged;
        }

        public void SetSource(string id)
        {
            if (id == sourceId) return;
            sourceId = id;
            Refresh();
        }

        // The phone's input can be replaced when its connection is reopened.
        public void Reattach() => Refresh();

        // The phone whose call plays on this PC, or null.
        public void SetCall(string id)
        {
            if (id == callId) return;
            callId = id;
            callRevision++;
            ReleaseCall();
            if (id != null) _ = AttachCall(callRevision);
        }

        private async System.Threading.Tasks.Task AttachCall(int request)
        {
            for (int tries = 0; tries < 3 && request == callRevision; tries++)
            {
                ILevel found = null;
                try { found = await findCall(callId); }
                catch (Exception ex) { Debug.WriteLine("Call meter unavailable: " + ex.Message); }
                if (request != callRevision) { found?.Dispose(); return; }
                if ((call = found) != null) return;
                await System.Threading.Tasks.Task.Delay(1000);
            }
            if (request == callRevision) CallLog.Write("call wave: no input");
        }

        private float ReadCall()
        {
            try
            {
                float peak = call.Read();
                callPeak = Math.Max(callPeak, peak);
                return peak;
            }
            catch (COMException) { ReleaseCall(); return 0; }
        }

        private void ReleaseCall()
        {
            if (call == null) return;
            CallLog.Write("call wave: loudest " + callPeak.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
            call.Dispose();
            call = null;
            callPeak = 0;
        }

        private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => Refresh();
        private void StateChanged(object sender, EventArgs e) => Refresh();

        private void Refresh()
        {
            revision++;
            timer.Stop();
            ReleaseMeter();
            if (sourceId != null && window.IsVisible && window.WindowState != WindowState.Minimized)
                _ = Attach(revision);
        }

        private async System.Threading.Tasks.Task Attach(int request, ILevel previous = null)
        {
            ILevel candidate = null;
            try { candidate = await findMusic(sourceId); }
            catch (Exception ex)
            {
                // An endpoint can disappear while Windows is opening or closing it.
                Debug.WriteLine("Phone meter unavailable: " + ex.Message);
            }
            if (request != revision || meter != previous)
            {
                candidate?.Dispose();
                return;
            }
            if (previous != null)
            {
                // Replace only the meter, once per quiet or frozen period. Keep
                // the signal history so a held value cannot restart the animation.
                if (candidate == null) return;
                if (monitor.State == SignalState.Receiving)
                {
                    candidate.Dispose();
                    return;
                }
                meter = candidate;
                previous.Dispose();
                return;
            }
            meter = candidate;
            if (meter != null)
            {
                monitor = new SignalMonitor(clock.Elapsed);
                view.Clear();
            }
            timer.Interval = meter == null ? Retry : Frame;
            timer.Start();
        }

        private void Tick(object sender, EventArgs args)
        {
            if (meter == null)
            {
                timer.Stop();
                _ = Attach(revision);
                return;
            }
            try
            {
                // Music pauses for a call, but its meter can hold the last level, so only one counts.
                float peak = Level = call == null ? meter.Read() : ReadCall();
                var now = clock.Elapsed;
                bool changed = monitor.Observe(peak, now);
                float level = monitor.State == SignalState.Unchanged ? 0 : peak;
                view.Show(level, now.TotalSeconds);
                if (changed)
                {
                    if (monitor.State == SignalState.Silent || monitor.State == SignalState.Unchanged)
                        _ = Attach(revision, meter);
                    SignalChanged?.Invoke();
                }
            }
            catch (COMException)
            {
                ReleaseMeter();
                timer.Interval = Retry;
            }
        }

        private void ReleaseMeter()
        {
            meter?.Dispose();
            meter = null;
            view.Clear();
            bool changed = State != SignalState.Unknown;
            monitor = null;
            if (changed) SignalChanged?.Invoke();
        }

        public void Dispose()
        {
            window.IsVisibleChanged -= VisibilityChanged;
            window.StateChanged -= StateChanged;
            timer.Tick -= Tick;
            sourceId = null;
            Refresh();
            SetCall(null);
        }
    }
}
