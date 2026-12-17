using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace SpectraDock.Services
{
    public class UninstallInfo
    {
        public string DisplayName { get; set; }
        public string Publisher { get; set; }
        public string SizeText { get; set; }
        public string UninstallCommand { get; set; }
        public string PackageFullName { get; set; } // Microsoft Store app
        public string InstallLocation { get; set; }
        public bool IsStoreApp => PackageFullName != null;
    }

    public static class UninstallService
    {
        /// <summary>Finds how to uninstall the app behind this exe/shortcut, or null if it can't or shouldn't be.</summary>
        public static UninstallInfo Find(string appPath)
        {
            string exe = AppCatalog.ResolveTarget(appPath);
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return null;

            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (exe.StartsWith(windows, StringComparison.OrdinalIgnoreCase)) return null; // built-in Windows component

            if (exe.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0)
                return FindStorePackage(exe);

            string exeDir = Path.GetDirectoryName(exe) ?? "";
            UninstallInfo best = null;
            int bestScore = 0;

            foreach (var (hive, view) in new[] {
                (RegistryHive.LocalMachine, RegistryView.Registry64),
                (RegistryHive.LocalMachine, RegistryView.Registry32),
                (RegistryHive.CurrentUser, RegistryView.Registry64) })
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(hive, view);
                    using var uninstall = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                    if (uninstall == null) continue;
                    foreach (string sub in uninstall.GetSubKeyNames())
                    {
                        using var k = uninstall.OpenSubKey(sub);
                        if (k == null) continue;
                        string cmd = k.GetValue("UninstallString") as string;
                        if (string.IsNullOrWhiteSpace(cmd)) continue;
                        if ((k.GetValue("SystemComponent") as int?) == 1) continue;

                        int score = 0;
                        string loc = (k.GetValue("InstallLocation") as string)?.Trim().Trim('"').TrimEnd('\\');
                        if (!string.IsNullOrEmpty(loc) && Directory.Exists(loc) &&
                            exe.StartsWith(loc + "\\", StringComparison.OrdinalIgnoreCase))
                            score = 10 + loc.Length;

                        string icon = (k.GetValue("DisplayIcon") as string)?.Split(',')[0].Trim().Trim('"');
                        if (!string.IsNullOrEmpty(icon))
                        {
                            if (icon.Equals(exe, StringComparison.OrdinalIgnoreCase)) score = Math.Max(score, 1000);
                            else if (Path.GetDirectoryName(icon)?.Equals(exeDir, StringComparison.OrdinalIgnoreCase) == true)
                                score = Math.Max(score, 500);
                        }

                        if (score > bestScore)
                        {
                            bestScore = score;
                            int? sizeKb = k.GetValue("EstimatedSize") as int?;
                            best = new UninstallInfo
                            {
                                DisplayName = k.GetValue("DisplayName") as string ?? Path.GetFileNameWithoutExtension(exe),
                                Publisher = k.GetValue("Publisher") as string ?? "Unknown",
                                SizeText = sizeKb.HasValue ? FormatSize(sizeKb.Value * 1024L) : "Unknown",
                                UninstallCommand = cmd,
                                InstallLocation = loc
                            };
                        }
                    }
                }
                catch (Exception ex) { Log.Error("Uninstall registry scan", ex); }
            }
            return best;
        }

        private static UninstallInfo FindStorePackage(string exe)
        {
            try
            {
                var pm = new Windows.Management.Deployment.PackageManager();
                foreach (var pkg in pm.FindPackagesForUser(string.Empty))
                {
                    string loc;
                    try { loc = pkg.InstalledLocation?.Path; } catch { continue; }
                    if (string.IsNullOrEmpty(loc) || !exe.StartsWith(loc + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                    if (pkg.SignatureKind == Windows.ApplicationModel.PackageSignatureKind.System) return null;
                    return new UninstallInfo
                    {
                        DisplayName = SafeDisplayName(pkg),
                        Publisher = pkg.PublisherDisplayName,
                        SizeText = "Store app",
                        PackageFullName = pkg.Id.FullName
                    };
                }
            }
            catch (Exception ex) { Log.Error("Store package lookup", ex); }
            return null;
        }

        private static string SafeDisplayName(Windows.ApplicationModel.Package pkg)
        {
            try { return pkg.DisplayName; } catch { return pkg.Id.Name; }
        }

        /// <summary>Starts the uninstall. Returns a task that completes when the app's exe is gone (or after a timeout).</summary>
        public static async Task<bool> UninstallAsync(UninstallInfo info, string appPath)
        {
            string exe = AppCatalog.ResolveTarget(appPath);
            if (info.IsStoreApp)
            {
                var pm = new Windows.Management.Deployment.PackageManager();
                var result = await pm.RemovePackageAsync(info.PackageFullName);
                return result.IsRegistered == false || !File.Exists(exe);
            }

            var (file, args) = SplitCommand(info.UninstallCommand);
            Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true });

            // Many uninstallers copy themselves and exit immediately, so watch the app's exe instead.
            var until = DateTime.Now.AddMinutes(15);
            while (DateTime.Now < until)
            {
                await Task.Delay(3000);
                if (!File.Exists(exe)) return true;
            }
            return false;
        }

        public static (string file, string args) SplitCommand(string cmd)
        {
            cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
            if (cmd.StartsWith("\""))
            {
                int end = cmd.IndexOf('"', 1);
                if (end > 0) return (cmd.Substring(1, end - 1), cmd.Substring(end + 1).Trim());
            }
            int exeIdx = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeIdx > 0)
            {
                int split = exeIdx + 4;
                return (cmd.Substring(0, split), cmd.Substring(split).Trim());
            }
            int space = cmd.IndexOf(' ');
            return space > 0 ? (cmd.Substring(0, space), cmd.Substring(space + 1)) : (cmd, "");
        }

        private static string FormatSize(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB" };
            double v = bytes; int u = 0;
            while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
            return $"{v:0.#} {units[u]}";
        }
    }
}
