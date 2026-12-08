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
            ListWanted?.Invoke(want);
        }

        private string ListFor(string exe)
        {
            var s = _settings();
            string file = Path.GetFileName(exe);
            foreach (var list in s.Lists)
            {
                if (!list.AutoContext) continue;
                if (list.TriggerApps.Any(t => t.Equals(file, StringComparison.OrdinalIgnoreCase))) return list.Id;
                if (list.Apps.Any(a => string.Equals(AppCatalog.ResolveTarget(a.Path), exe, StringComparison.OrdinalIgnoreCase)))
                    return list.Id;
            }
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
