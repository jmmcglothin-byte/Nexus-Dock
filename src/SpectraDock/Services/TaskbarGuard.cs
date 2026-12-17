using System;
using System.Diagnostics;
using System.Threading;

namespace SpectraDock.Services
{
    /// <summary>
    /// Waits, without elevation, for the dock to end and puts the taskbar back if it crashed while the taskbar was
    /// hidden. Started only when the dock changes the taskbar. The temperature helper used to do this, but a
    /// service can't reach the user's taskbar.
    /// </summary>
    internal static class TaskbarGuard
    {
        public const string MutexName = @"Local\SpectraDock_TaskbarGuard";
        private static bool _started;

        public static void Start()
        {
            if (_started) return;
            _started = true;
            try
            {
                using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--taskbar-guard " + Environment.ProcessId)
                { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory });
            }
            catch (Exception ex) { Log.Error("Taskbar guard", ex); }
        }

        public static int Run(string[] args)
        {
            if (args.Length != 2 || !int.TryParse(args[1], out int pid)) return 2;
            using var marker = new Mutex(false, MutexName);
            try { using var dock = Process.GetProcessById(pid); dock.WaitForExit(); }
            catch (ArgumentException) { /* already gone */ }
            catch (Exception ex) { Log.Error("Taskbar guard", ex); return 1; }
            if (!TaskbarService.RestorePending) return 0;
            Thread.Sleep(2000); // a restarted dock restores it by itself
            if (!SensorHost.DockIsRunning()) TaskbarService.RestoreFromLockFile();
            return 0;
        }
    }
}
