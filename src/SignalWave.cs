using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Sideplay
{
    // The newest peak enters at the phone end. Older peaks move toward the headphones.
    internal sealed class WaveHistory
    {
        internal const int Count = 33;
        private readonly double[] samples = new double[Count];
        private double ceiling;
        private int remaining;

        internal bool Push(float peak)
        {
            if (!(peak > .0005f)) peak = 0;
            if (peak == 0 && remaining == 0) return false;
            if (peak > 0) remaining = Count;
            else remaining--;

            // Keep quiet passages legible and let loud transients recede gradually.
            ceiling = Math.Max(.16, Math.Max(peak, ceiling * .987));
            Array.Copy(samples, 0, samples, 1, Count - 1);
            samples[0] = Math.Sqrt(peak / ceiling);
            if (remaining == 0) ceiling = 0;
            return true;
        }

        internal double Height(int i)
        {
            double pulse = samples[i] * .70;
            if (i > 0) pulse += samples[i - 1] * .15;
            if (i < Count - 1) pulse += samples[i + 1] * .15;
            double taper = Math.Sin(Math.PI * (i + .5) / Count);
            return 1 + taper * (1 + 27 * pulse);
        }

        internal Geometry Draw()
        {
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                for (int i = 0; i < Count; i++)
                {
                    double x = 2 + 7 * i;
                    double half = Height(i);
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
        private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(33);
        private static readonly TimeSpan Retry = TimeSpan.FromSeconds(3);
        private readonly Window window;
        private readonly Path signal;
        private readonly Geometry idle;
        private readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Background);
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
                System.Diagnostics.Debug.WriteLine("Phone meter unavailable: " + ex.Message);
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
                if (history.Push(meter.Read())) signal.Data = history.Draw();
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
