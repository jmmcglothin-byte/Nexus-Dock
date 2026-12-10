using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NexusDock.Services
{
    /// <summary>
    /// Dock entries that aren't files: Microsoft Store apps (saved as "shell:AppsFolder\&lt;app id&gt;", which is how
    /// apps like Claude, WhatsApp or Spotify from the Store are launched) and websites (saved as their https:// address).
    /// </summary>
    public static class Targets
    {
        public const string StorePrefix = "shell:AppsFolder\\";

        public static bool IsStore(string path) => path != null && path.StartsWith(StorePrefix, StringComparison.OrdinalIgnoreCase);
        public static bool IsWeb(string path) =>
            path != null && (path.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("http://", StringComparison.OrdinalIgnoreCase));
        public static bool IsSpecial(string path) => IsStore(path) || IsWeb(path);

        public static string StorePath(string appId) => StorePrefix + appId;
        public static string AppId(string path) => path.Substring(StorePrefix.Length);

        /// <summary>Turns what you typed ("claude.ai", "www.youtube.com/feed") into a full https:// address, or null.</summary>
        public static string NormalizeUrl(string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0 || text.Contains(' ')) return null;
            if (!IsWeb(text)) text = "https://" + text;
            return Uri.TryCreate(text, UriKind.Absolute, out var u) && u.Host.Contains('.') ? u.AbsoluteUri.TrimEnd('/') : null;
        }

        public static string WebName(string url)
        {
            try
            {
                var u = new Uri(url);
                string host = u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host.Substring(4) : u.Host;
                return u.AbsolutePath.Length > 1 ? host + u.AbsolutePath.TrimEnd('/') : host;
            }
            catch { return url; }
        }

        // ---------- Store apps ----------

        private sealed class StoreInfo { public string Name; public ImageSource Logo; public string FullName; public string InstallDir; }
        private static readonly ConcurrentDictionary<string, StoreInfo> Store = new(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, Task<StoreInfo>> Pending = new(StringComparer.OrdinalIgnoreCase);

        private static StoreInfo LookupStore(string appId)
        {
            // A finished lookup whose logo failed (the package service is slow right after sign-in) is asked again,
            // so the icon comes back on the dock's next retry instead of staying blank until a restart.
            if (Store.TryGetValue(appId, out var known) && known.Logo != null) return known;
            try
            {
                // One lookup at a time per app; if it's still running from an earlier call, wait on that one.
                var t = Pending.GetOrAdd(appId, id => Task.Run(() => LookupStoreAsync(id)));
                if (!t.Wait(8000)) return known;   // still working: it lands in the cache when it finishes (below)
                Pending.TryRemove(appId, out _);
                var info = t.Result;
                if (info == null) return known;
                if (info.Logo == null && known?.Logo != null) info.Logo = known.Logo;
                Store[appId] = info;
                return info;
            }
            catch (Exception ex) { Pending.TryRemove(appId, out _); Log.Error("Store app lookup " + appId, ex); return known; }
        }

        private static string StoreIconFile(string appId)
        {
            var bad = Path.GetInvalidFileNameChars();
            var name = new string(appId.Select(ch => bad.Contains(ch) || ch == '!' ? '_' : ch).ToArray());
            return Path.Combine(IconDir, "store-" + name + ".png");
        }

        /// <summary>The Store app's logo saved from an earlier run, so it shows at once even before Windows'
        /// package service is ready.</summary>
        private static ImageSource SavedStoreIcon(string appId)
        {
            try
            {
                string file = StoreIconFile(appId);
                if (!File.Exists(file)) return null;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(file);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch { return null; }
        }

        private static void SaveStoreIcon(string appId, ImageSource img)
        {
            try
            {
                if (img is not BitmapSource src) return;
                Directory.CreateDirectory(IconDir);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(src));
                using var fs = File.Create(StoreIconFile(appId));
                enc.Save(fs);
            }
            catch (Exception ex) { Log.Error("Saving Store icon " + appId, ex); }
        }

        private static async Task<StoreInfo> LookupStoreAsync(string appId)
        {
            string family = appId.Split('!')[0];
            var pm = new Windows.Management.Deployment.PackageManager();
            foreach (var pkg in pm.FindPackagesForUser(string.Empty, family))
            {
                foreach (var entry in await pkg.GetAppListEntriesAsync())
                {
                    if (!string.Equals(entry.AppUserModelId, appId, StringComparison.OrdinalIgnoreCase)) continue;
                    return new StoreInfo
                    {
                        Name = entry.DisplayInfo?.DisplayName,
                        Logo = await AllAppsService.LogoAsync(entry, 96),
                        FullName = pkg.Id.FullName,
                        InstallDir = SafeInstallDir(pkg)
                    };
                }
            }
            return null;
        }

        public static string StoreName(string path) => LookupStore(AppId(path))?.Name;
        public static ImageSource StoreIcon(string path)
        {
            string id = AppId(path);
            if (string.IsNullOrEmpty(id)) return null;
            // The saved copy shows instantly; the package is asked in the background to keep that copy current.
            var saved = SavedStoreIcon(id);
            if (saved != null)
            {
                if (!Store.ContainsKey(id))
                    Task.Run(() => { var fresh = LookupStore(id)?.Logo; if (fresh != null) SaveStoreIcon(id, fresh); });
                return saved;
            }
            var logo = LookupStore(id)?.Logo;
            if (logo != null)
            {
                SaveStoreIcon(id, logo);
                return logo;
            }
            Log.Info("Store app icon not available yet: " + id);
            return null;
        }
        /// <summary>Package name for uninstalling, or null if the app is gone.</summary>
        public static string StorePackage(string path) => LookupStore(AppId(path))?.FullName;
        /// <summary>Folder the Store app is installed in (its running programs live there).</summary>
        public static string StoreInstallDir(string path) => LookupStore(AppId(path))?.InstallDir;

        private static string SafeInstallDir(Windows.ApplicationModel.Package pkg)
        {
            try { return pkg.InstalledLocation?.Path; } catch { return null; }
        }

        // ---------- website icons ----------
        // Fetched once from the site (its large touch icon if it has one, otherwise its favicon) and saved in
        // %AppData%\NexusDock\icons so they show instantly and offline afterwards.

        private static readonly string IconDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NexusDock", "icons");
        private static readonly HttpClient Http = MakeClient();

        private static HttpClient MakeClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
            return c;
        }

        public static ImageSource WebIcon(string url)
        {
            Uri u;
            try { u = new Uri(url); } catch { return null; }
            string file = Path.Combine(IconDir, u.Host.ToLowerInvariant() + ".png");
            try
            {
                if (File.Exists(file))
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(file);
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
            }
            catch { }

            try
            {
                var t = Task.Run(() => DownloadIconAsync(u));
                if (!t.Wait(15000) || t.Result == null) return null;
                var img = t.Result;
                Directory.CreateDirectory(IconDir);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(img));
                using (var fs = File.Create(file)) enc.Save(fs);
                return img;
            }
            catch (Exception ex) { Log.Error("Website icon " + u.Host, ex); return null; }
        }

        private static async Task<BitmapSource> DownloadIconAsync(Uri site)
        {
            var root = new Uri(site.GetLeftPart(UriPartial.Authority) + "/");
            var candidates = new System.Collections.Generic.List<Uri>();
            try
            {
                string html = await Http.GetStringAsync(site);
                foreach (Match m in Regex.Matches(html, "<link\\b[^>]*>", RegexOptions.IgnoreCase))
                {
                    string tag = m.Value;
                    string rel = Regex.Match(tag, "rel\\s*=\\s*[\"']([^\"']+)[\"']", RegexOptions.IgnoreCase).Groups[1].Value.ToLowerInvariant();
                    string href = Regex.Match(tag, "href\\s*=\\s*[\"']([^\"']+)[\"']", RegexOptions.IgnoreCase).Groups[1].Value;
                    if (href.Length == 0 || href.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) || !rel.Contains("icon")) continue;
                    if (Uri.TryCreate(site, System.Net.WebUtility.HtmlDecode(href), out var abs))
                    {
                        if (rel.Contains("apple-touch")) candidates.Insert(0, abs); else candidates.Add(abs);
                    }
                }
            }
            catch { /* the page may block us; fall back to the usual file names */ }
            candidates.Add(new Uri(root, "apple-touch-icon.png"));
            candidates.Add(new Uri(root, "favicon.ico"));

            BitmapSource best = null;
            foreach (var c in candidates.Distinct())
            {
                try
                {
                    var bytes = await Http.GetByteArrayAsync(c);
                    using var ms = new MemoryStream(bytes);
                    var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
                    var frame = dec.Frames.OrderByDescending(f => f.PixelWidth).First();
                    if (best == null || frame.PixelWidth > best.PixelWidth) best = frame;
                    if (best.PixelWidth >= 96) break; // big enough for the dock
                }
                catch { }
            }
            if (best == null) return null;
            var copy = new WriteableBitmap(new FormatConvertedBitmap(best, PixelFormats.Bgra32, null, 0));
            copy.Freeze();
            return copy;
        }
    }
}
