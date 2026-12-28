using System;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Sideplay
{
    // A row of equal bars that light up from the left with the mic's loudness.
    internal sealed class MicBars
    {
        private const double Pitch = 6, Thick = 3, Tall = 20;
        private readonly Path unlit, lit;
        private readonly RectangleGeometry shown = new RectangleGeometry();
        private double level, step, last = double.NaN;
        private int count;
        internal int Lit { get; private set; }

        internal MicBars(Canvas area)
        {
            unlit = Row(area, new SolidColorBrush(Color.FromRgb(48, 55, 73)));
            lit = Row(area, null);
            lit.Clip = shown;
            area.SizeChanged += (s, e) => Fit(e.NewSize.Width);
            Fit(area.ActualWidth);
        }

        private static Path Row(Canvas area, Brush color)
        {
            var row = new Path { Stroke = color, StrokeThickness = Thick, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            area.Children.Add(row);
            return row;
        }

        private void Fit(double width)
        {
            count = Math.Max(0, (int)((width - Thick) / Pitch) + 1);
            // Spread over the full width, so the row ends flush.
            step = count > 1 ? (width - Thick) / (count - 1) : 0;
            var bars = new StringBuilder();
            for (int i = 0; i < count; i++)
                bars.Append(FormattableString.Invariant($"M{Thick / 2 + i * step:0.##},{Thick / 2} V{Tall - Thick / 2} "));
            var shape = Geometry.Parse(bars.ToString());
            shape.Freeze();
            unlit.Data = lit.Data = shape;
            lit.Stroke = new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop(Color.FromRgb(0x74, 0xE9, 0xDB), 0),
                new GradientStop(Color.FromRgb(0x6D, 0xB7, 0xF7), .55),
                new GradientStop(Color.FromRgb(0xA9, 0xA5, 0xFE), 1)
            }, new Point(0, 0), new Point(Math.Max(1, width), 0)) { MappingMode = BrushMappingMode.Absolute };
            Light();
        }

        private void Light()
        {
            Lit = (int)Math.Round(level * count);
            // The edge falls between two bars.
            shown.Rect = new Rect(0, 0, Lit == 0 ? 0 : (Lit - 1) * step + Thick / 2 + step / 2, Tall);
        }

        // Rises fast and falls softly, so speech looks lively.
        internal void Show(float peak, double seconds)
        {
            double dt = double.IsNaN(last) ? 0 : Math.Max(0, Math.Min(.1, seconds - last));
            last = seconds;
            double now = WaveHistory.Loudness(peak);
            level += (now - level) * (1 - Math.Exp(-dt / (now > level ? .025 : .16)));
            Light();
        }

        internal void Clear()
        {
            level = 0;
            last = double.NaN;
            Light();
        }
    }
}
