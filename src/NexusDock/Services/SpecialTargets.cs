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

        private static StoreInfo LookupStore(string appId)
        {
            if (Store.TryGetValue(appId, out var known)) return known;
            try
            {
                var t = Task.Run(() => LookupStoreAsync(appId));
                if (!t.Wait(8000) || t.Result == null) return null;
                Store[appId] = t.Result;
                return t.Result;
            }
            catch (Exception ex) { Log.Error("Store app lookup " + appId, ex); return null; }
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
        public static ImageSource StoreIcon(string path) => LookupStore(AppId(path))?.Logo;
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
