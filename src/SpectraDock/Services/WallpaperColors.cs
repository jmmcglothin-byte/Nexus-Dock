using System;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SpectraDock.Interop;

namespace SpectraDock.Services
{
    /// <summary>Picks two vivid, distinct colors from the current desktop wallpaper.</summary>
    public static class WallpaperColors
    {
        public static (Color primary, Color accent)? Extract()
        {
            try
            {
                string path = Native.WallpaperPath();
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;

                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path);
                bmp.DecodePixelWidth = 96;
                bmp.EndInit();
                var conv = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
                int w = conv.PixelWidth, h = conv.PixelHeight, stride = w * 4;
                var px = new byte[h * stride];
                conv.CopyPixels(px, stride, 0);

                // 24 hue buckets weighted by saturation and brightness.
                var weight = new double[24];
                var sumR = new double[24]; var sumG = new double[24]; var sumB = new double[24];
                for (int i = 0; i < px.Length; i += 4)
                {
                    double b = px[i] / 255.0, g = px[i + 1] / 255.0, r = px[i + 2] / 255.0;
                    RgbToHsv(r, g, b, out double hue, out double sat, out double val);
                    if (sat < 0.25 || val < 0.25) continue;
                    int bucket = (int)(hue / 15) % 24;
                    double wgt = sat * sat * val;
                    weight[bucket] += wgt; sumR[bucket] += r * wgt; sumG[bucket] += g * wgt; sumB[bucket] += b * wgt;
                }

                var order = Enumerable.Range(0, 24).OrderByDescending(i => weight[i]).ToList();
                if (weight[order[0]] <= 0) return null;
                int first = order[0];
                // Second color: the strongest bucket at least 60° of hue away, else a shifted first color.
                int second = order.FirstOrDefault(i => weight[i] > 0 && Math.Min(Math.Abs(i - first), 24 - Math.Abs(i - first)) >= 4, -1);

                Color c1 = Vivid(sumR[first] / weight[first], sumG[first] / weight[first], sumB[first] / weight[first], 0);
                Color c2 = second >= 0
                    ? Vivid(sumR[second] / weight[second], sumG[second] / weight[second], sumB[second] / weight[second], 0)
                    : Vivid(sumR[first] / weight[first], sumG[first] / weight[first], sumB[first] / weight[first], 150);
                return (c1, c2);
            }
            catch (Exception ex)
            {
                Log.Error("Wallpaper color extraction", ex);
                return null;
            }
        }

        private static Color Vivid(double r, double g, double b, double hueShift)
        {
            RgbToHsv(r, g, b, out double h, out double s, out double v);
            h = (h + hueShift) % 360;
            s = Math.Max(s, 0.65);
            v = Math.Max(v, 0.85);
            HsvToRgb(h, s, v, out r, out g, out b);
            return Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
        }

        /// <summary>Average color of the strip of the wallpaper along one screen edge ("Bottom", "Top", "Left",
        /// "Right"): what sits behind the dock, so a flat panel can blend into it.</summary>
        public static Color? Band(string edge)
        {
            try
            {
                string path = Native.WallpaperPath();
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path);
                bmp.DecodePixelWidth = 64;
                bmp.EndInit();
                var conv = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
                int w = conv.PixelWidth, h = conv.PixelHeight, stride = w * 4;
                var px = new byte[h * stride];
                conv.CopyPixels(px, stride, 0);
                int bandW = Math.Max(1, w * 15 / 100), bandH = Math.Max(1, h * 15 / 100);
                int x0 = 0, x1 = w, y0 = 0, y1 = h;
                switch (edge)
                {
                    case "Top": y1 = bandH; break;
                    case "Left": x1 = bandW; break;
                    case "Right": x0 = w - bandW; break;
                    default: y0 = h - bandH; break;
                }
                double r = 0, g = 0, b = 0; int n = 0;
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++)
                    {
                        int i = y * stride + x * 4;
                        b += px[i]; g += px[i + 1]; r += px[i + 2]; n++;
                    }
                if (n == 0) return null;
                return Color.FromRgb((byte)(r / n), (byte)(g / n), (byte)(b / n));
            }
            catch { return null; }
        }

        public static void RgbToHsv(double r, double g, double b, out double h, out double s, out double v)
        {
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            v = max;
            s = max == 0 ? 0 : d / max;
            if (d == 0) h = 0;
            else if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
            if (h < 0) h += 360;
        }

        public static void HsvToRgb(double h, double s, double v, out double r, out double g, out double b)
        {
            double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
            (r, g, b) = h < 60 ? (c, x, 0d) : h < 120 ? (x, c, 0d) : h < 180 ? (0d, c, x) :
                        h < 240 ? (0d, x, c) : h < 300 ? (x, 0d, c) : (c, 0d, x);
            r += m; g += m; b += m;
        }
    }
}
