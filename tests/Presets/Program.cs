using SpectraDock.Models;
using SpectraDock.Services;

var source = Settings.CreateDefault();
source.PrimaryColor = "#DA8234";
source.DockStyle = "Frosted";
source.ZoneRings = true;
source.Vertical = true;
source.DockScale = 1.3;
source.DockMonitor = "private-monitor";
source.LaunchCounts["private-path"] = 2;
source.Lists[0].Apps.Add(new AppEntry { Args = "private-argument" });
source.HiddenModules.Add("tools");
source.Panels.Add(new PanelLayout { IsMain = true, Modules = ModuleIds.All.Except(new[] {"media","tools"}).Reverse().ToList() });
source.Panels.Add(new PanelLayout { Modules = new() { "media" }, X = -100, Scale = 1.7, Vertical = true });
void Check(bool ok) { if (!ok) throw new Exception("Preset assertion failed"); }
foreach (var (theme, layout) in new[] { (true,false), (false,true), (true,true) })
{
    var preset = DockPreset.Capture(source,theme,layout);
    string data = preset.Encode();
    Check(!data.Contains("private-") && !data.Contains("Lists"));
    var local = new Settings { SignalRgbEnabled = true, DockMonitor = "local" };
    local.Panels.Add(new PanelLayout { IsMain = true, Modules = ModuleIds.All.ToList() });
    var before = DockPreset.Capture(local);
    DockPreset.Parse(data).Apply(local);
    Check(local.SignalRgbEnabled && local.DockMonitor == "local");
    Check(local.Vertical == layout && local.ZoneRings == theme);
    Check(DockPreset.Capture(local,theme,layout).Encode() == data);
    local.Panels.Clear();
    Check(preset.Encode() == data);
    before.Apply(local);
    Check(DockPreset.Capture(local).Encode() == before.Encode());
}
var valid = DockPreset.Capture(source).Encode();
var legacy = DockPreset.Capture(source);
legacy.Layout.Panels.Single(p=>p.IsMain).Modules.Remove(ModuleIds.Sni);
Check(DockPreset.Parse(legacy.Encode()).Layout.HiddenModules.Contains(ModuleIds.Sni));
foreach (var bad in new[] { "{}", "null", "[]", valid.Replace("/1","/2"), valid.Replace("1.7","9.9"),
    valid.Replace("#DA8234","black"), valid.Replace("media","tools"), valid.Replace("media","unknown"),
    valid.Replace("Frosted","Invalid"), valid.Replace("1.3","0.1"), valid.Insert(1,"\"Lists\":[],") })
{
    try { DockPreset.Parse(bad); throw new Exception("Accepted invalid input"); }
    catch (InvalidDataException) {}
    catch (System.Text.Json.JsonException) {}
}
Console.WriteLine("Preset round trips, privacy, undo and invalid input checks passed.");
