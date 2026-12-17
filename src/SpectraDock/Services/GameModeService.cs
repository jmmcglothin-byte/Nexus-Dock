using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using SpectraDock.Interop;

namespace SpectraDock.Services
{
    /// <summary>Detects a full-screen app in the foreground (games, full-screen video) and raises enter/exit events.</summary>
    public sealed class GameModeService
    {
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly Func<IntPtr[]> _ownWindows;
        private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
        private delegate void WinEventProc(IntPtr hook, uint evt, IntPtr window, int obj, int child, uint thread, uint time);
        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, WinEventProc callback, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hook);
        private readonly WinEventProc _callback;
        private IntPtr _hook;
        private bool _queued;

        // Out-of-context foreground notifications arrive on the installing UI thread.
        // Re-read the actual foreground after Windows has finished dispatching the event.
        private void ForegroundChanged(IntPtr hook, uint evt, IntPtr window, int obj, int child, uint thread, uint time)
        {
            if (_queued || !_timer.IsEnabled || _dispatcher.HasShutdownStarted) return;
            _queued = true;
            _dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                _queued = false;
                Refresh();
            }));
        }

        public void Refresh()
        {
            if (_timer.IsEnabled) Check();
        }

        public void Stop()
        {
            _timer.Stop();
            if (_hook != IntPtr.Zero && UnhookWinEvent(_hook)) _hook = IntPtr.Zero;
        }

        public event Action Entered;
        public event Action Exited;
        public bool Active { get; private set; }
        public string ActiveProcess { get; private set; }

        private static readonly HashSet<string> Ignore = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "explorer", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "LockApp", "TextInputHost", "NexusDock", "SpectraDock" };

        public GameModeService(Func<IntPtr[]> ownWindows)
        {
            _ownWindows = ownWindows;
            _callback = ForegroundChanged;
            _timer.Tick += (s, e) => Check();
        }

        public void SetEnabled(bool on)
        {
            if (on)
            {
                if (_hook == IntPtr.Zero)
                    _hook = SetWinEventHook(3, 3, IntPtr.Zero, _callback, 0, 0, 2); // FOREGROUND, SKIPOWNPROCESS
                _timer.Interval = TimeSpan.FromMilliseconds(_hook == IntPtr.Zero ? 200 : 1000);
                _timer.Start();
                Refresh();
            }
            else
            {
                Stop();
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
            var front = Classify(out string proc, out int pid, out string why);
            if (front == Front.Neutral)
            {
                if (Active && !ProcessAlive(_activePid)) Leave("the game closed");
                else if (Active) Tick?.Invoke();
                return;
            }
            if (front == Front.Normal)
            {
                if (Active) Leave(why);
                return;
            }
            ActiveProcess = proc;
            _activePid = pid;
            if (Active) { Tick?.Invoke(); return; }
            Active = true;
            Entered?.Invoke();
            Log.Info("Game mode on: " + proc);
        }

        private void Leave(string why)
        {
            Active = false;
            ActiveProcess = null;
            _activePid = 0;
            Exited?.Invoke();
            Log.Info("Game mode off: " + why);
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


            if (fg == Native.GetShellWindow() || fg == Native.GetDesktopWindow() || cls == "Progman" || cls == "WorkerW")
            { why = "the desktop is in front"; return Front.Normal; }
            if (!Native.GetWindowRect(fg, out var r)) return Front.Neutral;
            var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
            if (!Native.GetMonitorInfo(Native.MonitorFromWindow(fg, Native.MONITOR_DEFAULTTONEAREST), ref mi)) return Front.Neutral;
            // A captioned maximized window can extend past all four monitor edges with auto-hide on.
            const int WS_CAPTION = 0x00C00000, WS_MAXIMIZE = 0x01000000;
            int style = Native.GetWindowLong(fg, -16);
            if ((style & (WS_CAPTION | WS_MAXIMIZE)) == (WS_CAPTION | WS_MAXIMIZE))
            { why = "maximized desktop window"; return Front.Normal; }
            var m = mi.rcMonitor;
            if (r.Left > m.Left || r.Top > m.Top || r.Right < m.Right || r.Bottom < m.Bottom)
            {
                why = $"{cls} in front, not full screen ({r.Right - r.Left}x{r.Bottom - r.Top} on a {m.Right - m.Left}x{m.Bottom - m.Top} screen)";
                return Front.Normal;
            }
            try { using var p = Process.GetProcessById(pid); processName = p.ProcessName; } catch { }
            if (processName == null || Ignore.Contains(processName)) { why = $"{processName ?? "?"} in front"; return Front.Normal; }
            return Front.Fullscreen;
        }
    }
}
