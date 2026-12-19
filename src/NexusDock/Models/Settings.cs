using System;
using System.Collections.Generic;

namespace NexusDock.Models
{
    public class AppEntry
    {
        public string Path { get; set; } = "";
        public string Args { get; set; } = "";
        public string Name { get; set; } = "";
    }

    public class AppList
    {
        public string Id { get; set; } = System.Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "New list";
        public string Glyph { get; set; } = "";
        public bool HighlightPrimary { get; set; } = true;
        public bool UseGlobalIconScale { get; set; } = true;
        // Null until the first override, so unlocking starts at the current global size.
        public int? ManualIconScale { get; set; }
        public int EffectiveIconScale(Settings settings) => PopoutLayout.ClampScale(
            UseGlobalIconScale ? settings.PopoutIconScale : ManualIconScale ?? settings.PopoutIconScale);
        public void SetGlobalScaling(bool follow, Settings settings)
        {
            if (!follow) ManualIconScale ??= settings.PopoutIconScale;
            UseGlobalIconScale = follow;
        }

        public bool ShowTileNames { get; set; } = true;
        public bool ShowLiveGauges { get; set; }
        public bool SyncLaunchColor { get; set; }
        public bool LaunchAll { get; set; }
        // Older lists only stored the effect name. Preserve that choice on upgrade.
        public string SceneMode { get; set; }
        public string EffectiveSceneMode() => SceneMode is "Keep" or "Custom" or "Global" ? SceneMode :
            string.IsNullOrWhiteSpace(Effect) ? "Global" : "Custom";
        public string Effect { get; set; } = "";
        public AppEntry Primary() => Apps.Find(a => string.Equals(a.Path, PrimaryAppPath, StringComparison.OrdinalIgnoreCase))
            ?? (Apps.Count > 0 ? Apps[0] : null);
        public string PrimaryAppPath { get; set; } = "";
        public bool UseAppIcon { get; set; }
        public string IconKey { get; set; } = "";
        public string SymbolColor { get; set; } = "Primary";
        public string TileColor { get; set; } = "Transparent";
        public List<AppEntry> Apps { get; set; } = new List<AppEntry>();
        // Optional time-of-day profile: the dock switches to this list when the hour enters the window.
        public int? ActiveFrom { get; set; }
        public int? ActiveTo { get; set; }
        // Context-aware dock: show this list while one of its apps (or a trigger app) is in front.
        public bool AutoContext { get; set; } = true;
        public List<string> TriggerApps { get; set; } = new List<string>(); // exe file names, e.g. "chrome.exe"
    }

    /// <summary>Popout tile positions and icon sizes in device-independent pixels.</summary>
    public readonly struct PopoutLayout
    {
        public const int MinScale = 50, MaxScale = 150;
        public static int ClampScale(int percent) => Math.Clamp(percent, MinScale, MaxScale);
        public static int BaseSize(int percent) => (int)Math.Round(48 * ClampScale(percent) / 100.0);
        public readonly int Size, Columns, Rows;
        public readonly bool Highlight;
        private readonly int _count;

        public PopoutLayout(AppList group, Settings settings)
        {
            _count = group.Apps.Count;
            Size = BaseSize(group.EffectiveIconScale(settings));
            Highlight = group.HighlightPrimary && _count > 1;
            Columns = Highlight ? (_count <= 3 ? 3 : 4) :
                _count switch { 0 or 1 => 1, 2 or 4 => 2, 3 or 5 or 6 => 3, _ => 4 };
            Rows = Highlight ? 2 + (Math.Max(0, _count - 1 - 2 * (Columns - 2)) + Columns - 1) / Columns
                : (_count + Columns - 1) / Columns;
        }

        // Highlighted groups present the primary first without reordering saved apps.
        public IEnumerable<AppEntry> DisplayOrder(AppList group)
        {
            var first = Highlight ? group.Primary() : null;
            if (first != null) yield return first;
            foreach (var app in group.Apps)
                if (app != first) yield return app;
        }

        public (int Row, int Column, int RowSpan, int ColumnSpan, int Pixels) Cell(int index)
        {
            if (!Highlight) return (index / Columns, index % Columns, 1, 1, Size);
            if (index == 0) return (0, 0, 2, 2, Size * 2);
            int n = index - 1, beside = 2 * (Columns - 2);
            if (n < beside) return (n % 2, 2 + n / 2, _count == 2 ? 2 : 1, 1, Size);
            n -= beside;
            return (2 + n / Columns, n % Columns, 1, 1, Size);
        }
    }

