using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using NexusDock.Interop;

namespace NexusDock.Services
{
    public class RunningApp
    {
        public uint ProcessId { get; set; }
        public string ExePath { get; set; }
        public string Name { get; set; }
        public bool HasWindow { get; set; }
        public string ProcessName { get; set; }
    }

    /// <summary>
    /// Apps that are running right now, including ones hiding in the system tray. Windows doesn't let other apps
    /// show the real tray icons, so this lists the running programs themselves (one entry per app).
    /// </summary>
    public static class RunningAppsService
    {
        private static readonly string[] SkipWords =
        {
            "helper", "crash", "update", "updater", "service", "host", "agent", "broker", "webview", "renderer",
            "gpu-process", "elevat", "installer", "setup", "launcherhelper", "overlay", "telemetry", "watchdog",
            "notifier", "daemon", "bootstrap", "reporter"
        };

        private static readonly HashSet<string> SkipNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "NexusDock", "SpectraDock", "SignalRgb", "SignalRgbLauncher", "conhost", "dwm", "ctfmon", "sihost", "fontdrvhost",
            "TextInputHost", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "RuntimeBroker",
            "SecurityHealthSystray", "smartscreen", "msedgewebview2", "Widgets", "WidgetService", "PhoneExperienceHost",
            "CrossDeviceResume", "LockApp", "SystemSettings", "ApplicationFrameHost", "explorer"
        };

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetApplicationUserModelId(IntPtr process, ref uint length, System.Text.StringBuilder id);

        // Pin the packaged app identity so updates can change its executable path.
        public static string PinPath(RunningApp app)
        {
            if (!string.Equals(Native.GetProcessPath(app.ProcessId), app.ExePath, StringComparison.OrdinalIgnoreCase))
                return app.ExePath;
            var handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, app.ProcessId);
            if (handle == IntPtr.Zero) return app.ExePath;
            try
            {
                var id = new System.Text.StringBuilder(256);
                uint length = (uint)id.Capacity;
                if (GetApplicationUserModelId(handle, ref length, id) == 0 && id.ToString().Contains('!'))
                    return Targets.StorePath(id.ToString());
            }
            finally { Native.CloseHandle(handle); }
            return app.ExePath;
        }

        public static List<RunningApp> List()
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            int session = Process.GetCurrentProcess().SessionId;

            var withWindow = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pidPath = new Dictionary<uint, string>();
            Native.EnumWindows((h, l) =>
            {
                if (!Native.IsWindowVisible(h) || Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero) return true;
                if (Native.GetWindowTextLength(h) == 0) return true;
                if ((Native.GetWindowLong(h, Native.GWL_EXSTYLE) & Native.WS_EX_TOOLWINDOW) != 0) return true;
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (!pidPath.TryGetValue(pid, out string p)) pidPath[pid] = p = Native.GetProcessPath(pid);
                if (p != null) withWindow.Add(p);
                return true;
            }, IntPtr.Zero);

            var apps = new Dictionary<string, RunningApp>(StringComparer.OrdinalIgnoreCase);
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    if (proc.SessionId != session || SkipNames.Contains(proc.ProcessName)) continue;
                    string path = Native.GetProcessPath((uint)proc.Id);
                    if (string.IsNullOrEmpty(path) || apps.ContainsKey(path)) continue;
                    if (path.StartsWith(windows, StringComparison.OrdinalIgnoreCase)) continue;
                    bool hasWindow = withWindow.Contains(path);
                    string lower = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
                    // Windowless processes are only kept when they look like a real app, not a background helper.
                    if (!hasWindow && SkipWords.Any(w => lower.Contains(w))) continue;
                    apps[path] = new RunningApp
                    {
                        ProcessId = (uint)proc.Id,
                        ExePath = path,
                        Name = AppCatalog.DisplayName(path),
                        HasWindow = hasWindow,
                        ProcessName = proc.ProcessName
                    };
                }
                catch { }
                finally { proc.Dispose(); }
            }

            // Browsers and Electron apps run many same-named exes in subfolders; keep one per product name.
            return apps.Values
                .GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderByDescending(a => a.HasWindow).First())
                .Where(a => a.HasWindow || LooksLikeTrayApp(a.ExePath))
                .OrderByDescending(a => a.HasWindow).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        // Tray apps are normally installed programs (Program Files or the user's AppData), not loose tools.
        private static bool LooksLikeTrayApp(string path)
        {
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return new[] { pf, pf86, local, roaming }.Any(r => !string.IsNullOrEmpty(r) && path.StartsWith(r, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Brings the app's window forward, or re-runs it (tray apps show their window when started again).</summary>
        public static void Open(RunningApp app)
        {
            if (AppCatalog.FocusExisting(app.ExePath)) return;
            AppCatalog.Launch(app.ExePath);
        }

        public static int Close(RunningApp app)
        {
            int n = 0;
            foreach (var p in Process.GetProcessesByName(app.ProcessName))
            {
                try
                {
                    if (!string.Equals(Native.GetProcessPath((uint)p.Id), app.ExePath, StringComparison.OrdinalIgnoreCase)) continue;
                    if (p.MainWindowHandle != IntPtr.Zero && p.CloseMainWindow() && p.WaitForExit(3000)) { n++; continue; }
                    p.Kill(true);
                    n++;
                }
                catch { }
                finally { p.Dispose(); }
            }
            return n;
        }
    }

    /// <summary>Start menu, Task Manager and power actions.</summary>
    public static class SystemActions
    {
        [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] private static extern bool LockWorkStation();
        [DllImport("powrprof.dll", SetLastError = true)] private static extern bool SetSuspendState(bool hibernate, bool force, bool disableWake);

        public static void OpenStartMenu()
        {
            const byte VK_LWIN = 0x5B;
            const uint KEYUP = 0x0002;
            keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
            keybd_event(VK_LWIN, 0, KEYUP, UIntPtr.Zero);
        }

        public static void OpenTaskManager()
        {
            try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("Task Manager", ex); }
        }

        public static void Shutdown() => Run("shutdown.exe", "/s /t 0");
        public static void Restart() => Run("shutdown.exe", "/r /t 0");
        public static void SignOut() => Run("shutdown.exe", "/l");
        public static void Lock() => LockWorkStation();
        public static void Sleep() => SetSuspendState(false, false, false);

        private static void Run(string exe, string args)
        {
            try { Process.Start(new ProcessStartInfo(exe, args) { CreateNoWindow = true, UseShellExecute = false }); }
            catch (Exception ex) { Log.Error("Power action " + args, ex); }
        }
    }
}
