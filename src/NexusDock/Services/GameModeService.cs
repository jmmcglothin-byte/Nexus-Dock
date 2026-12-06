using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using NexusDock.Interop;

namespace NexusDock.Services
{
    /// <summary>Detects a full-screen app in the foreground (games, full-screen video) and raises enter/exit events.</summary>
    public sealed class GameModeService
    {
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly Func<IntPtr[]> _ownWindows;
        private int _fullscreenStreak, _normalStreak;

        public event Action Entered;
        public event Action Exited;
        public bool Active { get; private set; }
        public string ActiveProcess { get; private set; }

        private static readonly HashSet<string> Ignore = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "explorer", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "LockApp", "TextInputHost", "NexusDock" };

        public GameModeService(Func<IntPtr[]> ownWindows)
        {
            _ownWindows = ownWindows;
            _timer.Tick += (s, e) => Check();
        }

        public void SetEnabled(bool on)
        {
            if (on) _timer.Start();
            else
            {
                _timer.Stop();
                if (Active) { Active = false; Exited?.Invoke(); }
            }
        }

        private void Check()
        {
            bool full = IsForegroundFullscreen(out string proc);
            if (full) { _fullscreenStreak++; _normalStreak = 0; }
            else { _normalStreak++; _fullscreenStreak = 0; }

            if (!Active && _fullscreenStreak >= 2)
            {
                Active = true;
                ActiveProcess = proc;
                Log.Info("Game mode on: " + proc);
                Entered?.Invoke();
            }
            else if (Active && _normalStreak >= 2)
            {
                Active = false;
                Log.Info("Game mode off");
                Exited?.Invoke();
            }
        }

        private bool IsForegroundFullscreen(out string processName)
        {
            processName = null;
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == Native.GetShellWindow() || fg == Native.GetDesktopWindow()) return false;
            foreach (var own in _ownWindows()) if (own == fg) return false;

            string cls = Native.ClassOf(fg);
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd") return false;

            if (!Native.GetWindowRect(fg, out var r)) return false;
            var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
            if (!Native.GetMonitorInfo(Native.MonitorFromWindow(fg, Native.MONITOR_DEFAULTTONEAREST), ref mi)) return false;
            var m = mi.rcMonitor;
            if (r.Left > m.Left || r.Top > m.Top || r.Right < m.Right || r.Bottom < m.Bottom) return false;

            Native.GetWindowThreadProcessId(fg, out uint pid);
            try
            {
                using var p = Process.GetProcessById((int)pid);
                processName = p.ProcessName;
                return !Ignore.Contains(processName);
            }
            catch { return false; }
        }
    }
}
