using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SpectraDock.Services
{
    public class InstalledApp
    {
        public string Name { get; set; }
        public string Path { get; set; }          // shortcut or exe for desktop apps
        public string PackageFullName { get; set; } // Microsoft Store apps
        public string StoreAppId { get; set; }
        public ImageSource Icon { get; set; }
        public bool IsStoreApp => PackageFullName != null;
    }

    /// <summary>Every app in the Start menu: desktop apps (shortcuts) plus Microsoft Store apps.</summary>
    public static class AllAppsService
    {
        private static readonly string[] SkipWords =
        { "uninstall", "readme", "read me", "help", "license", "documentation", "release notes", "website", "manual", "support", "changelog" };

        public static async Task<List<InstalledApp>> LoadAsync()
        {
            var apps = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);

            foreach (var root in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu)
            })
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                IEnumerable<string> links;
                try { links = Directory.EnumerateFiles(root, "*.*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }); }
                catch { continue; }
                foreach (var link in links)
                {
                    string ext = System.IO.Path.GetExtension(link).ToLowerInvariant();
                    if (ext != ".lnk" && ext != ".url" && ext != ".appref-ms") continue;
                    string name = System.IO.Path.GetFileNameWithoutExtension(link);
                    string lower = name.ToLowerInvariant();
                    if (SkipWords.Any(w => lower.Contains(w))) continue;
                    if (ext == ".lnk")
                    {
                        string target = AppCatalog.ResolveTarget(link);
                        if (target != link && !string.IsNullOrEmpty(target))
                        {
                            string tl = target.ToLowerInvariant();
                            if (tl.EndsWith(".txt") || tl.EndsWith(".pdf") || tl.EndsWith(".chm") || tl.EndsWith(".htm") || tl.EndsWith(".html")) continue;
                            if (System.IO.Path.GetFileName(tl).StartsWith("unins")) continue;
                        }
                    }
                    if (!apps.ContainsKey(name)) apps[name] = new InstalledApp { Name = name, Path = link };
                }
            }

            try { await AddStoreAppsAsync(apps); } catch (Exception ex) { Log.Error("Store app list", ex); }

            var list = apps.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            foreach (var a in list.Where(a => !a.IsStoreApp)) a.Icon = AppCatalog.GetIcon(a.Path);
            return list;
        }

        private static async Task AddStoreAppsAsync(Dictionary<string, InstalledApp> apps)
        {
            var pm = new Windows.Management.Deployment.PackageManager();
            foreach (var pkg in pm.FindPackagesForUser(string.Empty))
            {
                try
                {
                    if (pkg.IsFramework || pkg.IsResourcePackage || pkg.IsBundle) continue;
                    if (pkg.SignatureKind == Windows.ApplicationModel.PackageSignatureKind.System) continue;
                    var entries = await pkg.GetAppListEntriesAsync();
                    foreach (var entry in entries)
                    {
                        string name = entry.DisplayInfo?.DisplayName;
                        if (string.IsNullOrWhiteSpace(name) || name.StartsWith("ms-resource:") || apps.ContainsKey(name)) continue;
                        apps[name] = new InstalledApp
                        {
                            Name = name,
                            PackageFullName = pkg.Id.FullName,
                            StoreAppId = entry.AppUserModelId,
                            Icon = await LogoAsync(entry)
                        };
                    }
                }
                catch { /* some packages refuse queries; skip them */ }
            }
        }

        internal static async Task<ImageSource> LogoAsync(Windows.ApplicationModel.Core.AppListEntry entry, int size = 48)
        {
            try
            {
                var logo = entry.DisplayInfo.GetLogo(new Windows.Foundation.Size(size, size));
                using var stream = await logo.OpenReadAsync();
                using var net = System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(stream);
                var ms = new MemoryStream();
                await net.CopyToAsync(ms);
                ms.Position = 0;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch { return null; }
        }

        public static void Launch(InstalledApp app)
        {
            if (app.IsStoreApp)
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + app.StoreAppId) { UseShellExecute = true });
                }
                catch (Exception ex) { Log.Error("Store app launch", ex); }
            }
            else AppCatalog.Launch(app.Path);
        }
    }
}
