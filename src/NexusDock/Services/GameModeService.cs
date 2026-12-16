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
        { "explorer", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "LockApp", "TextInputHost", "NexusDock", "SpectraDock" };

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
                if (Active) Leave("game mode was switched off");
            }
        }

        /// <summary>The game's process id while game mode is on.</summary>
        private int _activePid;

        /// <summary>Raised every check while game mode is on (used to keep the overlay above the game).</summary>
        public event Action Tick;

        private enum Front { Fullscreen, Normal, Neutral }

        // Windows' own pop-ups that briefly take the front: they shouldn't end game mode.
        private static readonly HashSet<string> NeutralClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "XamlExplorerHostIslandWindow", "MultitaskingViewFrame", "TaskSwitcherWnd", "ForegroundStaging", "Shell_TrayWnd",
          "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland" };

        private void Check()
        {
            if (Active && !ProcessAlive(_activePid)) { Leave("the game closed"); return; }
            var front = Classify(out string proc, out int pid, out string why);

            if (Active)
            {
                // Any window of the game itself, or a passing system pop-up, keeps game mode on.
                if (pid == _activePid || front == Front.Neutral) { _normalStreak = 0; Tick?.Invoke(); return; }
                if (front == Front.Fullscreen) { _normalStreak = 0; ActiveProcess = proc; _activePid = pid; Tick?.Invoke(); return; }
                if (++_normalStreak >= 2) Leave(why);
                else Tick?.Invoke();
                return;
            }

            if (front == Front.Fullscreen) _fullscreenStreak++;
            else if (front == Front.Normal) _fullscreenStreak = 0;
            if (_fullscreenStreak >= 2)
            {
                Active = true;
                ActiveProcess = proc;
                _activePid = pid;
                _normalStreak = 0;
                Log.Info("Game mode on: " + proc);
                Entered?.Invoke();
            }
        }

        private void Leave(string why)
        {
            Active = false;
            _fullscreenStreak = _normalStreak = 0;
            Log.Info("Game mode off: " + why);
            Exited?.Invoke();
        }

        private static bool ProcessAlive(int pid)
        {
            if (pid == 0) return true;
            try { using var p = Process.GetProcessById(pid); return !p.HasExited; } catch { return false; }
        }

        private Front Classify(out string processName, out int pid, out string why)
        {
            processName = null; pid = 0; why = "";
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero) return Front.Neutral;
            foreach (var own in _ownWindows()) if (own == fg) return Front.Neutral;   // the dock, its panels, the overlay
            string cls = Native.ClassOf(fg);
            if (NeutralClasses.Contains(cls)) return Front.Neutral;
            Native.GetWindowThreadProcessId(fg, out uint upid);
            pid = (int)upid;
            try { using var p = Process.GetProcessById(pid); processName = p.ProcessName; } catch { }

            if (fg == Native.GetShellWindow() || fg == Native.GetDesktopWindow() || cls == "Progman" || cls == "WorkerW")
            { why = "the desktop is in front"; return Front.Normal; }
            if (!Native.GetWindowRect(fg, out var r)) return Front.Neutral;
            var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
            if (!Native.GetMonitorInfo(Native.MonitorFromWindow(fg, Native.MONITOR_DEFAULTTONEAREST), ref mi)) return Front.Neutral;
            var m = mi.rcMonitor;
            if (r.Left > m.Left || r.Top > m.Top || r.Right < m.Right || r.Bottom < m.Bottom)
            {
                why = $"{processName ?? "?"} ({cls}) in front, not full screen ({r.Right - r.Left}x{r.Bottom - r.Top} on a {m.Right - m.Left}x{m.Bottom - m.Top} screen)";
                return Front.Normal;
            }
            if (processName == null || Ignore.Contains(processName)) { why = $"{processName ?? "?"} in front"; return processName == "explorer" ? Front.Neutral : Front.Normal; }
            return Front.Fullscreen;
        }
    }
}
