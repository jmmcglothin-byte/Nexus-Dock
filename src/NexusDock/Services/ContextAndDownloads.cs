using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Threading;
using NexusDock.Interop;
using NexusDock.Models;

namespace NexusDock.Services
{
    /// <summary>
    /// Context-aware dock: watches which app is in front and asks the dock to show the list that app belongs to
    /// (or a list that names it as a trigger), returning to the user's own list afterwards.
    /// </summary>
    public sealed class ContextWatcher
    {
        // Windows tells us when the active window changes; the timer only runs briefly after that, to apply the
        // short delay that stops the dock flickering while you alt-tab through windows.
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        private DateTime _activeUntil;
        private IntPtr _hook;
        private WinEventProc _hookProc;
        private delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int obj, int child, uint thread, uint time);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hook);
        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003, WINEVENT_OUTOFCONTEXT = 0x0000, WINEVENT_SKIPOWNPROCESS = 0x0002;
        private readonly Func<Settings> _settings;
        private readonly Func<IntPtr[]> _ownWindows;
        private string _lastExe;
        private string _pendingList;
        private DateTime _pendingSince;

        /// <summary>Raised with a list id, or null to go back to the user's own choice.</summary>
        public event Action<string> ListWanted;
        public event Action<string> AppFocused;

        public ContextWatcher(Func<Settings> settings, Func<IntPtr[]> ownWindows)
        {
            _settings = settings;
            _ownWindows = ownWindows;
            _timer.Tick += (s, e) =>
            {
                Check();
                if (DateTime.Now > _activeUntil) _timer.Stop(); // the 0.7 s settle delay fits well inside this window
            };
        }

        public void SetEnabled(bool on)
        {
            if (on)
            {
                if (_hook == IntPtr.Zero)
                {
                    _hookProc = (h, evt, hwnd, obj, child, thread, time) => Wake();
                    _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _hookProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
                }
                Wake();
            }
            else
            {
                if (_hook != IntPtr.Zero) { UnhookWinEvent(_hook); _hook = IntPtr.Zero; }
                _timer.Stop();
                _lastExe = null;
                _reportedExe = null;
            }
        }

        /// <summary>A different window came to the front: look at it for the next couple of seconds.</summary>
        private void Wake()
        {
            _activeUntil = DateTime.Now.AddSeconds(2);
            if (!_timer.IsEnabled) _timer.Start();
            Check();
        }

        /// <summary>The user clicked a tab: keep their choice until a different app comes to the front.</summary>
        public void UserChoseList() => _suppressFor = _lastExe;
        private string _suppressFor;

        private void Check()
        {
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero) return;
            foreach (var own in _ownWindows()) if (own == fg) return; // clicking the dock doesn't count
            string cls = Native.ClassOf(fg);
            if (cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd" || cls == "Progman" || cls == "WorkerW") return;

            Native.GetWindowThreadProcessId(fg, out uint pid);
            string exe = Native.GetProcessPath(pid);
            if (string.IsNullOrEmpty(exe)) return;
            if (Path.GetFileName(exe).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) && cls != "CabinetWClass") return;

            if (!string.Equals(exe, _lastExe, StringComparison.OrdinalIgnoreCase))
            {
                _lastExe = exe;
                _suppressFor = null;
            }
            if (_suppressFor != null) return;

            string want = ListFor(exe);
            // Small delay so alt-tabbing through windows doesn't make the dock flicker between lists.
            if (want != _pendingList) { _pendingList = want; _pendingSince = DateTime.Now; return; }
            if ((DateTime.Now - _pendingSince).TotalMilliseconds < 700) return;
            if (want != _lastLogged) { _lastLogged = want; Log.Info($"Context: {Path.GetFileName(exe)} in front -> {(want == null ? "your own list" : ListName(want))}"); }
            if (_reportedExe != exe)
            {
                _reportedExe = exe;
                AppFocused?.Invoke(exe);
            }
            ListWanted?.Invoke(want);
        }
        private string _reportedExe;
        private string _lastLogged = "\0";

        private string ListName(string id) => _settings().Lists.FirstOrDefault(l => l.Id == id)?.Name ?? id;

        private string ListFor(string exe)
        {
            var s = _settings();
            string file = Path.GetFileName(exe);
            foreach (var list in s.Lists)
            {
                if (!list.AutoContext) continue;
                if (list.TriggerApps.Any(t => t.Equals(file, StringComparison.OrdinalIgnoreCase))) return list.Id;
                if (list.Apps.Any(a => AppMatch.Matches(a.Path, exe))) return list.Id;
            }
            return null;
        }
    }

    // =====================================================================

    /// <summary>
    /// Decides whether a running program belongs to a dock entry. The exact program a shortcut points to is often not
    /// the one that runs (Opera GX's launcher.exe starts opera.exe; Steam links aren't programs at all; Store apps have
    /// no ordinary path), so an entry also matches any program inside its install folder.
    /// </summary>
    public static class AppMatch
    {
        private sealed class Info { public string ExeName; public List<string> Dirs = new List<string>(); public DateTime Made; }
        private static readonly Dictionary<string, Info> Cache = new Dictionary<string, Info>(StringComparer.OrdinalIgnoreCase);

        public static bool Matches(string entryPath, string exe)
        {
            if (string.IsNullOrEmpty(entryPath) || string.IsNullOrEmpty(exe)) return false;
            if (!Cache.TryGetValue(entryPath, out var info) || (DateTime.Now - info.Made).TotalMinutes > 10)
                Cache[entryPath] = info = Build(entryPath);
            if (info.ExeName != null && Path.GetFileName(exe).Equals(info.ExeName, StringComparison.OrdinalIgnoreCase)) return true;
            foreach (var d in info.Dirs)
                if (exe.StartsWith(d, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static Info Build(string path)
        {
            var info = new Info { Made = DateTime.Now };
            try
            {
                if (Targets.IsStore(path)) { AddDir(info, Targets.StoreInstallDir(path)); return info; }
                if (Targets.IsWeb(path)) return info;
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext == ".url")
                {
                    // Internet shortcuts: Steam links -> the game's install folder; otherwise the folder of the icon file.
                    string url = null, icon = null;
                    foreach (var line in File.ReadAllLines(path))
                    {
                        if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase)) url = line.Substring(4).Trim();
                        else if (line.StartsWith("IconFile=", StringComparison.OrdinalIgnoreCase)) icon = line.Substring(9).Trim();
                    }
                    var m = url == null ? null : System.Text.RegularExpressions.Regex.Match(url, @"^steam://(?:rungameid|run|launch)/(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (m != null && m.Success) AddDir(info, SteamGameDir(m.Groups[1].Value));
                    if (!string.IsNullOrEmpty(icon) && File.Exists(icon) && !icon.Contains("\\Steam\\steam\\games", StringComparison.OrdinalIgnoreCase))
                        AddDir(info, Path.GetDirectoryName(icon));
                    return info;
                }
                string target = AppCatalog.ResolveTarget(path);
                if (string.IsNullOrEmpty(target)) target = path;
                info.ExeName = Path.GetFileName(target);
                AddDir(info, Path.GetDirectoryName(target));
            }
            catch { }
            return info;
        }

        /// <summary>Adds an install folder, but never a shared one (Windows, Program Files, the user's own folders),
        /// which would make unrelated programs match.</summary>
        private static void AddDir(Info info, string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            try { dir = Path.GetFullPath(dir).TrimEnd('\\'); } catch { return; }
            string[] shared =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            };
            if (dir.Length <= 3) return;
            foreach (var sh in shared)
                if (!string.IsNullOrEmpty(sh) && dir.Equals(sh.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrEmpty(win) && dir.StartsWith(win + "\\", StringComparison.OrdinalIgnoreCase)) return;
            info.Dirs.Add(dir + "\\");
        }

        /// <summary>Install folder of a Steam game from its app id, via Steam's library list and the game's manifest.</summary>
        private static string SteamGameDir(string appId)
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                string steam = (key?.GetValue("SteamPath") as string)?.Replace('/', '\\');
                if (string.IsNullOrEmpty(steam)) return null;
                var libraries = new List<string> { steam };
                string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                    foreach (System.Text.RegularExpressions.Match lm in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                        libraries.Add(lm.Groups[1].Value.Replace("\\\\", "\\"));
                foreach (var lib in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    string acf = Path.Combine(lib, "steamapps", "appmanifest_" + appId + ".acf");
                    if (!File.Exists(acf)) continue;
                    var dm = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(acf), "\"installdir\"\\s+\"([^\"]+)\"");
                    if (dm.Success) return Path.Combine(lib, "steamapps", "common", dm.Groups[1].Value);
                }
            }
            catch { }
            return null;
        }
    }

    // =====================================================================

    public class DownloadItem
    {
        public string Path { get; set; }
        public string Name => System.IO.Path.GetFileName(Path);
        public long Bytes { get; set; }
        public DateTime Modified { get; set; }
        public bool InProgress { get; set; }
        public bool IsFolder { get; set; }
    }

    /// <summary>The Downloads folder: newest items, new-item count and a "download finished" event.</summary>
    public sealed class DownloadsService : IDisposable
    {
        private FileSystemWatcher _watcher;
        private readonly HashSet<string> _known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly string[] PartialExt = { ".crdownload", ".part", ".partial", ".tmp", ".download", ".opdownload" };

        public string Folder { get; }
        public event Action Changed;
        public event Action<string> Finished;

        public DownloadsService()
        {
            Folder = Native.KnownFolder(new Guid("374DE290-123F-4565-9164-39C4925E467B"))
                     ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        public void Start()
        {
            try
            {
                if (!Directory.Exists(Folder)) return;
                foreach (var f in Directory.EnumerateFileSystemEntries(Folder)) _known.Add(f);
                _watcher = new FileSystemWatcher(Folder) { IncludeSubdirectories = false, EnableRaisingEvents = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite };
                _watcher.Created += (s, e) => OnChange(e.FullPath);
                _watcher.Renamed += (s, e) => OnChange(e.FullPath);
                _watcher.Deleted += (s, e) => Changed?.Invoke();
                _watcher.Changed += (s, e) => { };
            }
            catch (Exception ex) { Log.Error("Downloads watcher", ex); }
        }

        private void OnChange(string path)
        {
            try
            {
                bool partial = IsPartial(path);
                if (!partial && _known.Add(path)) Finished?.Invoke(path);
                Changed?.Invoke();
            }
            catch { }
        }

        private static bool IsPartial(string path) =>
            PartialExt.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

        public List<DownloadItem> Latest(int max = 14)
        {
            var list = new List<DownloadItem>();
            try
            {
                var di = new DirectoryInfo(Folder);
                foreach (var e in di.EnumerateFileSystemInfos().OrderByDescending(x => x.LastWriteTime).Take(max * 2))
                {
                    if ((e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    if (e.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    bool folder = e is DirectoryInfo;
                    list.Add(new DownloadItem
                    {
                        Path = e.FullName,
                        IsFolder = folder,
                        Bytes = folder ? 0 : ((FileInfo)e).Length,
                        Modified = e.LastWriteTime,
                        InProgress = !folder && IsPartial(e.FullName)
                    });
                    if (list.Count >= max) break;
                }
            }
            catch (Exception ex) { Log.Error("Downloads list", ex); }
            return list;
        }

        public int CountSince(DateTime since)
        {
            try
            {
                return new DirectoryInfo(Folder).EnumerateFileSystemInfos()
                    .Count(e => e.CreationTime > since && (e.Attributes & FileAttributes.Hidden) == 0 && !IsPartial(e.FullName));
            }
            catch { return 0; }
        }

        public static string Ago(DateTime t)
        {
            var d = DateTime.Now - t;
            if (d.TotalMinutes < 1) return "just now";
            if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes} min ago";
            if (d.TotalHours < 24) return $"{(int)d.TotalHours} h ago";
            if (d.TotalDays < 7) return $"{(int)d.TotalDays} d ago";
            return t.ToString("MMM d");
        }

        public void Dispose() { try { _watcher?.Dispose(); } catch { } }
    }
}
