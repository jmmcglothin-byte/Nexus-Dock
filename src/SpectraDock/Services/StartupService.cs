using System;
using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;

namespace SpectraDock.Services
{
    public static class StartupService
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string TaskName = "NexusDockSensors";   // from before the helper became a service
        private const string Entry = "SpectraDock", OldEntry = "NexusDock";
        private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

        private static string SchTasks => System.IO.Path.Combine(Environment.SystemDirectory, "schtasks.exe");

        public static void SetStartWithWindows(bool on)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                key.DeleteValue(OldEntry, false);
                if (on) key.SetValue(Entry, "\"" + Environment.ProcessPath + "\"");
                else key.DeleteValue(Entry, false);
            }
            catch (Exception ex) { Log.Error("Start with Windows", ex); }
        }

        /// <summary>Renames the startup entry from before the app was renamed, keeping an on/off choice made in
        /// Task Manager.</summary>
        public static void MigrateStartupEntry()
        {
            try
            {
                using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
                if (approved?.GetValue(OldEntry) is byte[] choice)
                {
                    if (approved.GetValue(Entry) == null) approved.SetValue(Entry, choice, RegistryValueKind.Binary);
                    approved.DeleteValue(OldEntry, false);
                }
                using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
                if (run?.GetValue(OldEntry) is not string command) return;
                if (run.GetValue(Entry) == null) run.SetValue(Entry, command);
                run.DeleteValue(OldEntry, false);
                Log.Info("Startup entry renamed to SpectraDock");
            }
            catch (Exception ex) { Log.Error("Startup entry rename", ex); }
        }

        /// <summary>True when SpectraDock is in Windows' startup list. If the entry points at a copy that no longer
        /// exists (moved or reinstalled), it's pointed at this one.</summary>
        public static bool StartsWithWindows()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
                if (key?.GetValue(Entry) is not string v) return false;
                string path = v.Trim().Trim('"');
                if (!System.IO.File.Exists(path)) key.SetValue(Entry, "\"" + Environment.ProcessPath + "\"");
                return true;
            }
            catch { return false; }
        }

        /// <summary>The program the sign-in task for the temperature helper starts (null if there's no task).</summary>
        public static string OldSensorTaskTarget()
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo(SchTasks, $"/query /tn \"{TaskName}\" /xml")
                { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
                string xml = p.StandardOutput.ReadToEnd();
                p.WaitForExit(5000);
                if (p.ExitCode != 0) return null;
                var m = System.Text.RegularExpressions.Regex.Match(xml, "<Command>(.*?)</Command>", System.Text.RegularExpressions.RegexOptions.Singleline);
                return m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim().Trim('"') : null;
            }
            catch { return null; }
        }

        /// <summary>True when the sign-in task exists and starts this copy of SpectraDock.</summary>
        public static bool OldSensorTaskIsOurs()
        {
            var t = OldSensorTaskTarget();
            return t != null && string.Equals(System.IO.Path.GetFullPath(t), System.IO.Path.GetFullPath(Environment.ProcessPath), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>True when the sign-in task from an older version is still there.</summary>
        public static bool OldSensorTaskExists()
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo(SchTasks, $"/query /tn \"{TaskName}\"")
                { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
                p.WaitForExit(5000);
                return p.ExitCode == 0;
            }
            catch { return false; }
        }
    }
}
