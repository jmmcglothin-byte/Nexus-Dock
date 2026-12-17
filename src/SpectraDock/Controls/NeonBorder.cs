using System;
using System.Windows;
using System.Windows.Media;

namespace SpectraDock.Controls
{
    /// <summary>
    /// A continuous "neon tube" around a rounded rectangle. Colors are stops spaced evenly around the loop,
    /// clockwise from the top-left corner (the same order as the SignalRGB edge LEDs), and blend smoothly.
    /// </summary>
    public class NeonBorder : FrameworkElement
    {
        private Color[] _colors = { Color.FromRgb(46, 230, 201) };
        private const int Segments = 200;

        public double Thickness { get; set; } = 2.5;
        public double Radius { get; set; } = 8;
        public double Inset { get; set; } = 2;

        public void SetColors(Color[] colors)
        {
            if (colors == null || colors.Length == 0) return;
            _colors = colors;
            InvalidateVisual();
        }

        protected override Size MeasureOverride(Size availableSize) => new Size(0, 0);

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth - 2 * Inset, h = ActualHeight - 2 * Inset;
            if (w <= 2 || h <= 2) return;
            double r = Math.Max(0, Math.Min(Radius, Math.Min(w, h) / 2));

            // Perimeter pieces, clockwise starting at the top edge just after the top-left corner.
            double straightW = w - 2 * r, straightH = h - 2 * r, arc = Math.PI * r / 2;
            double total = 2 * straightW + 2 * straightH + 4 * arc;

            // Each short piece is drawn with a gradient between its two end colors, so the tube is one continuous
            // blend with no beads where pieces meet.
            Point prev = PointAt(0, w, h, r, straightW, straightH, arc);
            Color prevColor = ColorAt(0);
            for (int i = 1; i <= Segments; i++)
            {
                double t = (double)i / Segments;
                Point p = PointAt(total * t, w, h, r, straightW, straightH, arc);
                Color c = ColorAt(t % 1.0);
                if (prevColor.A > 2 || c.A > 2)
                {
                    var a = new Point(prev.X + Inset, prev.Y + Inset);
                    var b = new Point(p.X + Inset, p.Y + Inset);
                    var brush = new LinearGradientBrush(prevColor, c, a, b) { MappingMode = BrushMappingMode.Absolute };
                    // Square caps overlap neighbours by half the thickness, which hides the hairline seams between pieces.
                    // Colors are opaque, so the overlap never shows as a brighter bead.
                    var pen = new Pen(brush, Thickness) { StartLineCap = PenLineCap.Square, EndLineCap = PenLineCap.Square };
                    dc.DrawLine(pen, a, b);
                }
                prev = p;
                prevColor = c;
            }
        }

        private Color ColorAt(double t)
        {
            int n = _colors.Length;
            if (n == 1) return _colors[0];
            // Stop k sits at (k + 0.5) / n around the loop.
            double pos = t * n - 0.5;
            if (pos < 0) pos += n;
            int a = (int)Math.Floor(pos) % n, b = (a + 1) % n;
            double f = pos - Math.Floor(pos);
            Color ca = _colors[a], cb = _colors[b];
            return Color.FromArgb(
                (byte)(ca.A + (cb.A - ca.A) * f),
                (byte)(ca.R + (cb.R - ca.R) * f),
                (byte)(ca.G + (cb.G - ca.G) * f),
                (byte)(ca.B + (cb.B - ca.B) * f));
        }

        private static Point PointAt(double d, double w, double h, double r, double sw, double sh, double arc)
        {
            // top edge
            if (d <= sw) return new Point(r + d, 0);
            d -= sw;
            if (d <= arc) return Arc(w - r, r, r, -90 + d / arc * 90);
            d -= arc;
            // right edge
            if (d <= sh) return new Point(w, r + d);
            d -= sh;
            if (d <= arc) return Arc(w - r, h - r, r, 0 + d / arc * 90);
            d -= arc;
            // bottom edge
            if (d <= sw) return new Point(w - r - d, h);
            d -= sw;
            if (d <= arc) return Arc(r, h - r, r, 90 + d / arc * 90);
            d -= arc;
            // left edge
            if (d <= sh) return new Point(0, h - r - d);
            d -= sh;
            return Arc(r, r, r, 180 + Math.Min(d / arc, 1) * 90);
        }

        private static Point Arc(double cx, double cy, double r, double deg)
        {
            double a = deg * Math.PI / 180;
            return new Point(cx + r * Math.Cos(a), cy + r * Math.Sin(a));
        }
    }
}
