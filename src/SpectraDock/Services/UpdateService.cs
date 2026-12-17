using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SpectraDock.Services
{
    public class UpdateInfo
    {
        public int Build { get; set; }
        /// <summary>"40.2" from the release title "SpectraDock 40.2"; older releases give "build 39".</summary>
        public string Version { get; set; }
        public string Title { get; set; }
        public string Notes { get; set; }
        public string ExeUrl { get; set; }
        public long ExeSize { get; set; }
        public string PageUrl { get; set; }
    }

    /// <summary>
    /// Checks SpectraDock's GitHub releases for a newer build, downloads its SpectraDock.exe, swaps it in next to the
    /// running one and restarts. Windows lets a running exe be renamed (not overwritten), so the old one becomes
    /// NexusDock.old.exe and is deleted on the next start.
    /// </summary>
    public static class UpdateService
    {
        public const string Repo = "jmmcglothin-byte/SpectraDock";
        /// <summary>The name before the rename, used until GitHub has the new one (GitHub forwards old names after a rename).</summary>
        public const string OldRepo = "jmmcglothin-byte/Nexus-Dock";
        public const string ReleasesPage = "https://github.com/" + Repo + "/releases";
        /// <summary>"Buy me a coffee": the developer's PayPal.</summary>
        public const string CoffeeUrl = "https://www.paypal.com/ncp/payment/TES6S9YUFE3PW";
        public static void OpenCoffee()
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(CoffeeUrl) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("Open coffee link", ex); }
        }
        public const string AfterUpdateArg = "--after-update";

        private static readonly HttpClient Http = MakeClient();

        private static HttpClient MakeClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("SpectraDock-Updater");
            c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return c;
        }

        /// <summary>This copy's build number, or 0 for a local/dev build (which never offers updates).</summary>
        public static int CurrentBuild { get { _ = Log.BuildLabel; return Log.BuildNumber; } }

        /// <summary>The newest release if it's newer than this copy, otherwise null. Throws if GitHub can't be reached.</summary>
        public static async Task<UpdateInfo> CheckAsync()
        {
            // Read the recent releases and take the highest build number, rather than trusting GitHub's "latest" label.
            var resp = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases?per_page=15");
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                resp.Dispose();
                resp = await Http.GetAsync($"https://api.github.com/repos/{OldRepo}/releases?per_page=15");
            }
            using var _ = resp;
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                throw new InvalidOperationException("No public releases found. The SpectraDock repository on GitHub needs to be public for the updater to see it.");
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            JsonElement r = default;
            int build = 0;
            foreach (var rel in doc.RootElement.EnumerateArray())
            {
                if (rel.GetProperty("draft").GetBoolean() || rel.GetProperty("prerelease").GetBoolean()) continue;
                string tag = rel.GetProperty("tag_name").GetString() ?? "";
                if (tag.StartsWith("build-") && int.TryParse(tag.Substring(6), out int num) && num > build) { build = num; r = rel; }
            }
            if (build <= CurrentBuild || CurrentBuild == 0) return null;

            // SpectraDock.exe; releases made before the rename (and the copy kept for older versions) are NexusDock.exe.
            var assets = r.GetProperty("assets").EnumerateArray().ToList();
            var exe = assets.FirstOrDefault(a => string.Equals(a.GetProperty("name").GetString(), "SpectraDock.exe", StringComparison.OrdinalIgnoreCase));
            if (exe.ValueKind == JsonValueKind.Undefined)
                exe = assets.FirstOrDefault(a => string.Equals(a.GetProperty("name").GetString(), "NexusDock.exe", StringComparison.OrdinalIgnoreCase));
            if (exe.ValueKind == JsonValueKind.Undefined) return null;
            return new UpdateInfo
            {
                Build = build,
                Title = r.TryGetProperty("name", out var nm) ? nm.GetString() : $"build-{build}",
                Version = VersionFrom(r.TryGetProperty("name", out var vn) ? vn.GetString() : null) ?? $"build {build}",
                Notes = r.TryGetProperty("body", out var b) ? b.GetString() : "",
                ExeUrl = exe.GetProperty("browser_download_url").GetString(),
                ExeSize = exe.GetProperty("size").GetInt64(),
                PageUrl = r.TryGetProperty("html_url", out var h) ? h.GetString() : ReleasesPage
            };
        }

        /// <summary>"SpectraDock 40.3.0" or (before the rename) "Nexus Dock 40.2.3" -> the version number.</summary>
        private static string VersionFrom(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            foreach (var p in new[] { "SpectraDock ", "Nexus Dock " })
                if (name.StartsWith(p)) return name.Substring(p.Length);
            return null;
        }

        private static string UpdateDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SpectraDock", "update");

        /// <summary>Downloads the new exe and checks it's complete. Returns its path.</summary>
        public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double> progress, CancellationToken ct)
        {
            Directory.CreateDirectory(UpdateDir);
            string file = Path.Combine(UpdateDir, $"SpectraDock-build-{info.Build}.exe");
            using (var resp = await Http.GetAsync(info.ExeUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? info.ExeSize;
                using var src = await resp.Content.ReadAsStreamAsync(ct);
                using var dst = File.Create(file);
                var buf = new byte[1 << 16];
                long done = 0; int read;
                while ((read = await src.ReadAsync(buf, 0, buf.Length, ct)) > 0)
                {
                    await dst.WriteAsync(buf, 0, read, ct);
                    done += read;
                    if (total > 0) progress?.Report((double)done / total);
                }
            }
            var fi = new FileInfo(file);
            if (fi.Length != info.ExeSize) throw new IOException($"The download was incomplete ({fi.Length:N0} of {info.ExeSize:N0} bytes).");
            using (var fs = File.OpenRead(file))
                if (fs.ReadByte() != 'M' || fs.ReadByte() != 'Z') throw new IOException("The downloaded file isn't a Windows program.");
            return file;
        }

        /// <summary>Puts the new exe in place of this one and starts it. The caller then shuts the dock down.</summary>
        public static void InstallAndRestart(string newExe)
        {
            string current = Environment.ProcessPath;
            string dir = Path.GetDirectoryName(current);
            string old = Path.Combine(dir, Path.GetFileNameWithoutExtension(current) + ".old.exe");
            if (File.Exists(old)) File.Delete(old);          // left over from last time
            File.Move(current, old);                          // allowed while running
            try { File.Copy(newExe, current); }
            catch { File.Move(old, current); throw; }         // put things back if the copy fails
            try { File.Delete(newExe); } catch { }
            Log.Info($"Update installed; restarting into {current}");
            Process.Start(new ProcessStartInfo(current, $"{AfterUpdateArg} {Environment.ProcessId}") { UseShellExecute = false, WorkingDirectory = dir });
        }

        /// <summary>Runs at the start of the new copy: waits for the old dock and its sensor helper to close, then tidies up.</summary>
        public static void FinishUpdate(string[] args)
        {
            int i = Array.FindIndex(args, a => a.Equals(AfterUpdateArg, StringComparison.OrdinalIgnoreCase));
            if (i < 0) { DeleteOldCopy(); return; }
            if (i + 1 < args.Length && int.TryParse(args[i + 1], out int pid))
            {
                try { using var p = Process.GetProcessById(pid); p.WaitForExit(20000); } catch { /* already gone */ }
            }
            // The old sensor helper notices its exe was replaced and quits within a couple of seconds.
            var until = DateTime.Now.AddSeconds(12);
            while (DateTime.Now < until && HelperRunning()) Thread.Sleep(300);
            DeleteOldCopy();
            Log.Info("Updated to " + Log.BuildLabel);
        }

        private static bool HelperRunning()
        {
            try
            {
                if (Mutex.TryOpenExisting("Local\\NexusDock_SensorHelper", out Mutex m)) { m.Dispose(); return true; }
                return false;
            }
            catch (UnauthorizedAccessException) { return true; }
            catch { return false; }
        }

        private static void DeleteOldCopy()
        {
            try
            {
                string current = Environment.ProcessPath;
                string old = Path.Combine(Path.GetDirectoryName(current), Path.GetFileNameWithoutExtension(current) + ".old.exe");
                for (int tries = 0; tries < 10 && File.Exists(old); tries++)
                {
                    try { File.Delete(old); } catch { Thread.Sleep(500); }
                }
            }
            catch { }
        }

        // ---------- for the sensor helper ----------

        private static (long, DateTime) _exeStamp;

        /// <summary>Called once when the helper starts.</summary>
        public static void RememberExe()
        {
            try { var f = new FileInfo(Environment.ProcessPath); _exeStamp = (f.Length, f.LastWriteTimeUtc); } catch { }
        }

        /// <summary>True when the dock's exe on disk is no longer the one this process started from.</summary>
        public static bool ExeReplaced()
        {
            try
            {
                if (_exeStamp.Item1 == 0) return false;
                var f = new FileInfo(Environment.ProcessPath);
                return !f.Exists || f.Length != _exeStamp.Item1 || f.LastWriteTimeUtc != _exeStamp.Item2;
            }
            catch { return false; }
        }
    }
}
