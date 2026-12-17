using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using WinForms = System.Windows.Forms;

namespace SpectraDock.Services
{
    /// <summary>
    /// Monitor helpers that work in real screen pixels, so placement is right on every monitor even when they use
    /// different scaling (say a 4K at 150% next to a 1080p at 100%). The app is per-monitor DPI aware, so
    /// Screen.AllScreens reports physical pixels.
    /// </summary>
    public static class Monitors
    {
        public const string Primary = "";
        public const string FollowMouse = "follow";

        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT r, int size);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hmon, int type, out uint dpiX, out uint dpiY);
        private const uint SWP_NOSIZE = 0x1, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

        public static WinForms.Screen[] All => WinForms.Screen.AllScreens;

        /// <summary>"Monitor 2 · 2560×1440 (main)" style names, numbered left to right.</summary>
        public static List<(string id, string label)> Choices()
        {
            var list = new List<(string, string)>();
            int n = 1;
            foreach (var s in All.OrderBy(s => s.Bounds.Left).ThenBy(s => s.Bounds.Top))
                list.Add((s.DeviceName, $"Monitor {n++} · {s.Bounds.Width}×{s.Bounds.Height}{(s.Primary ? " (main)" : "")}"));
            return list;
        }

        public static WinForms.Screen UnderCursor()
        {
            GetCursorPos(out var p);
            return WinForms.Screen.FromPoint(new System.Drawing.Point(p.X, p.Y));
        }

        /// <summary>The monitor the setting asks for; falls back to the main monitor if that one is unplugged.</summary>
        public static WinForms.Screen Resolve(string choice, WinForms.Screen followCurrent = null)
        {
            if (choice == FollowMouse) return followCurrent ?? UnderCursor();
            if (!string.IsNullOrEmpty(choice))
            {
                var s = All.FirstOrDefault(x => string.Equals(x.DeviceName, choice, StringComparison.OrdinalIgnoreCase));
                if (s != null) return s;
            }
            return WinForms.Screen.PrimaryScreen;
        }

        /// <summary>Scale factor (1.0 = 100%, 1.5 = 150%) of a monitor.</summary>
        public static double Scale(WinForms.Screen s)
        {
            try
            {
                var c = new POINT { X = s.Bounds.Left + s.Bounds.Width / 2, Y = s.Bounds.Top + s.Bounds.Height / 2 };
                IntPtr mon = MonitorFromPoint(c, 2);
                if (GetDpiForMonitor(mon, 0, out uint dx, out _) == 0 && dx > 0) return dx / 96.0;
            }
            catch { }
            return 1.0;
        }

        /// <summary>Moves a window so its top-left corner is at (x, y) in screen pixels.</summary>
        public static void MoveTo(IntPtr hwnd, int x, int y) =>
            SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);

        /// <summary>The window's size in screen pixels.</summary>
        public static (int w, int h) SizeOf(IntPtr hwnd) =>
            GetWindowRect(hwnd, out var r) ? (r.Right - r.Left, r.Bottom - r.Top) : (0, 0);

        /// <summary>The window's full rectangle and the part you can actually see (without the invisible frame
        /// Windows keeps around some windows), in screen pixels.</summary>
        public static bool Rects(IntPtr hwnd, out System.Drawing.Rectangle win, out System.Drawing.Rectangle vis)
        {
            win = vis = System.Drawing.Rectangle.Empty;
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return false;
            win = System.Drawing.Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            vis = win;
            try
            {
                if (DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out var v, Marshal.SizeOf<RECT>()) == 0
                    && v.Right > v.Left && v.Bottom > v.Top && v.Left >= r.Left && v.Top >= r.Top && v.Right <= r.Right && v.Bottom <= r.Bottom)
                    vis = System.Drawing.Rectangle.FromLTRB(v.Left, v.Top, v.Right, v.Bottom);
            }
            catch { }
            return true;
        }

        /// <summary>Moves a window so its visible part starts at (x, y).</summary>
        public static void MoveVisibleTo(IntPtr hwnd, int x, int y)
        {
            if (!Rects(hwnd, out var win, out var vis)) return;
            int nx = x - (vis.Left - win.Left), ny = y - (vis.Top - win.Top);
            if (nx != win.Left || ny != win.Top) MoveTo(hwnd, nx, ny);
        }

        /// <summary>Puts a floating panel back where it was saved, holding on to its anchored corner so a panel in a
        /// right or bottom corner stays flush with that edge whatever its size. Uses the whole monitor, so the
        /// corners themselves are reachable (not just the area above the taskbar).</summary>
        public static void PlaceAnchored(IntPtr hwnd, Models.PanelLayout l)
        {
            if (!Rects(hwnd, out _, out var vis)) return;
            int w = vis.Width, h = vis.Height;
            int ax = l.AnchorRight ? l.PxRight - 1 : l.PxLeft, ay = l.AnchorBottom ? l.PxBottom - 1 : l.PxTop;
            var mon = WinForms.Screen.FromPoint(new System.Drawing.Point(ax, ay)).Bounds;
            int x = l.AnchorRight ? l.PxRight - w : l.PxLeft;
            int y = l.AnchorBottom ? l.PxBottom - h : l.PxTop;
            x = Math.Clamp(x, mon.Left, Math.Max(mon.Left, mon.Right - w));
            y = Math.Clamp(y, mon.Top, Math.Max(mon.Top, mon.Bottom - h));
            MoveVisibleTo(hwnd, x, y);
        }

        /// <summary>Saves where a floating panel is. With snap, an edge that ends up close to a monitor edge (or to
        /// the taskbar's edge) is pulled flush against it, so dragging into a corner lands exactly in the corner.</summary>
        public static void RecordPanel(IntPtr hwnd, Models.PanelLayout l, bool snap)
        {
            if (!Rects(hwnd, out _, out var vis)) return;
            var scr = WinForms.Screen.FromRectangle(vis);
            var b = scr.Bounds; var wa = scr.WorkingArea;
            int x = vis.Left, y = vis.Top, w = vis.Width, h = vis.Height;
            if (snap)
            {
                int reach = (int)Math.Round(18 * Scale(scr));
                int Best(int pos, int size, int[] lows, int[] highs)
                {
                    int best = pos, bestD = reach + 1;
                    foreach (var e in lows) { int d = Math.Abs(pos - e); if (d < bestD) { bestD = d; best = e; } }
                    foreach (var e in highs) { int d = Math.Abs(pos + size - e); if (d < bestD) { bestD = d; best = e - size; } }
                    return best;
                }
                x = Best(x, w, new[] { b.Left, wa.Left }, new[] { b.Right, wa.Right });
                y = Best(y, h, new[] { b.Top, wa.Top }, new[] { b.Bottom, wa.Bottom });
            }
            x = Math.Clamp(x, b.Left, Math.Max(b.Left, b.Right - w));
            y = Math.Clamp(y, b.Top, Math.Max(b.Top, b.Bottom - h));
            if (x != vis.Left || y != vis.Top) MoveVisibleTo(hwnd, x, y);
            l.PxLeft = x; l.PxTop = y; l.PxRight = x + w; l.PxBottom = y + h;
            l.AnchorRight = x + w / 2 > b.Left + b.Width / 2;
            l.AnchorBottom = y + h / 2 > b.Top + b.Height / 2;
            l.HasPx = true;
        }

        /// <summary>If a window ended up off every screen (a monitor was unplugged, or it sat in a gap between
        /// monitors of different sizes), pulls it fully onto the nearest monitor's usable area.</summary>
        public static void KeepOnScreen(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return;
            var near = WinForms.Screen.FromHandle(hwnd).WorkingArea;
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            int x = Math.Clamp(r.Left, near.Left, Math.Max(near.Left, near.Right - w));
            int y = Math.Clamp(r.Top, near.Top, Math.Max(near.Top, near.Bottom - h));
            if (x != r.Left || y != r.Top) MoveTo(hwnd, x, y);
        }
    }
}
