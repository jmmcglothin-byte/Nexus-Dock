using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using NexusDock.Models;

namespace NexusDock.Services
{
    public static class SettingsStore
    {
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions { WriteIndented = true };

        public static string FilePath => Path.Combine(Log.Folder, "settings.json");

        public static Settings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Options);
                    if (s != null) return Normalize(s);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Settings could not be read, starting fresh", ex);
                try { File.Copy(FilePath, FilePath + ".broken", true); } catch { }
            }
            return Normalize(Settings.CreateDefault());
        }

        public static void Save(Settings s)
        {
            try
            {
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(s, Options));
                File.Copy(tmp, FilePath, true);
                File.Delete(tmp);
            }
            catch (Exception ex) { Log.Error("Settings could not be saved", ex); }
        }

        public static void Export(Settings s, string path) => File.WriteAllText(path, JsonSerializer.Serialize(s, Options));

        public static Settings Import(string path)
        {
            var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Options);
            if (s == null) throw new InvalidDataException("That file isn't a SpectraDock backup.");
            return Normalize(s);
        }

        /// <summary>Makes sure there's one main panel and every module appears exactly once (placed or hidden).</summary>
        public static void NormalizeLayout(Settings s)
        {
            foreach (var p in s.Panels) p.Modules ??= new System.Collections.Generic.List<string>();
            var main = s.Panels.Find(p => p.IsMain);
            if (main == null)
            {
                main = new PanelLayout { IsMain = true };
                s.Panels.Insert(0, main);
            }
            s.Panels.RemoveAll(p => p.IsMain && p != main);
            var seen = new System.Collections.Generic.HashSet<string>();
            foreach (var p in s.Panels)
                p.Modules = p.Modules.Where(m => ModuleIds.All.Contains(m) && seen.Add(m)).ToList();
            s.HiddenModules = s.HiddenModules.Where(m => ModuleIds.All.Contains(m) && seen.Add(m)).ToList();
            foreach (var m in ModuleIds.All)
                if (!seen.Contains(m)) main.Modules.Add(m);
            s.Panels.RemoveAll(p => !p.IsMain && p.Modules.Count == 0);
        }

        /// <summary>Some modules used to have their own on/off switch as well as Show/Hide. There's now one switch per
        /// module (Show/Hide), so a module that was switched off the old way becomes a hidden module.</summary>
        private static void MigrateModuleSwitches(Settings s)
        {
            void Move(bool wasOn, string id)
            {
                if (wasOn) return;
                foreach (var p in s.Panels) p.Modules?.Remove(id);
                if (!s.HiddenModules.Contains(id)) s.HiddenModules.Add(id);
            }
            Move(s.ShowMedia, ModuleIds.Media); s.ShowMedia = true;
            Move(s.ShowRunningApps, ModuleIds.Running); s.ShowRunningApps = true;
            Move(s.ShowConnections, ModuleIds.Connections); s.ShowConnections = true;
            Move(s.ShowDownloads, ModuleIds.Downloads); s.ShowDownloads = true;
            Move(s.ShowStart, ModuleIds.Start); s.ShowStart = true;
        }

        private static Settings Normalize(Settings s)
        {
            s.Lists ??= new System.Collections.Generic.List<AppList>();
            s.LaunchCounts ??= new System.Collections.Generic.Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            s.LaunchCounts = new System.Collections.Generic.Dictionary<string, int>(s.LaunchCounts, StringComparer.OrdinalIgnoreCase);
            s.HiddenFromTop ??= new System.Collections.Generic.List<string>();
            s.TopOrder ??= new System.Collections.Generic.List<string>();
            foreach (var l in s.Lists)
            {
                if (l.ManualIconScale is int scale) l.ManualIconScale = PopoutLayout.ClampScale(scale);
                l.Apps ??= new System.Collections.Generic.List<AppEntry>();
                l.TriggerApps ??= new System.Collections.Generic.List<string>();
            }
            s.Panels ??= new System.Collections.Generic.List<PanelLayout>();
            s.HiddenModules ??= new System.Collections.Generic.List<string>();
            MigrateModuleSwitches(s);
            NormalizeLayout(s);
            s.Tint = Math.Clamp(s.Tint, 0.05, 0.85);
            s.PopoutIconScale = PopoutLayout.ClampScale(s.PopoutIconScale);
            s.LiveDockIconSize = Math.Clamp(s.LiveDockIconSize, 24, 96);
            s.IconSize = Math.Clamp(s.IconSize, 32, 64);
            if (s.ActiveList != Settings.TopListId && !s.Lists.Exists(l => l.Id == s.ActiveList))
                s.ActiveList = Settings.TopListId;
            return s;
        }
    }
}
