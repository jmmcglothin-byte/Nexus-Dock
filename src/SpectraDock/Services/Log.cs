using System;
using System.Linq;
using System.IO;

namespace SpectraDock.Services
{
    public static class Log
    {
        /// <summary>Once per run: which big native pieces are loaded (graphics driver, WinRT, etc.) and how many
        /// windows exist, so memory can be traced to a cause instead of guessed.</summary>
        public static void LogMemoryBreakdown()
        {
            try
            {
                using var me = System.Diagnostics.Process.GetCurrentProcess();
                var mods = me.Modules.Cast<System.Diagnostics.ProcessModule>()
                    .Select(m => (name: m.ModuleName, mb: m.ModuleMemorySize / 1048576.0))
                    .OrderByDescending(m => m.mb).Take(12)
                    .Select(m => $"{m.name} {m.mb:0.#}");
                int windows = System.Windows.Application.Current?.Windows.Count ?? 0;
                Info($"Memory breakdown: {me.Modules.Count} modules, {windows} windows, {me.Threads.Count} threads, " +
                     $"render tier {System.Windows.Media.RenderCapability.Tier >> 16}; largest modules (MB): {string.Join(", ", mods)}");
            }
            catch (Exception ex) { Error("Memory breakdown", ex); }
        }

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
                if (System.Text.RegularExpressions.Regex.IsMatch(v, @"^\d+\.\d+\.\d+-alpha\.\d+$"))
                    return "Version " + v;
                // New style "40.1-build.41"; old style "build-39".
                var m = System.Text.RegularExpressions.Regex.Match(v, @"^(?:(?<ver>[\d.]+(?:-test)?)-)?build[.-](?<n>\d+)$");
                if (!m.Success) return "dev build";
                BuildNumber = int.Parse(m.Groups["n"].Value);
                Version = m.Groups["ver"].Success ? m.Groups["ver"].Value : "";
                return Version.Length > 0 ? "Version " + Version : "Build " + BuildNumber;
            }
            catch { return "dev build"; }
        }

        private static readonly object Gate = new object();
        private static bool _moved;

        private static void CopyAll(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var f in Directory.GetFiles(from)) { string t = Path.Combine(to, Path.GetFileName(f)); if (!File.Exists(t)) File.Copy(f, t); }
            foreach (var d in Directory.GetDirectories(from)) CopyAll(d, Path.Combine(to, Path.GetFileName(d)));
        }

        private static string _fixedFolder;
        /// <summary>The service has no user profile of its own to log to.</summary>
        public static void UseFolder(string path) => _fixedFolder = path;

        public static string Folder
        {
            get
            {
                if (_fixedFolder != null) return _fixedFolder;
                string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string dir = Path.Combine(root, "SpectraDock");
                if (!_moved)
                {
                    _moved = true;
                    // Renamed from Nexus Dock: bring the settings, lists, icons and log along the first time.
                    string old = Path.Combine(root, "NexusDock");
                    try { if (!Directory.Exists(dir) && Directory.Exists(old)) Directory.Move(old, dir); }
                    catch
                    {
                        try { CopyAll(old, dir); } catch { }
                    }
                }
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
