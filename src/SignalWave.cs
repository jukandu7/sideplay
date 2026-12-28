using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Sideplay
{
    // Each bar is the loudest level Windows measured in one short moment. New bars enter
    // beside the phone and travel to the headphones, like sound passing through.
    internal sealed class WaveHistory
    {
        internal const int Count = 45;
        internal const double Step = .026;
        private const double Pitch = 5, Tallest = 25;
        private readonly double[] bars = new double[Count + 1];
        private double next = double.NaN, loudest, ceiling, floor, average;
        private int serial, remaining;

        // Returns true while there is something to redraw.
        internal bool Push(float peak, double seconds)
        {
            if (!(peak > .0005f)) peak = 0;
            if (peak == 0 && remaining == 0)
            {
                next = double.NaN;
                loudest = ceiling = floor = 0;
                return false;
            }
            // Start at once after silence, and never replay time lost to a busy PC.
            if (double.IsNaN(next) || seconds - next > .5) next = seconds;
            loudest = Math.Max(loudest, peak);
            bool drawn = seconds >= next;
            while (seconds >= next)
            {
                Array.Copy(bars, 0, bars, 1, Count);
                bars[0] = Shape(loudest);
                remaining = loudest > 0 ? bars.Length : Math.Max(0, remaining - 1);
                loudest = peak;
                next += Step;
            }
            if (drawn) loudest = 0;
            return true;
        }

        // Loudness in decibels, within a range that slowly follows the sound. Quiet and loud
        // parts then look different at any volume. Rises are instant and falls are softer.
        private double Shape(double peak)
        {
            if (peak <= 0) return 0;
            double loudness = 20 * Math.Log10(peak);
            if (ceiling == 0)
            {
                floor = loudness - 24;
                average = loudness - 6;
            }
            ceiling = Math.Max(-30, Math.Max(loudness, (ceiling == 0 ? loudness : ceiling) - .05));
            floor = loudness < floor ? loudness : floor + (loudness - floor) * .01;
            double bottom = Math.Max(ceiling - 36, Math.Min(ceiling - 10, floor));
            double level = Math.Pow(Math.Max(0, (loudness - bottom) / (ceiling - bottom)), 1.35);
            // Beats and syllables stand out from the last moment. Steady sound settles at mid height.
            level *= .3 + .7 * Math.Max(0, Math.Min(1, .5 + (loudness - average) / 8));
            average += (loudness - average) * .12;
            level = Math.Max(level, bars[0] - .3);
            // Slight variation, so steady sound still reads as movement. A bar keeps its height as it travels.
            return level * (.84 + .16 * Math.Abs(Math.Sin(++serial * 2.4)));
        }

        internal double Height(int i) => bars[i];

        internal Geometry Draw(double seconds = 0)
        {
            double slide = double.IsNaN(next) ? 1 : Math.Max(0, Math.Min(1, 1 - (next - seconds) / Step));
            return Bars(i => bars[i], slide);
        }

        // The still picture shown before a phone connects.
        internal static Geometry Resting() => Bars(i =>
        {
            double x = (i - Count / 2) / (Count / 2.0);
            return .5 * Math.Exp(-3.2 * x * x) * (.4 + .6 * Math.Abs(Math.Sin(i * 2.4)));
        }, 1);

        private static Geometry Bars(Func<int, double> height, double slide)
        {
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                for (int i = 0; i < Count; i++)
                {
                    double place = i - 1 + slide;
                    double edge = Math.Max(0, Math.Min(1, Math.Min((place + 1.5) / 3, (Count - place) / 4)));
                    double half = .5 + Tallest * edge * height(i);
                    double x = 4 + Pitch * place;
                    context.BeginFigure(new Point(x, 32 - half), false, false);
                    context.LineTo(new Point(x, 32 + half), true, false);
                }
            }
            geometry.Freeze();
            return geometry;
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
        private readonly Path signal;
        private readonly Geometry idle;
        private readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Render);
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private SignalMonitor monitor;
        internal event Action SignalChanged;
        internal SignalState State => monitor?.State ?? SignalState.Unknown;
        private PhoneMeter meter;
        private WaveHistory history;
        private string sourceId;
        private int revision;

        public SignalWave(Window window, Path signal)
        {
            this.window = window;
            this.signal = signal;
            signal.Data = idle = WaveHistory.Resting();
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

        private async System.Threading.Tasks.Task Attach(int request, PhoneMeter previous = null)
        {
            PhoneMeter candidate = null;
            try { candidate = await PhoneMeter.Find(sourceId); }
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
                history = new WaveHistory();
                signal.Data = history.Draw();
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
                float peak = meter.Read();
                var now = clock.Elapsed;
                bool changed = monitor.Observe(peak, now);
                float level = monitor.State == SignalState.Unchanged ? 0 : peak;
                if (history.Push(level, now.TotalSeconds)) signal.Data = history.Draw(now.TotalSeconds);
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
            history = null;
            signal.Data = idle;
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
        }
    }
}
