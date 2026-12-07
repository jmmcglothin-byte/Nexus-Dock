using System;
using System.IO;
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
            if (s == null) throw new InvalidDataException("That file isn't a Nexus Dock backup.");
            return Normalize(s);
        }

        private static Settings Normalize(Settings s)
        {
            s.Lists ??= new System.Collections.Generic.List<AppList>();
            s.LaunchCounts ??= new System.Collections.Generic.Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            s.LaunchCounts = new System.Collections.Generic.Dictionary<string, int>(s.LaunchCounts, StringComparer.OrdinalIgnoreCase);
            s.HiddenFromTop ??= new System.Collections.Generic.List<string>();
            foreach (var l in s.Lists)
            {
                l.Apps ??= new System.Collections.Generic.List<AppEntry>();
                l.TriggerApps ??= new System.Collections.Generic.List<string>();
            }
            s.Tint = Math.Clamp(s.Tint, 0.05, 0.85);
            s.IconSize = Math.Clamp(s.IconSize, 32, 64);
            if (s.ActiveList != Settings.TopListId && !s.Lists.Exists(l => l.Id == s.ActiveList))
                s.ActiveList = Settings.TopListId;
            return s;
        }
    }
}
