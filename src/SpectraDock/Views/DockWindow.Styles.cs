using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SpectraDock.Interop;
using SpectraDock.Services;

namespace SpectraDock.Views
{
    /// <summary>
    /// Dock styles:
    ///  * Glass   — frosted acrylic with the neon border (the original look).
    ///  * Frosted — "frosted neon": the whole glass is lit, by SignalRGB's glass zone when it's streaming,
    ///              otherwise by the dock's own colors. A small color grid is blended into a smooth field.
    ///  * Flat    — no blur, border or neon; a flat panel tinted from the wallpaper behind the dock, so it
    ///              looks built into the desktop. Underglow and gauge rings still follow SignalRGB.
    /// </summary>
    public partial class DockWindow
    {
        private const int BackdropNone = 1;
        private static readonly Brush EdgeLine = MakeFrozen(Color.FromArgb(0x30, 255, 255, 255));

        private WriteableBitmap _frostBmp;
        private byte[] _frostPixels;
        private double[] _frostSmooth;
        private long _frostLastMs, _frostSmoothMs;

        /// <summary>The style actually shown: when SignalRGB lights the whole body, the dock is always Frosted neon.</summary>
        private string EffectiveStyle => S.SignalRgbEnabled && S.ZoneGlass ? "Frosted" : S.DockStyle;
        private bool IsFlat => EffectiveStyle == "Flat";
        private bool IsFrosted => EffectiveStyle == "Frosted";

