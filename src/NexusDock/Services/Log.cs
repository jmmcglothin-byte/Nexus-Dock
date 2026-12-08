using System;
using System.IO;

namespace NexusDock.Services
{
    public static class Log
    {
        /// <summary>"Dock 74 MB · sensor helper 38 MB" (private memory, the figure Task Manager's Memory column shows).</summary>
        public static string MemoryLine()
        {
            static string Mb(long b) => (b / 1048576.0).ToString("0") + " MB";
            try
            {
                using var me = System.Diagnostics.Process.GetCurrentProcess();
                string line = "Dock " + Mb(me.PrivateMemorySize64) + " (.NET heap " + Mb(GC.GetGCMemoryInfo().HeapSizeBytes) + ")";
                foreach (var p in System.Diagnostics.Process.GetProcessesByName(me.ProcessName))
                {
                    using (p)
                    {
                        if (p.Id == me.Id) continue;
                        try { line += " · sensor helper " + Mb(p.PrivateMemorySize64); }
                        catch { line += " · sensor helper running"; } // it runs as admin, which can hide its numbers
                    }
                }
                return line;
            }
            catch { return "unknown"; }
        }

        /// <summary>The version you'd say out loud ("40.1"), or "" for a local test build.</summary>
        public static string Version { get; private set; } = "";
        /// <summary>The ever-increasing build counter from GitHub, used to tell which release is newer. 0 for local builds.</summary>
        public static int BuildNumber { get; private set; }
        /// <summary>"Version 40.1" for display.</summary>
        public static readonly string BuildLabel = ReadBuild();

        private static string ReadBuild()
        {
            try
            {
                var attr = (System.Reflection.AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(
                    typeof(Log).Assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute));
                string v = attr?.InformationalVersion?.Split('+')[0] ?? "";
                // New style "40.1-build.41"; old style "build-39".
                var m = System.Text.RegularExpressions.Regex.Match(v, @"^(?:(?<ver>[\d.]+)-)?build[.-](?<n>\d+)$");
                if (!m.Success) return "dev build";
                BuildNumber = int.Parse(m.Groups["n"].Value);
                Version = m.Groups["ver"].Success ? m.Groups["ver"].Value : "";
                return Version.Length > 0 ? "Version " + Version : "Build " + BuildNumber;
            }
            catch { return "dev build"; }
        }

        private static readonly object Gate = new object();

        public static string Folder
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NexusDock");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static void Info(string message) => Write("INFO", message);
        public static void Error(string message, Exception ex = null) => Write("ERROR", ex == null ? message : message + ": " + ex);

        private static void Write(string level, string message)
        {
            try
            {
                lock (Gate)
                {
                    string file = Path.Combine(Folder, "log.txt");
                    if (File.Exists(file) && new FileInfo(file).Length > 2_000_000)
                        File.Delete(file);
                    File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}");
                }
            }
            catch { /* logging must never crash the dock */ }
        }
    }
}