    /// <summary>A dock panel: the main dock or a floating one, holding modules in order.</summary>
    public class PanelLayout
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public bool IsMain { get; set; }
        public bool Vertical { get; set; }
        public double X { get; set; } = 200;   // floating panels only, in screen units (DIPs)
        public double Y { get; set; } = 200;
        public double Scale { get; set; } = 1.0;   // floating panels have their own size, 0.5 .. 2
        // Where the panel's visible edges sit, in screen pixels, and which corner it holds on to when its size
        // changes (a panel parked in the bottom-right corner stays flush there when the grip appears or it grows).
        public bool HasPx { get; set; }
        public int PxLeft { get; set; }
        public int PxTop { get; set; }
        public int PxRight { get; set; }
        public int PxBottom { get; set; }
        public bool AnchorRight { get; set; }
        public bool AnchorBottom { get; set; }
        public List<string> Modules { get; set; } = new List<string>();
    }

    public static class ModuleIds
    {
        public const string Gauges = "gauges", Tabs = "tabs", Apps = "apps", Media = "media", Running = "running",
            Connections = "connections", Downloads = "downloads", Tools = "tools", Start = "start";
        public static readonly string[] All = { Gauges, Tabs, Apps, Media, Running, Connections, Downloads, Tools, Start };
        public static string Title(string id) => id switch
        {
            Gauges => "Gauges", Tabs => "List tabs", Apps => "Apps", Media => "Media", Running => "Running apps",
            Connections => "Connections", Downloads => "Downloads", Tools => "Tools", Start => "Start", _ => id
        };
    }

    public class Settings
    {
        public const string TopListId = "top";

        // Appearance
        public string PrimaryColor { get; set; } = "#2EE6C9";
        public string AccentColor { get; set; } = "#FFD60A";
        public bool UseWallpaperColors { get; set; } = false;
        public double Tint { get; set; } = 0.30;          // 0.05 .. 0.85, darkness of the glass
        public int PopoutIconScale { get; set; } = 100;
        public int LiveDockIconSize { get; set; } = 24;
        public bool MatchPinnedIconSize { get; set; }
        public double IconSize { get; set; } = 44;        // 32 .. 64
        public bool Vertical { get; set; } = false;
        public string HorizontalEdge { get; set; } = "Bottom"; // Bottom | Top
        public string VerticalEdge { get; set; } = "Left";     // Left | Right
        /// <summary>Monitor for the main dock: "" = main monitor, "follow" = wherever the mouse is, else a device name like \\.\DISPLAY2.</summary>
        public string DockMonitor { get; set; } = "";
        /// <summary>True: the dock floats above other windows (and hides while a game is full screen).
        /// False: it's an ordinary window that apps can cover; it never hides for full-screen apps.</summary>
        public bool DockOnTop { get; set; } = true;
        /// <summary>Bring the dock to the front while the Alt+Tab switcher is open.</summary>
        public bool ShowOnAltTab { get; set; } = true;
        public bool EdgeGlow { get; set; } = true;        // kept so old settings files still load
        public string NeonMode { get; set; } = "Comet";  // Off | Solid | Comet | Flow | Rainbow
        public double NeonSpeed { get; set; } = 1.0;     // 0.3 .. 3
        public double NeonGlow { get; set; } = 0.35;     // 0 .. 1
        public bool NeonDefaultsV2 { get; set; } = false;
        public bool ShowMedia { get; set; } = true;
        public bool ShowAudio { get; set; } = true;
        public bool ShowConnections { get; set; } = true;
        public bool AnimateIcons { get; set; } = true;
        public string TaskManagerOpenAs { get; set; } = "Normal";
        public bool ShowLabels { get; set; } = false;
        public double DockScale { get; set; } = 1.0;      // whole dock, 0.7 .. 1.5
        public bool ShowRunningApps { get; set; } = true;
        /// <summary>Also list apps running in the background with no open window (tray apps like Discord or Steam when closed to tray).</summary>
        public bool RunningShowBackground { get; set; } = false;
        /// <summary>Live thumbnails of an app's open windows when you hover it (pinned or running).</summary>
        public bool ShowWindowPreviews { get; set; } = true;
        public bool ShowTaskManager { get; set; } = true;
        public bool ShowPower { get; set; } = false;
        // Every shortcut in Tools can be switched off. Command Prompt and PowerShell open normally, as
        // administrator, or ask each time ("Normal" | "Admin" | "Ask").
        public bool ShowExplorer { get; set; } = true;
        public bool ShowAllApps { get; set; } = true;
        public bool ShowRotate { get; set; } = true;
        public bool ShowPcCare { get; set; } = true;
        public bool ShowCmd { get; set; } = false;
        public bool ShowPowerShell { get; set; } = false;
        public string CmdOpenAs { get; set; } = "Ask";
        public string PowerShellOpenAs { get; set; } = "Ask";
        public bool ShowStart { get; set; } = true;
        public bool LiveDock { get; set; } = true;
        public bool ContextAware { get; set; } = true;
        public List<PanelLayout> Panels { get; set; } = new List<PanelLayout>();
        public List<string> HiddenModules { get; set; } = new List<string>();
        public bool ShowDownloads { get; set; } = true;
        public bool DownloadPulse { get; set; } = true;
        public DateTime DownloadsSeen { get; set; } = DateTime.Now;

        // Taskbar
        public bool AutoHideTaskbar { get; set; } = false;
        public bool KeepTaskbarHidden { get; set; } = false;

        // Alerts
        public bool AlertsEnabled { get; set; } = true;
        public double CpuLimit { get; set; } = 85;
        public double GpuLimit { get; set; } = 85;
        public double RamLimit { get; set; } = 90; // percent used

        // Game mode
        public bool GameModeEnabled { get; set; } = true;
        public bool GameOverlay { get; set; } = true;
        public string OverlayCorner { get; set; } = "TopRight";

        // SignalRGB
        public bool SignalRgbEnabled { get; set; } = false;
        public bool SignalRgbLightsAddonOffered { get; set; } = false;
        public bool ZoneEdge { get; set; } = true;
        /// <summary>SignalRGB colors the whole glass in the Frosted neon style (needs add-on 1.2.0).</summary>
        public bool ZoneGlass { get; set; } = true;
        /// <summary>Dock build that last offered to update the SignalRGB add-on (so it asks once per version).</summary>
        public int AddonUpdateOffered { get; set; }
        public bool PawnIoOffered { get; set; }   // asked once per PC whether to install PawnIO for the CPU temperature
        /// <summary>"Glass" (frosted acrylic + neon border), "Frosted" (the whole glass glows) or "Flat" (built into the wallpaper).</summary>
        public string DockStyle { get; set; } = "Glass";
        /// <summary>Frosted neon: how strongly the colors fill the glass (0.1 to 0.9).</summary>
        public double FrostStrength { get; set; } = 0.55;
        /// <summary>Frosted neon: how much neighbouring colors melt together (0 to 8).</summary>
        public int FrostSoftness { get; set; } = 3;
        /// <summary>Flat: opacity of the wallpaper-colored panel (0.1 to 0.9).</summary>
        public double FlatOpacity { get; set; } = 0.55;
        public bool ZoneUnderglow { get; set; } = true;
        public bool ZoneRings { get; set; } = false;
        public string GameEffect { get; set; } = "";
        public string AlertEffect { get; set; } = "";
        public string NormalEffect { get; set; } = "";

        // Apps
        public List<AppList> Lists { get; set; } = new List<AppList>();
        public string ActiveList { get; set; } = TopListId;
        public Dictionary<string, int> LaunchCounts { get; set; } = new Dictionary<string, int>();
        public List<string> HiddenFromTop { get; set; } = new List<string>();
        /// <summary>Order you dragged Top used into (app keys). Empty = sorted by how often you use them.</summary>
        public List<string> TopOrder { get; set; } = new List<string>();
        public bool Seeded { get; set; } = false;
        public int TopCount { get; set; } = 10;

        // PC care
        public bool ScanLeftovers { get; set; } = true;

        // Startup
        public bool StartWithWindows { get; set; } = false;
        public bool AutoUpdateCheck { get; set; } = true;
        public int SkippedBuild { get; set; } = 0;

        public static Settings CreateDefault()
        {
            var s = new Settings();
            s.Lists.Add(new AppList { Name = "Gaming", IconKey = "Gaming/Swords", Glyph = "" });
            s.Lists.Add(new AppList { Name = "Dev", IconKey = "Dev/Code", Glyph = "" });
            s.Lists.Add(new AppList { Name = "Create", IconKey = "Create/Pen", Glyph = "" });
            return s;
        }
    }
}