        private static Brush MakeFrozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        /// <summary>Applies the chosen style to the dock and every floating panel.</summary>
        internal static readonly Brush FinishBrush = CreateFinish();
        private static Brush CreateFinish()
        {
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(46, 255, 255, 255), 0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(9, 255, 255, 255), 0.12));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(26, 0, 6, 16), 0.82));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(6, 0, 6, 16), 1));
            brush.Freeze();
            return brush;
        }

        private double[] _targetBuffer, _fieldBuffer;

        private void ApplyStyle()
        {
            int backdrop = IsFlat ? BackdropNone : Native.DWMSBT_TRANSIENTWINDOW;
            if (_hwnd != IntPtr.Zero && !_noBackdrop) Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
            GlassFinish.Background = IsFlat ? null : FinishBrush;
            TintLayer.BorderBrush = IsFlat ? Brushes.Transparent : EdgeLine;
            foreach (var f in FloatingPanels) f.ApplyStyle(IsFlat, _noBackdrop);

            _frostBmp = null; // rebuilt on the next frame if Frosted
            if (IsFlat)
            {
                // The wallpaper strip behind the dock, darkened a little so white icons stay readable.
                string edge = S.Vertical ? S.VerticalEdge : S.HorizontalEdge;
                var c = WallpaperColors.Band(edge) ?? Color.FromRgb(8, 22, 26);
                c = Color.FromRgb((byte)(c.R * 0.7), (byte)(c.G * 0.7), (byte)(c.B * 0.7));
                double a = _noBackdrop ? 1 : Math.Clamp(S.FlatOpacity, 0.1, 0.9);
                VM.TintBrush = Frozen(Color.FromArgb((byte)(a * 255), c.R, c.G, c.B));
            }
            else ApplyTint(); // Frosted starts from the plain tint and is painted over on the next frame
        }

        /// <summary>For each glass column, the edge LED above it and the one below it, using the same layout rule
        /// as the add-on (LEDs evenly spaced clockwise around a 48x8 strip, 8x48 when vertical).</summary>
        private void EdgeColumns(int cols, out int[] top, out int[] bottom)
        {
            int n = _srgb.EdgeLeds;
            bool vertical = S.Vertical;
            double w = vertical ? 8 : 48, h = vertical ? 48 : 8, iw = w - 1, ih = h - 1, per = 2 * (iw + ih);
            var xs = new double[n]; var ys = new double[n];
            for (int i = 0; i < n; i++)
            {
                double d = (i + 0.5) / n * per;
                if (d < iw) { xs[i] = d; ys[i] = 0; }
                else if (d < iw + ih) { xs[i] = iw; ys[i] = d - iw; }
                else if (d < 2 * iw + ih) { xs[i] = iw - (d - iw - ih); ys[i] = ih; }
                else { xs[i] = 0; ys[i] = ih - (d - 2 * iw - ih); }
            }
            top = new int[cols]; bottom = new int[cols];
            for (int c = 0; c < cols; c++)
            {
                double along = (c + 0.5) / cols * (vertical ? ih : iw);
                double bestA = double.MaxValue, bestB = double.MaxValue;
                for (int i = 0; i < n; i++)
                {
                    // "Top" side is y=0 (x=0 when vertical); "bottom" the opposite long side.
                    double pos = vertical ? ys[i] : xs[i], cross = vertical ? xs[i] : ys[i], crossMax = vertical ? iw : ih;
                    double dA = Math.Abs(pos - along) + cross * 4, dB = Math.Abs(pos - along) + (crossMax - cross) * 4;
                    if (dA < bestA) { bestA = dA; top[c] = i; }
                    if (dB < bestB) { bestB = dB; bottom[c] = i; }
                }
            }
        }

        /// <summary>Once per dock version: if SignalRGB is running the older add-on (no Glass zone), offer the update.
        /// SignalRGB always asks you to approve add-on installs, so this opens its install prompt.</summary>
        private void CheckAddonVersion()
        {
            if (!S.SignalRgbEnabled || !_srgb.IsStreaming || _srgb.Protocol != 1) return;
            int build = UpdateService.CurrentBuild;
            if (S.AddonUpdateOffered == build && build != 0) return;
            S.AddonUpdateOffered = build;
            SaveSettings();
            // A notification, not a window in front of what you're doing.
            NotifyClick("A newer SpectraDock add-on for SignalRGB is available (it lets the whole Frosted neon glass follow SignalRGB). " +
                "Click here to update it; SignalRGB will ask you to approve.", () => SignalRgbService.OpenAddonInstall());
        }

        /// <summary>Frosted neon: paints the color field behind the icons (about 30 times a second).</summary>
        private void RenderFrost(bool streaming, Color[] frame)
        {
            if (!IsFrosted) return;
            long now = _neonClock.ElapsedMilliseconds;
            if (_frostBmp != null && now - _frostLastMs < 30) return;
            _frostLastMs = now;

            bool fromRgb = streaming && S.ZoneGlass && _srgb.GlassCols > 0 && _srgb.GlassRows > 0;
            // Older add-on (no Glass zone): light the glass from SignalRGB's edge LEDs instead, so it still follows SignalRGB.
            bool fromEdge = !fromRgb && streaming && S.ZoneGlass && _srgb.EdgeLeds > 4;
            int cols = fromRgb ? _srgb.GlassCols : 24, rows = fromRgb ? _srgb.GlassRows : 3;
            int[] topLed = null, bottomLed = null;
            if (fromEdge) EdgeColumns(cols, out topLed, out bottomLed);
            int n = cols * rows;

            // Target colors, column by column.
            if (_targetBuffer == null || _targetBuffer.Length != n * 3)
            {
                _targetBuffer = new double[n * 3];
                _fieldBuffer = new double[n * 3];
            }
            var target = _targetBuffer;
            double t = _neonClock.Elapsed.TotalSeconds * 0.125 * Math.Clamp(S.NeonSpeed, 0.3, 3);
            for (int c = 0; c < cols; c++)
                for (int r = 0; r < rows; r++)
                {
                    Color col;
                    if (fromRgb) col = frame[_srgb.GlassStart + c * rows + r];
                    else if (fromEdge)
                    {
                        Color a = frame[topLed[c]], b = frame[bottomLed[c]];
                        double k = rows == 1 ? 0.5 : (double)r / (rows - 1);
                        col = Color.FromRgb((byte)(a.R + (b.R - a.R) * k), (byte)(a.G + (b.G - a.G) * k), (byte)(a.B + (b.B - a.B) * k));
                    }
                    else if (S.NeonMode == "Rainbow")
                    {
                        WallpaperColors.HsvToRgb(((double)c / cols + t + r * 0.03) % 1.0 * 360, 0.9, 1, out double rr, out double gg, out double bb);
                        col = Color.FromRgb((byte)(rr * 255), (byte)(gg * 255), (byte)(bb * 255));
                    }
                    else
                    {
                        // A slow wave between your two colors.
                        double k = (Math.Sin(2 * Math.PI * ((double)c / cols - t) + r * 0.6) + 1) / 2;
                        col = Color.FromRgb((byte)(_primary.R + (_accent.R - _primary.R) * k), (byte)(_primary.G + (_accent.G - _primary.G) * k), (byte)(_primary.B + (_accent.B - _primary.B) * k));
                    }
                    int i = (c * rows + r) * 3;
                    target[i] = col.R; target[i + 1] = col.G; target[i + 2] = col.B;
                }

            // Ease toward each new frame so motion glides.
            double dt = Math.Clamp((now - _frostSmoothMs) / 1000.0, 0, 0.2);
            _frostSmoothMs = now;
            double follow = 1 - Math.Exp(-dt / 0.06);
            if (_frostSmooth == null || _frostSmooth.Length != target.Length) { _frostSmooth = (double[])target.Clone(); follow = 1; }
            for (int i = 0; i < target.Length; i++) _frostSmooth[i] += (target[i] - _frostSmooth[i]) * follow;

            // Frost: melt neighbouring columns together, and pull the rows toward each other.
            int soft = Math.Clamp(S.FrostSoftness, 0, 8);
            var field = _fieldBuffer;
            for (int c = 0; c < cols; c++)
                for (int r = 0; r < rows; r++)
                    for (int ch = 0; ch < 3; ch++)
                    {
                        double sum = 0; int cnt = 0;
                        for (int d = -soft; d <= soft; d++)
                        {
                            int cc = Math.Clamp(c + d, 0, cols - 1);
                            sum += _frostSmooth[(cc * rows + r) * 3 + ch]; cnt++;
                        }
                        field[(c * rows + r) * 3 + ch] = sum / cnt;
                    }
            double rowMix = soft / 10.0;
            for (int c = 0; c < cols; c++)
                for (int ch = 0; ch < 3; ch++)
                {
                    double mean = 0;
                    for (int r = 0; r < rows; r++) mean += field[(c * rows + r) * 3 + ch];
                    mean /= rows;
                    for (int r = 0; r < rows; r++) { int i = (c * rows + r) * 3 + ch; field[i] += (mean - field[i]) * rowMix; }
                }

            // Over a dark base so white icons stay readable; strength sets how much color comes through.
            double s = Math.Clamp(S.FrostStrength, 0.1, 0.9);
            byte alpha = (byte)((_noBackdrop ? 1.0 : 0.5 + 0.4 * s) * 255);
            bool vertical = S.Vertical;
            int w = vertical ? rows : cols, h = vertical ? cols : rows;
            if (_frostBmp == null || _frostBmp.PixelWidth != w || _frostBmp.PixelHeight != h)
            {
                _frostBmp = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
                _frostPixels = new byte[w * h * 4];
                var brush = new ImageBrush(_frostBmp) { Stretch = Stretch.Fill };
                RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.Linear); // smooth blend between cells
                VM.TintBrush = brush;
            }
            for (int c = 0; c < cols; c++)
                for (int r = 0; r < rows; r++)
                {
                    int i = (c * rows + r) * 3;
                    int x = vertical ? r : c, y = vertical ? c : r;
                    int o = (y * w + x) * 4;
                    double R = 14 + (field[i] - 14) * s, G = 20 + (field[i + 1] - 20) * s, B = 24 + (field[i + 2] - 24) * s;
                    // A faint white haze makes it read as frosted rather than painted.
                    R = R * 0.92 + 255 * 0.08; G = G * 0.92 + 255 * 0.08; B = B * 0.92 + 255 * 0.08;
                    _frostPixels[o] = (byte)Math.Clamp(B, 0, 255);
                    _frostPixels[o + 1] = (byte)Math.Clamp(G, 0, 255);
                    _frostPixels[o + 2] = (byte)Math.Clamp(R, 0, 255);
                    _frostPixels[o + 3] = alpha;
                }
            _frostBmp.WritePixels(new Int32Rect(0, 0, w, h), _frostPixels, w * 4, 0);
        }
    }
}
