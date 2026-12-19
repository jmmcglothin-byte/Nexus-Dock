using NexusDock.Models;
using NexusDock.Services;

var source = Settings.CreateDefault();
source.PrimaryColor = "#DA8234";
source.DockStyle = "Frosted";
source.ZoneRings = true;
source.Vertical = true;
source.LiveDockIconSize = 96;
source.PopoutIconScale = 125;
source.MatchPinnedIconSize = true;
source.DockScale = 1.3;
source.DockMonitor = "private-monitor";
source.LaunchCounts["private-path"] = 2;
source.Lists[0].Apps.Add(new AppEntry { Args = "private-argument" });
source.HiddenModules.Add("tools");
source.Panels.Add(new PanelLayout { IsMain = true, Modules = ModuleIds.All.Except(new[] {"media","tools"}).Reverse().ToList() });
source.Panels.Add(new PanelLayout { Modules = new() { "media" }, X = -100, Scale = 1.7, Vertical = true });
void Check(bool ok) { if (!ok) throw new Exception("Preset assertion failed"); }
// Upgrading legacy groups should preserve their launch behavior and give each independent display settings.
var groups = System.Text.Json.JsonSerializer.Deserialize<List<AppList>>("""[{"Name":"Dev","LaunchAll":true},{"Name":"Gaming"}]""")!;
Check(groups[0].ShowTileNames && !groups[0].ShowLiveGauges && groups[0].LaunchAll);
groups[0].Name = "AI";
groups[0].ShowTileNames = false;
groups[0].ShowLiveGauges = true;
var restored = System.Text.Json.JsonSerializer.Deserialize<List<AppList>>(System.Text.Json.JsonSerializer.Serialize(groups))!;
Check(restored[0].Name == "AI" && !restored[0].ShowTileNames && restored[0].ShowLiveGauges);
Check(restored[1].Name == "Gaming" && restored[1].ShowTileNames && !restored[1].ShowLiveGauges);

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
    Check(local.PopoutIconScale == (layout ? 125 : 100));
    Check(local.LiveDockIconSize == (layout ? 96 : 24) && local.MatchPinnedIconSize == layout);
    Check(DockPreset.Capture(local,theme,layout).Encode() == data);
    local.Panels.Clear();
    Check(preset.Encode() == data);
    before.Apply(local);
    Check(DockPreset.Capture(local).Encode() == before.Encode());
}
var valid = DockPreset.Capture(source).Encode();
var legacy = System.Text.Json.Nodes.JsonNode.Parse(valid)!;
var oldLayout = legacy["Layout"]!.AsObject();
oldLayout.Remove("PopoutIconScale");
oldLayout.Remove("LiveDockIconSize");
oldLayout.Remove("MatchPinnedIconSize");
var previous = DockPreset.Parse(legacy.ToJsonString()).Layout;
Check(previous.PopoutIconScale == 100);
Check(previous.LiveDockIconSize == 24 && !previous.MatchPinnedIconSize);
foreach (var bad in new[] { "{}", "null", "[]", valid.Replace("/1","/2"), valid.Replace("1.7","9.9"),
    valid.Replace("125,", "151,"), valid.Replace("125,", "49,"),
    valid.Replace("96,", "97,"), valid.Replace("96,", "23,"),
    valid.Replace("#DA8234","black"), valid.Replace("media","tools"), valid.Replace("media","unknown"),
    valid.Replace("Frosted","Invalid"), valid.Replace("1.3","0.1"), valid.Insert(1,"\"Lists\":[],") })
{
    try { DockPreset.Parse(bad); throw new Exception("Accepted invalid input"); }
    catch (InvalidDataException) {}
    catch (System.Text.Json.JsonException) {}
}
Console.WriteLine("Preset round trips, privacy, undo and invalid input checks passed.");

var global = new Settings();
var dev = groups[0];
Check(dev.HighlightPrimary && dev.UseGlobalIconScale && dev.EffectiveIconScale(global) == 100);
global.PopoutIconScale = 125;
dev.SetGlobalScaling(false, global);
Check(dev.ManualIconScale == 125);
dev.ManualIconScale = 75;
global.PopoutIconScale = 150;
Check(dev.EffectiveIconScale(global) == 75 && groups[1].EffectiveIconScale(global) == 150);
dev.SetGlobalScaling(true, global);
Check(dev.EffectiveIconScale(global) == 150);
var copy = System.Text.Json.JsonSerializer.Deserialize<AppList>(System.Text.Json.JsonSerializer.Serialize(dev))!;
copy.SetGlobalScaling(false, global);
Check(copy.EffectiveIconScale(global) == 75);
Check(PopoutLayout.BaseSize(0) == 24 && PopoutLayout.BaseSize(999) == 72);
for (int count = 0; count <= 50; count++)
{
    var group = new AppList();
    for (int i = 0; i < count; i++) group.Apps.Add(new AppEntry { Path = i.ToString() });
    group.PrimaryAppPath = (count - 1).ToString();
    var original = group.Apps.ToArray();
    foreach (bool highlight in new[] { true, false })
    {
        group.HighlightPrimary = highlight;
        for (int percent = 50; percent <= 150; percent++)
        {
            global.PopoutIconScale = percent;
            var plan = new PopoutLayout(group, global);
            var order = plan.DisplayOrder(group).ToArray();
            Check(order.Length == count && group.Apps.SequenceEqual(original));
            if (count > 0) Check(order[0] == (highlight ? original[^1] : original[0]));
            var occupied = new HashSet<(int,int)>();
            for (int i = 0; i < count; i++)
            {
                var c = plan.Cell(i);
                Check(c.Pixels == plan.Size * (highlight && i == 0 && count > 1 ? 2 : 1));
                for (int y = c.Row; y < c.Row + c.RowSpan; y++)
                    for (int x = c.Column; x < c.Column + c.ColumnSpan; x++)
                        Check(y < plan.Rows && x < plan.Columns && occupied.Add((y,x)));
            }
            if (highlight && count == 3)
            {
                Check(plan.Cell(0) == (0,0,2,2,2 * plan.Size));
                Check(plan.Cell(1) == (0,2,1,1,plan.Size));
                Check(plan.Cell(2) == (1,2,1,1,plan.Size));
            }
        }
    }
}
Console.WriteLine("Popout layout, scaling, ordering and inheritance checks passed.");

new NexusDock.Views.DockWindow().CheckScenes();
Console.WriteLine("LiveDock scene checks passed.");
