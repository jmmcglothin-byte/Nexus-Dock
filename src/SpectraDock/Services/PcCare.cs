using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace SpectraDock.Services
{
    // =====================================================================
    // Junk files
    // =====================================================================

    public class JunkCategory
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public List<string> Folders { get; set; } = new List<string>();
        public bool IsRecycleBin { get; set; }
        public bool OnlyOlderThanADay { get; set; }
        public long Bytes { get; set; }
        public int Files { get; set; }
        public bool Selected { get; set; } = true;
    }

    /// <summary>Finds and removes files that are always safe to delete. Never touches the registry.</summary>
    public static class JunkCleaner
    {
        public static List<JunkCategory> Scan()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var cats = new List<JunkCategory>
            {
                new JunkCategory
                {
                    Name = "Temporary files",
                    Description = "Files apps left in your temp folder (anything changed in the last day is skipped)",
                    Folders = { Path.GetTempPath() },
                    OnlyOlderThanADay = true
                },
                new JunkCategory
                {
                    Name = "Browser caches",
                    Description = "Cached web pages and images for Chrome, Edge, Brave, Opera and Firefox. Sign-ins, history and bookmarks are kept.",
                    Folders = BrowserCacheFolders(local)
                },
                new JunkCategory
                {
                    Name = "Crash dumps",
                    Description = "Memory snapshots saved when apps crashed",
                    Folders = { Path.Combine(local, "CrashDumps") }
                },
                new JunkCategory
                {
                    Name = "Windows error reports",
                    Description = "Old reports Windows already sent or no longer needs",
                    Folders = { Path.Combine(local, @"Microsoft\Windows\WER\ReportArchive"), Path.Combine(local, @"Microsoft\Windows\WER\ReportQueue") }
                },
                new JunkCategory { Name = "Recycle Bin", Description = "Files you've already deleted", IsRecycleBin = true }
            };

            foreach (var c in cats)
            {
                if (c.IsRecycleBin)
                {
                    var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
                    if (SHQueryRecycleBin(null, ref info) == 0) { c.Bytes = info.i64Size; c.Files = (int)info.i64NumItems; }
                    continue;
                }
                foreach (var f in c.Folders.Where(Directory.Exists))
                    foreach (var file in SafeFiles(f))
                    {
                        if (c.OnlyOlderThanADay && IsRecent(file)) continue;
                        try { c.Bytes += new FileInfo(file).Length; c.Files++; } catch { }
                    }
            }
            return cats;
        }

        /// <summary>Deletes the selected categories. Files in use are skipped. Returns bytes freed.</summary>
        public static long Clean(IEnumerable<JunkCategory> cats)
        {
            long freed = 0;
            foreach (var c in cats.Where(x => x.Selected))
            {
                if (c.IsRecycleBin)
                {
                    if (c.Bytes > 0 && SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4) == 0) freed += c.Bytes;
                    continue;
                }
                foreach (var folder in c.Folders.Where(Directory.Exists))
                {
                    foreach (var file in SafeFiles(folder).ToList())
                    {
                        if (c.OnlyOlderThanADay && IsRecent(file)) continue;
                        try
                        {
                            long len = new FileInfo(file).Length;
                            File.SetAttributes(file, FileAttributes.Normal);
                            File.Delete(file);
                            freed += len;
                        }
                        catch { /* in use: leave it */ }
                    }
                    // Remove now-empty subfolders (never the root folder itself).
                    foreach (var dir in SafeDirs(folder).OrderByDescending(d => d.Length))
                        try { if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch { }
                }
            }
            Log.Info($"Junk cleanup freed {freed / 1048576.0:0.0} MB");
            return freed;
        }

        private static List<string> BrowserCacheFolders(string local)
        {
            var result = new List<string>();
            var chromiumRoots = new[]
            {
                @"Google\Chrome\User Data", @"Microsoft\Edge\User Data", @"BraveSoftware\Brave-Browser\User Data",
                @"Vivaldi\User Data", @"Chromium\User Data"
            };
            string[] cacheDirs = { @"Cache\Cache_Data", "Code Cache", "GPUCache", @"Service Worker\CacheStorage" };
            foreach (var r in chromiumRoots)
            {
                string root = Path.Combine(local, r);
                if (!Directory.Exists(root)) continue;
                foreach (var profile in Directory.GetDirectories(root).Where(d =>
                    Path.GetFileName(d) == "Default" || Path.GetFileName(d).StartsWith("Profile ")))
                    foreach (var c in cacheDirs) result.Add(Path.Combine(profile, c));
            }
            // Opera keeps its cache under Local\Opera Software\<edition>\Cache
            string opera = Path.Combine(local, "Opera Software");
            if (Directory.Exists(opera))
                foreach (var ed in Directory.GetDirectories(opera)) result.Add(Path.Combine(ed, "Cache"));
            string ff = Path.Combine(local, @"Mozilla\Firefox\Profiles");
            if (Directory.Exists(ff))
                foreach (var p in Directory.GetDirectories(ff)) result.Add(Path.Combine(p, "cache2"));
            return result;
        }

        private static bool IsRecent(string file)
        {
            try { return (DateTime.Now - File.GetLastWriteTime(file)).TotalHours < 24; } catch { return true; }
        }

        private static IEnumerable<string> SafeFiles(string root)
        {
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                string[] files = Array.Empty<string>(), dirs = Array.Empty<string>();
                try { files = Directory.GetFiles(dir); } catch { }
                try { dirs = Directory.GetDirectories(dir); } catch { }
                foreach (var f in files) yield return f;
                foreach (var d in dirs)
                {
                    // Don't follow junctions/symlinks out of the folder.
                    try { if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                    stack.Push(d);
                }
            }
        }

        private static IEnumerable<string> SafeDirs(string root)
        {
            var list = new List<string>();
            try
            {
                foreach (var d in Directory.GetDirectories(root, "*", SearchOption.AllDirectories))
                    list.Add(d);
            }
            catch { }
            return list;
        }

        [StructLayout(LayoutKind.Sequential)] // natural (8-byte) packing on x64, matching shellapi.h
        private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHQueryRecycleBin(string pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, uint dwFlags);
    }

    // =====================================================================
    // Leftovers after an uninstall
    // =====================================================================

    public class Leftover
    {
        public string Path { get; set; }
        public long Bytes { get; set; }
        public bool Selected { get; set; } = true;
    }

    /// <summary>
    /// After an app is uninstalled, finds folders it left behind whose names exactly match the app.
    /// Only folders are offered (never registry keys), the user approves each one, and they go to the Recycle Bin.
    /// </summary>
    public static class LeftoverFinder
    {
        private static readonly HashSet<string> NeverTouch = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Microsoft", "Windows", "Packages", "Temp", "Programs", "Common Files", "Microsoft Shared", "Intel", "AMD", "NVIDIA",
            "NVIDIA Corporation", "Google", "Mozilla", "Apple", "Adobe", "Steam", "Valve", "Package Cache", "Installer",
            "WindowsApps", "Application Data", "Desktop", "Documents", "Downloads", "Microsoft.NET", "dotnet", "Default",
            "Comms", "Publishers", "ssh", "regid.1991-06.com.microsoft", "USOShared", "Nexus Dock", "NexusDock", "SpectraDock", "WhirlwindFX"
        };

        public static List<Leftover> Find(UninstallInfo info, string exePath)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddName(string n)
            {
                n = n?.Trim();
                if (string.IsNullOrEmpty(n) || n.Length < 3 || NeverTouch.Contains(n)) return;
                names.Add(n);
            }

            AddName(StripVersion(info.DisplayName));
            AddName(info.DisplayName);
            AddName(System.IO.Path.GetFileNameWithoutExtension(exePath));
            string installDir = !string.IsNullOrEmpty(info.InstallLocation) ? info.InstallLocation : System.IO.Path.GetDirectoryName(exePath);
            AddName(System.IO.Path.GetFileName(installDir?.TrimEnd('\\') ?? ""));
            string publisher = info.Publisher?.Trim();

            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"AppData\LocalLow"),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            }.Where(r => !string.IsNullOrEmpty(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase);

            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in roots)
            {
                foreach (var n in names)
                {
                    string direct = System.IO.Path.Combine(root, n);
                    if (Directory.Exists(direct)) found.Add(direct);
                    if (!string.IsNullOrEmpty(publisher) && !NeverTouch.Contains(publisher))
                    {
                        string nested = System.IO.Path.Combine(root, publisher, n);
                        if (Directory.Exists(nested)) found.Add(nested);
                    }
                }
            }
            // The install folder itself, if the uninstaller left it behind (but never a Program Files root).
            if (!string.IsNullOrEmpty(installDir) && Directory.Exists(installDir) && !IsProtectedRoot(installDir)) found.Add(installDir);

            return found.Where(p => !IsProtectedRoot(p))
                .Select(p => new Leftover { Path = p, Bytes = FolderSize(p) })
                .OrderByDescending(l => l.Bytes)
                .ToList();
        }

        private static bool IsProtectedRoot(string path)
        {
            string p = path.TrimEnd('\\');
            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };
            if (roots.Any(r => !string.IsNullOrEmpty(r) && p.Equals(r.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))) return true;
            if (p.Length <= 3) return true; // drive root
            return NeverTouch.Contains(System.IO.Path.GetFileName(p));
        }

        private static string StripVersion(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            var parts = name.Split(' ').ToList();
            while (parts.Count > 1 && (parts[^1].Any(char.IsDigit) || parts[^1].StartsWith("(") || parts[^1] == "-"))
                parts.RemoveAt(parts.Count - 1);
            return string.Join(" ", parts);
        }

        public static long FolderSize(string path)
        {
            long total = 0;
            try
            {
                foreach (var f in Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                    try { total += new FileInfo(f).Length; } catch { }
            }
            catch { }
            return total;
        }

        /// <summary>Sends folders to the Recycle Bin. Returns the ones that need admin rights.</summary>
        public static List<string> Recycle(IEnumerable<string> folders)
        {
            var needAdmin = new List<string>();
            foreach (var f in folders)
            {
                try
                {
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(f,
                        Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                        Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin,
                        Microsoft.VisualBasic.FileIO.UICancelOption.DoNothing);
                    if (Directory.Exists(f)) needAdmin.Add(f);
                }
                catch (UnauthorizedAccessException) { needAdmin.Add(f); }
                catch (IOException) { needAdmin.Add(f); }
                catch (Exception ex) { Log.Error("Leftover delete " + f, ex); }
            }
            return needAdmin;
        }

        /// <summary>Asks for admin and recycles folders the user approved (runs SpectraDock.exe --delete-paths).</summary>
        public static bool RecycleElevated(List<string> folders)
        {
            try
            {
                string list = System.IO.Path.Combine(Log.Folder, "delete-request.txt");
                File.WriteAllLines(list, folders);
                var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--delete-paths \"" + list + "\"")
                { UseShellExecute = true, Verb = "runas" });
                p.WaitForExit(120000);
                return p.ExitCode == 0;
            }
            catch (Win32Exception) { return false; }
            catch (Exception ex) { Log.Error("Elevated delete", ex); return false; }
        }

        /// <summary>Elevated side. Only deletes paths that still pass the same safety checks.</summary>
        public static int RunElevatedDelete(string listFile)
        {
            try
            {
                var folders = File.ReadAllLines(listFile).Where(l => l.Trim().Length > 0)
                    .Where(p => Directory.Exists(p) && !IsProtectedRoot(p)).ToList();
                foreach (var f in folders)
                {
                    try
                    {
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(f,
                            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin,
                            Microsoft.VisualBasic.FileIO.UICancelOption.DoNothing);
                    }
                    catch (Exception ex) { Log.Error("Elevated leftover delete " + f, ex); }
                }
                File.Delete(listFile);
                return 0;
            }
            catch (Exception ex) { Log.Error("Elevated delete list", ex); return 1; }
        }
    }

    // =====================================================================
    // Startup apps (same on/off switch Task Manager uses)
    // =====================================================================

    public class StartupItem
    {
        public string Name { get; set; }
        public string Command { get; set; }
        public string Source { get; set; }     // "Your account" / "All users"
        public bool MachineWide { get; set; }
        public string ApprovedSubKey { get; set; } // Run, Run32 or StartupFolder
        public bool Enabled { get; set; }
        public string ExePath { get; set; }
    }

    public static class StartupManager
    {
        private const string ApprovedRoot = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

        public static List<StartupItem> List()
        {
            var items = new List<StartupItem>();
            ReadRun(items, RegistryHive.CurrentUser, RegistryView.Registry64, "Run", false);
            ReadRun(items, RegistryHive.LocalMachine, RegistryView.Registry64, "Run", true);
            ReadRun(items, RegistryHive.LocalMachine, RegistryView.Registry32, "Run32", true);
            ReadFolder(items, Environment.GetFolderPath(Environment.SpecialFolder.Startup), false);
            ReadFolder(items, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), true);
            return items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static void ReadRun(List<StartupItem> items, RegistryHive hive, RegistryView view, string approved, bool machine)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var run = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                if (run == null) return;
                foreach (var name in run.GetValueNames())
                {
                    if (string.IsNullOrEmpty(name)) continue;
                    string cmd = run.GetValue(name) as string ?? "";
                    items.Add(new StartupItem
                    {
                        Name = name, Command = cmd, MachineWide = machine, ApprovedSubKey = approved,
                        Source = machine ? "All users" : "Your account",
                        Enabled = IsEnabled(machine, approved, name),
                        ExePath = UninstallService.SplitCommand(cmd).file
                    });
                }
            }
            catch (Exception ex) { Log.Error("Startup list", ex); }
        }

        private static void ReadFolder(List<StartupItem> items, string folder, bool machine)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
            foreach (var f in Directory.GetFiles(folder))
            {
                string file = System.IO.Path.GetFileName(f);
                if (file.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                items.Add(new StartupItem
                {
                    Name = System.IO.Path.GetFileNameWithoutExtension(f), Command = f, MachineWide = machine,
                    ApprovedSubKey = "StartupFolder", Source = machine ? "All users" : "Your account",
                    Enabled = IsEnabledValue(machine, "StartupFolder", file), ExePath = AppCatalog.ResolveTarget(f)
                });
                items[^1].Command = f;
            }
        }

        private static bool IsEnabled(bool machine, string sub, string name) => IsEnabledValue(machine, sub, name);

        private static bool IsEnabledValue(bool machine, string sub, string valueName)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64);
                using var k = root.OpenSubKey(ApprovedRoot + sub);
                if (k?.GetValue(valueName) is byte[] b && b.Length > 0) return (b[0] & 1) == 0;
            }
            catch { }
            return true; // no entry means enabled
        }

        public static string ValueNameFor(StartupItem item) =>
            item.ApprovedSubKey == "StartupFolder" ? System.IO.Path.GetFileName(item.Command) : item.Name;

        /// <summary>Turns a startup item on or off. Items for all users need admin rights (asks once).</summary>
        public static bool SetEnabled(StartupItem item, bool enabled)
        {
            string valueName = ValueNameFor(item);
            if (!item.MachineWide) return Write(false, item.ApprovedSubKey, valueName, enabled);
            try { if (Write(true, item.ApprovedSubKey, valueName, enabled)) return true; } catch { }

            // Needs admin: hand it to an elevated copy of the dock.
            try
            {
                string arg = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{item.ApprovedSubKey}\n{valueName}\n{(enabled ? 1 : 0)}"));
                var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--startup-set " + arg) { UseShellExecute = true, Verb = "runas" });
                p.WaitForExit(30000);
                return p.ExitCode == 0;
            }
            catch (Win32Exception) { return false; }
            catch (Exception ex) { Log.Error("Elevated startup toggle", ex); return false; }
        }

        /// <summary>Elevated side of SetEnabled for all-users items.</summary>
        public static int RunElevatedSet(string base64)
        {
            try
            {
                var parts = Encoding.UTF8.GetString(Convert.FromBase64String(base64)).Split('\n');
                if (parts.Length != 3 || !new[] { "Run", "Run32", "StartupFolder" }.Contains(parts[0])) return 2;
                return Write(true, parts[0], parts[1], parts[2] == "1") ? 0 : 1;
            }
            catch (Exception ex) { Log.Error("Elevated startup set", ex); return 1; }
        }

        private static bool Write(bool machine, string sub, string valueName, bool enabled)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64);
                using var k = root.CreateSubKey(ApprovedRoot + sub, true);
                var data = new byte[12];
                data[0] = (byte)(enabled ? 0x02 : 0x03);
                if (!enabled) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
                k.SetValue(valueName, data, RegistryValueKind.Binary);
                Log.Info($"Startup item '{valueName}' {(enabled ? "enabled" : "disabled")}");
                return true;
            }
            catch (UnauthorizedAccessException) { return false; }
            catch (System.Security.SecurityException) { return false; }
        }
    }

    // =====================================================================
    // Windows repair & Disk Cleanup
    // =====================================================================

    public static class WindowsRepair
    {
        /// <summary>Runs Microsoft's own repair tools in a visible admin window: DISM first, then System File Checker.</summary>
        public static bool Run()
        {
            try
            {
                string script = "title SpectraDock - Repair Windows & echo Step 1 of 2: DISM is checking the Windows image (this can take 10-20 minutes)... & " +
                                "DISM /Online /Cleanup-Image /RestoreHealth & echo. & echo Step 2 of 2: System File Checker... & sfc /scannow & " +
                                "echo. & echo Done. You can close this window. A restart is recommended if anything was repaired. & pause";
                Process.Start(new ProcessStartInfo("cmd.exe", "/c " + script) { UseShellExecute = true, Verb = "runas" });
                return true;
            }
            catch (Win32Exception) { return false; }
            catch (Exception ex) { Log.Error("Repair Windows", ex); return false; }
        }

        public static void OpenDiskCleanup()
        {
            try { Process.Start(new ProcessStartInfo("cleanmgr.exe") { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("Disk Cleanup", ex); }
        }

        public static string FormatBytes(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double v = bytes; int u = 0;
            while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
            return $"{v:0.#} {units[u]}";
        }
    }
}
