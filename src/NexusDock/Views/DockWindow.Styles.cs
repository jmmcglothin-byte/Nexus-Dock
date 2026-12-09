using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NexusDock.Interop;
using NexusDock.Services;

namespace NexusDock.Views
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

        private bool IsFlat => S.DockStyle == "Flat";
        private bool IsFrosted => S.DockStyle == "Frosted";

        private static Brush MakeFrozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        /// <summary>Applies the chosen style to the dock and every floating panel.</summary>
        private void ApplyStyle()
        {
            int backdrop = IsFlat ? BackdropNone : Native.DWMSBT_TRANSIENTWINDOW;
            if (_hwnd != IntPtr.Zero && !_noBackdrop) Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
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

        /// <summary>Frosted neon: paints the color field behind the icons (about 30 times a second).</summary>
        private void RenderFrost(bool streaming, Color[] frame)
        {
            if (!IsFrosted) return;
            long now = _neonClock.ElapsedMilliseconds;
            if (_frostBmp != null && now - _frostLastMs < 30) return;
            _frostLastMs = now;

            bool fromRgb = streaming && S.ZoneGlass && _srgb.GlassCols > 0 && _srgb.GlassRows > 0;
            int cols = fromRgb ? _srgb.GlassCols : 24, rows = fromRgb ? _srgb.GlassRows : 3;
            int n = cols * rows;

            // Target colors, column by column.
            var target = new double[n * 3];
            double t = _neonClock.Elapsed.TotalSeconds * 0.125 * Math.Clamp(S.NeonSpeed, 0.3, 3);
            for (int c = 0; c < cols; c++)
                for (int r = 0; r < rows; r++)
                {
                    Color col;
                    if (fromRgb) col = frame[_srgb.GlassStart + c * rows + r];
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
            var field = new double[target.Length];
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
