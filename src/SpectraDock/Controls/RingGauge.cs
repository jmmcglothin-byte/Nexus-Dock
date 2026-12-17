using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace SpectraDock.Controls
{
    /// <summary>Circular gauge: a 300° arc track, a filled arc for the value and centered text.</summary>
    public class RingGauge : FrameworkElement
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double),
            typeof(RingGauge), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string),
            typeof(RingGauge), new FrameworkPropertyMetadata("--", FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty RingBrushProperty = DependencyProperty.Register(nameof(RingBrush), typeof(Brush),
            typeof(RingGauge), new FrameworkPropertyMetadata(Brushes.Teal, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty IsAlertProperty = DependencyProperty.Register(nameof(IsAlert), typeof(bool),
            typeof(RingGauge), new FrameworkPropertyMetadata(false, OnAlertChanged));

        public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
        public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
        public Brush RingBrush { get => (Brush)GetValue(RingBrushProperty); set => SetValue(RingBrushProperty, value); }
        public bool IsAlert { get => (bool)GetValue(IsAlertProperty); set => SetValue(IsAlertProperty, value); }

        private static readonly Brush TrackBrush = Freeze(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)));
        private static readonly Brush InnerBrush = Freeze(new SolidColorBrush(Color.FromArgb(120, 10, 24, 28)));
        private static readonly Brush AlertBrush = Freeze(new SolidColorBrush(Color.FromRgb(255, 77, 77)));
        private static readonly Typeface Face = new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"),
            FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        private readonly DispatcherTimer _pulse = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        private double _phase;

        public RingGauge()
        {
            _pulse.Tick += (s, e) => { _phase += 0.25; InvalidateVisual(); };
            Unloaded += (s, e) => _pulse.Stop();
        }

        private static void OnAlertChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var g = (RingGauge)d;
            if ((bool)e.NewValue) g._pulse.Start(); else { g._pulse.Stop(); g.InvalidateVisual(); }
        }

        private static Brush Freeze(Brush b) { b.Freeze(); return b; }

        // Matches the Network Intelligence gauge.
        protected override Size MeasureOverride(Size availableSize) => new Size(40, 40);

        protected override void OnRender(DrawingContext dc)
        {
            double size = Math.Min(ActualWidth, ActualHeight);
            if (size <= 0) return;
            double thick = Math.Max(2, size * 0.068);
            var center = new Point(ActualWidth / 2, ActualHeight / 2);
            double radius = size / 2 - thick / 2;

            dc.DrawEllipse(InnerBrush, null, center, radius - thick / 2, radius - thick / 2);
            DrawArc(dc, center, radius, 120, 300, new Pen(TrackBrush, thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });

            double v = Math.Clamp(Value, 0, 1);
            Brush brush = IsAlert ? AlertBrush : RingBrush;
            if (v > 0.001)
            {
                var pen = new Pen(brush, thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                if (IsAlert) dc.PushOpacity(0.55 + 0.45 * Math.Abs(Math.Sin(_phase)));
                DrawArc(dc, center, radius, 120, 300 * v, pen);
                if (IsAlert) dc.Pop();
            }

            var ft = new FormattedText(Text ?? "", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face,
                Math.Max(9, size * 0.28), Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(ft, new Point(center.X - ft.Width / 2, center.Y - ft.Height / 2));
        }

        private static void DrawArc(DrawingContext dc, Point c, double r, double startDeg, double sweepDeg, Pen pen)
        {
            if (sweepDeg <= 0) return;
            double a0 = startDeg * Math.PI / 180, a1 = (startDeg + sweepDeg) * Math.PI / 180;
            var p0 = new Point(c.X + r * Math.Cos(a0), c.Y + r * Math.Sin(a0));
            var p1 = new Point(c.X + r * Math.Cos(a1), c.Y + r * Math.Sin(a1));
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(p0, false, false);
                ctx.ArcTo(p1, new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise, true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(null, pen, geo);
        }
    }
}
