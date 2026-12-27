using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Sideplay
{
    // The middle bar shows the latest level. Short echoes spread to both sides.
    internal sealed class WaveHistory
    {
        internal const int Count = 29;
        private const int Middle = Count / 2;
        private readonly double[] samples = new double[Middle + 1];
        private double ceiling;
        private int remaining;

        internal bool Push(float peak)
        {
            if (!(peak > .0005f)) peak = 0;
            if (peak == 0 && remaining == 0) return false;
            if (peak > 0) remaining = samples.Length;
            else remaining--;

            ceiling = Math.Max(.22, Math.Max(peak, ceiling * .993));
            Array.Copy(samples, 0, samples, 1, samples.Length - 1);
            samples[0] = Math.Pow(peak / ceiling, .65);
            if (remaining == 0) ceiling = 0;
            return true;
        }

        internal double Height(int i, double seconds = 0)
        {
            int age = Math.Abs(i - Middle);
            double pulse = samples[age] * .72;
            if (age > 0) pulse += samples[age - 1] * .14;
            if (age < Middle) pulse += samples[age + 1] * .14;

            double level = pulse * .80 + samples[0] * .20;
            double edge = Math.Min(1, (Middle + .5 - age) / 6.5);
            double taper = edge * edge * (3 - 2 * edge) * (1 - .24 * age / Middle);

            // Shape only the sustained part. A new beat still peaks on its first frame.
            double neighbor = samples[age == 0 ? 1 : age - 1];
            double sustained = Math.Min(level, Math.Min(samples[age], neighbor));
            if (sustained > 0)
            {
                // Vary crest spacing and height as the ripple travels toward the headphones.
                double x = i - Middle;
                double phase = 1.17 * x - 8.4 * seconds + .72 * Math.Sin(.55 * x + 3.6 * seconds);
                double crest = .5 + .5 * Math.Cos(phase);
                double accent = .83 + .17 * Math.Cos(.68 * x + 4.2 * seconds);
                double ripple = .12 + .88 * crest * Math.Sqrt(crest) * accent;
                level -= sustained * (1 - ripple);
            }
            return .5 + taper * (.5 + 14 * level);
        }

        internal Geometry Draw(double seconds = 0)
        {
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                for (int i = 0; i < Count; i++)
                {
                    double x = 114 + 7 * (i - Middle);
                    double half = Height(i, seconds);
                    context.BeginFigure(new Point(x, 32 - half), false, false);
                    context.LineTo(new Point(x, 32 + half), true, false);
                }
            }
            geometry.Freeze();
            return geometry;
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
        private PhoneMeter meter;
        private WaveHistory history;
        private string sourceId;
        private int revision;

        public SignalWave(Window window, Path signal)
        {
            this.window = window;
            this.signal = signal;
            idle = signal.Data;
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

        private async System.Threading.Tasks.Task Attach(int request)
        {
            PhoneMeter candidate = null;
            try { candidate = await PhoneMeter.Find(sourceId); }
            catch (Exception ex)
            {
                // An endpoint can disappear while Windows is opening or closing it.
                Debug.WriteLine("Phone meter unavailable: " + ex.Message);
            }
            if (request != revision)
            {
                candidate?.Dispose();
                return;
            }
            meter = candidate;
            if (meter != null)
            {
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
                if (history.Push(meter.Read())) signal.Data = history.Draw(clock.Elapsed.TotalSeconds);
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
