using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using SpectraDock.Interop;

namespace SpectraDock.Services
{
    /// <summary>
    /// Auto-hide and "keep hidden" for the Windows taskbar. The original state is written to a lock
    /// file before anything changes, so the dock, a restart of the dock, or TaskbarGuard can
    /// always put the taskbar back if the dock quits or crashes.
    /// </summary>
    public sealed class TaskbarService
    {
        private static string LockFile => Path.Combine(Log.Folder, "taskbar.lock");

        private readonly DispatcherTimer _timer;
        private bool _autoHide, _keepHidden;
        private DateTime _peekUntil = DateTime.MinValue;

        public TaskbarService()
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _timer.Tick += (s, e) => Enforce();
        }

        public static bool RestorePending => File.Exists(LockFile);

        public bool IsPeeking => DateTime.Now < _peekUntil;

        public void Apply(bool autoHide, bool keepHidden)
        {
            keepHidden = keepHidden && autoHide; // keep-hidden only makes sense on top of auto-hide
            try
            {
                if ((autoHide || keepHidden) && !File.Exists(LockFile))
                    File.WriteAllText(LockFile, GetState().ToString());

                if (autoHide || keepHidden) TaskbarGuard.Start();

                _autoHide = autoHide;
                _keepHidden = keepHidden;

                if (!autoHide && !keepHidden)
                {
                    Restore();
                    return;
                }

                SetAutoHide(true);
                if (keepHidden) { _timer.Start(); Enforce(); }
                else { _timer.Stop(); ShowAll(); }
            }
            catch (Exception ex) { Log.Error("Taskbar apply", ex); }
        }

        /// <summary>Shows the taskbar until the cursor has been away from it for a moment.</summary>
        public void Peek()
        {
            if (!_keepHidden) return;
            _peekUntil = DateTime.Now.AddSeconds(4);
            ShowAll();
        }

        private void Enforce()
        {
            if (!_keepHidden) return;
            if (StartMenuOrSearchOpen() || CursorOverTaskbar() && IsPeeking)
                _peekUntil = DateTime.Now.AddSeconds(1.5);

            if (IsPeeking) ShowAll();
            else HideAll();
        }

        public void Restore()
        {
            _timer.Stop();
            _keepHidden = false;
            _autoHide = false;
            RestoreFromLockFile();
        }

        public static void RestoreFromLockFile()
        {
            try
            {
                if (!File.Exists(LockFile)) return;
                int original = 0;
                int.TryParse(File.ReadAllText(LockFile).Trim(), out original);
                ShowAll();
                SetAutoHide((original & Native.ABS_AUTOHIDE) != 0);
                File.Delete(LockFile);
                Log.Info("Taskbar restored to its original state");
            }
            catch (Exception ex) { Log.Error("Taskbar restore", ex); }
        }

        // ---------- Win32 helpers ----------

        private static IEnumerable<IntPtr> TrayWindows()
        {
            IntPtr main = Native.FindWindow("Shell_TrayWnd", null);
            if (main != IntPtr.Zero) yield return main;
            IntPtr prev = IntPtr.Zero;
            while (true)
            {
                prev = Native.FindWindowEx(IntPtr.Zero, prev, "Shell_SecondaryTrayWnd", null);
                if (prev == IntPtr.Zero) yield break;
                yield return prev;
            }
        }

        private static void ShowAll()
        {
            foreach (var h in TrayWindows())
                if (!Native.IsWindowVisible(h)) Native.ShowWindow(h, Native.SW_SHOWNA);
        }

        private static void HideAll()
        {
            foreach (var h in TrayWindows())
                if (Native.IsWindowVisible(h)) Native.ShowWindow(h, Native.SW_HIDE);
        }

        private static int GetState()
        {
            var abd = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>() };
            return (int)Native.SHAppBarMessage(Native.ABM_GETSTATE, ref abd);
        }

        private static void SetAutoHide(bool on)
        {
            var abd = new Native.APPBARDATA
            {
                cbSize = Marshal.SizeOf<Native.APPBARDATA>(),
                hWnd = Native.FindWindow("Shell_TrayWnd", null),
                lParam = (IntPtr)(on ? Native.ABS_AUTOHIDE : Native.ABS_ALWAYSONTOP)
            };
            Native.SHAppBarMessage(Native.ABM_SETSTATE, ref abd);
        }

        private static bool CursorOverTaskbar()
        {
            if (!Native.GetCursorPos(out var p)) return false;
            foreach (var h in TrayWindows())
            {
                if (Native.GetWindowRect(h, out var r) && p.X >= r.Left && p.X <= r.Right && p.Y >= r.Top - 2 && p.Y <= r.Bottom)
                    return true;
            }
            return false;
        }

        private static readonly HashSet<string> ShellPopups = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "StartMenuExperienceHost", "SearchHost", "SearchApp", "ShellExperienceHost", "ShellHost" };

        private static bool StartMenuOrSearchOpen()
        {
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            string cls = Native.ClassOf(fg);
            if (cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd" || cls == "TopLevelWindowForOverflowXamlIsland") return true;
            Native.GetWindowThreadProcessId(fg, out uint pid);
            try
            {
                using var p = Process.GetProcessById((int)pid);
                return ShellPopups.Contains(p.ProcessName);
            }
            catch { return false; }
        }
    }
}
