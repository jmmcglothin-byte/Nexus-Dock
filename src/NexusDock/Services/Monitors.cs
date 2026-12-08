using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using WinForms = System.Windows.Forms;

namespace NexusDock.Services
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
