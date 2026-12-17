using System;
using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;

namespace SpectraDock.Services
{
    public static class StartupService
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string TaskName = "NexusDockSensors";

        public static void SetStartWithWindows(bool on)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                if (on) key.SetValue("NexusDock", "\"" + Environment.ProcessPath + "\"");
                else key.DeleteValue("NexusDock", false);
            }
            catch (Exception ex) { Log.Error("Start with Windows", ex); }
        }

        /// <summary>True when SpectraDock is in Windows' startup list. If the entry points at a copy that no longer
        /// exists (moved or reinstalled), it's pointed at this one.</summary>
        public static bool StartsWithWindows()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
                if (key?.GetValue("NexusDock") is not string v) return false;
                string path = v.Trim().Trim('"');
                if (!System.IO.File.Exists(path)) key.SetValue("NexusDock", "\"" + Environment.ProcessPath + "\"");
                return true;
            }
            catch { return false; }
        }

        /// <summary>The program the sign-in task for the temperature helper starts (null if there's no task).</summary>
        public static string SensorTaskTarget()
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo("schtasks.exe", $"/query /tn \"{TaskName}\" /xml")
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
        public static bool SensorTaskIsOurs()
        {
            var t = SensorTaskTarget();
            return t != null && string.Equals(System.IO.Path.GetFullPath(t), System.IO.Path.GetFullPath(Environment.ProcessPath), StringComparison.OrdinalIgnoreCase);
        }

        public static bool SensorTaskExists()
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo("schtasks.exe", $"/query /tn \"{TaskName}\"")
                { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
                p.WaitForExit(5000);
                return p.ExitCode == 0;
            }
            catch { return false; }
        }

        /// <summary>Asks for admin once, then creates a task that starts the sensor helper without UAC prompts.</summary>
        public static bool RequestSensorTask()
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--install-task")
                { UseShellExecute = true, Verb = "runas" });
                p.WaitForExit(20000);
                return p.ExitCode == 0;
            }
            catch (Win32Exception) { return false; }
            catch (Exception ex) { Log.Error("Request sensor task", ex); return false; }
        }

        /// <summary>Runs elevated (SpectraDock.exe --install-task).</summary>
        public static int InstallSensorTask()
        {
            try
            {
                string exe = Environment.ProcessPath;
                string args = $"/create /f /tn \"{TaskName}\" /tr \"\\\"{exe}\\\" --sensors\" /sc onlogon /rl highest /it";
                var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
                { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
                string err = p.StandardError.ReadToEnd();
                p.WaitForExit(10000);
                if (p.ExitCode != 0) Log.Error("schtasks create failed: " + err);
                return p.ExitCode;
            }
            catch (Exception ex) { Log.Error("Install sensor task", ex); return 1; }
        }

        public static void RemoveSensorTask()
        {
            try
            {
                Process.Start(new ProcessStartInfo("schtasks.exe", $"/delete /f /tn \"{TaskName}\"")
                { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            }
            catch { }
        }
    }
}
