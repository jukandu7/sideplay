using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Sideplay
{
    // The recent sound level, from newest beside the phone to oldest beside the headphones.
    // Smooth curves drift across at one steady speed, and the level sets their height.
    internal sealed class WaveHistory
    {
        internal const int Count = 45, Layers = 3;
        internal const double Step = .075;
        internal const double Width = 228, Middle = 32, Tallest = 28;
        private const double Speed = Width / (Count * Step);
        // Length, height, drift and starting point. The layers cross and separate as they move.
        private static readonly double[,] Shapes = { { 62, 1, 1, 0 }, { 44, -.72, .86, 1.1 }, { 88, .55, 1.12, 2.3 } };
        private static readonly double[] Blend = { .05, .12, .2, .26, .2, .12, .05 };
        private readonly double[] levels = new double[Count + 2];
        private double next = double.NaN, loudest, sum, ceiling, floor, average, pulse;
        private int reads, remaining;

        // Returns true while there is something to redraw.
        internal bool Push(float peak, double seconds)
        {
            if (!(peak > .0005f)) peak = 0;
            if (peak == 0 && remaining == 0)
            {
                next = double.NaN;
                loudest = sum = ceiling = floor = pulse = 0;
                reads = 0;
                return false;
            }
            // Start at once after silence, and never replay time lost to a busy PC.
            if (double.IsNaN(next) || seconds - next > .5) next = seconds;
            loudest = Math.Max(loudest, peak);
            sum += peak;
            reads++;
            while (seconds >= next)
            {
                Array.Copy(levels, 0, levels, 1, levels.Length - 1);
                // Part peak and part average, so dense sound keeps its ups and downs.
                if (reads > 0) levels[0] = Shape(.5 * loudest + .5 * sum / reads);
                remaining = levels[0] > 0 ? levels.Length : Math.Max(0, remaining - 1);
                loudest = sum = 0;
                reads = 0;
                next += Step;
            }
            // The whole wave breathes with each beat, so it answers at once while it drifts slowly.
            double beat = peak > 0 ? Math.Max(0, Math.Min(1, .4 + (20 * Math.Log10(peak) - average) / 9)) : 0;
            pulse += (beat - pulse) * (beat > pulse ? .22 : .045);
            return true;
        }

        // Loudness in decibels, within a range that slowly follows the sound. Quiet and loud
        // parts then look different at any volume.
        private double Shape(double peak)
        {
            // Rise within two steps and settle over about half a second.
            double lowest = Math.Max(0, levels[1] - .15);
            if (peak <= 0) return lowest;
            double loudness = 20 * Math.Log10(peak);
            if (ceiling == 0)
            {
                floor = loudness - 24;
                average = loudness - 6;
            }
            ceiling = Math.Max(-30, Math.Max(loudness, (ceiling == 0 ? loudness : ceiling) - .14));
            floor = loudness < floor ? loudness : floor + (loudness - floor) * .03;
            double bottom = Math.Max(ceiling - 36, Math.Min(ceiling - 10, floor));
            double level = .13 + .87 * Math.Pow(Math.Max(0, (loudness - bottom) / (ceiling - bottom)), 1.35);
            // Beats and syllables stand out from the last moment. Steady sound settles near half height.
            level *= .3 + .7 / (1 + Math.Exp(-(loudness - average) / 2.2 + .35));
            average += (loudness - average) * .28;
            return Math.Max(lowest, Math.Min(level, levels[1] + .6));
        }

        internal double Level(int i) => levels[i];

        internal Geometry[] Draw(double seconds = 0)
        {
            double slide = double.IsNaN(next) ? 1 : Math.Max(0, Math.Min(1, 1 - (next - seconds) / Step));
            var smooth = new double[levels.Length];
            for (int i = 0; i < smooth.Length; i++)
            {
                for (int k = 0; k < Blend.Length; k++)
                    smooth[i] += Blend[k] * levels[Math.Max(0, Math.Min(levels.Length - 1, i + k - Blend.Length / 2))];
                // A soft limit keeps headroom, so only real peaks come near the top.
                smooth[i] = Math.Tanh((.8 + 1.3 * pulse) * smooth[i]);
            }
            double At(int i) => smooth[Math.Max(0, Math.Min(smooth.Length - 1, i))];
            return Curves(x =>
            {
                // A cubic B-spline has no corners, however quickly the level changes.
                double place = Math.Max(0, Math.Min(Count, x / Width * Count + 1 - slide));
                int i = (int)place;
                double t = place - i, u = 1 - t;
                return (u * u * u * At(i - 1) + (3 * t * t * t - 6 * t * t + 4) * At(i) +
                    (3 * u * u * u - 6 * u * u + 4) * At(i + 1) + t * t * t * At(i + 2)) / 6;
            }, seconds);
        }

        // The still picture shown before a phone connects.
        internal static Geometry[] Resting() => Curves(x => .5 * Math.Exp(-Math.Pow((x - Width / 2) / 62, 2)), .4);

        private static Geometry[] Curves(Func<double, double> level, double seconds)
        {
            const int points = 92;
            var heights = new double[points + 1];
            for (int i = 0; i <= points; i++)
            {
                double x = Width * i / points;
                // Nothing at both ends, full through the middle.
                heights[i] = Tallest * Math.Pow(Math.Sin(Math.PI * i / points), .7) * level(x);
            }
            var curves = new Geometry[Layers];
            for (int layer = 0; layer < Layers; layer++)
            {
                var geometry = new StreamGeometry();
                using (var context = geometry.Open())
                {
                    for (int i = 0; i <= points; i++)
                    {
                        double x = Width * i / points - Speed * Shapes[layer, 2] * seconds;
                        double ripple = Math.Sin(2 * Math.PI * x / Shapes[layer, 0] + Shapes[layer, 3]);
                        // A second, longer swell keeps the crests uneven.
                        ripple *= .78 + .22 * Math.Sin(2 * Math.PI * x / 151 + 2 * layer);
                        var point = new Point(Width * i / points, Middle - heights[i] * Shapes[layer, 1] * ripple);
                        if (i == 0) context.BeginFigure(point, false, false);
                        else context.LineTo(point, true, true);
                    }
                }
                geometry.Freeze();
                curves[layer] = geometry;
            }
            return curves;
        }
    }

    // Draws one wave on the Path layers of a panel. The first Path is a soft glow.
    internal sealed class WaveView
    {
        private readonly Path[] paths;
        private WaveHistory history = new WaveHistory();
        private bool odd, moving;

        internal WaveView(Panel panel) { paths = panel.Children.OfType<Path>().ToArray(); }

        internal void Show(float peak, double seconds)
        {
            if (history.Push(peak, seconds))
            {
                // Read every time so no beat is missed, but draw every other time.
                moving = true;
                if (odd = !odd) Set(history.Draw(seconds));
            }
            else if (moving) Clear();
        }

        internal void Clear()
        {
            history = new WaveHistory();
            moving = false;
            Set(history.Draw());
        }

        internal void Rest() => Set(WaveHistory.Resting());

        private void Set(Geometry[] curves)
        {
            paths[0].Data = curves[0];
            for (int i = 0; i < curves.Length; i++) paths[i + 1].Data = curves[i];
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
        private PhoneMeter meter;
        private string sourceId;
        private int revision;

        public SignalWave(Window window, Panel signal)
        {
            this.window = window;
            view = new WaveView(signal);
            view.Rest();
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
                float peak = meter.Read();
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
            view.Rest();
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
