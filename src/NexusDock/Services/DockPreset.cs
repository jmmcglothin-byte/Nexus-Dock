using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using NexusDock.Models;

namespace NexusDock.Services;

internal sealed class DockPreset
{
    public required string Format { get; init; }
    public ThemeData Theme { get; init; }
    public LayoutData Layout { get; init; }
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 12
    };
    [JsonIgnore] public string Kind => Theme == null ? "Layout" : Layout == null ? "Theme" : "Theme and layout";
    public static DockPreset Capture(Settings s, bool theme = true, bool layout = true) =>
        Parse(JsonSerializer.Serialize(new DockPreset
        {
            Format = "SpectraDock/1",
            Theme = theme ? ThemeData.From(s) : null,
            Layout = layout ? LayoutData.From(s) : null
        }, Options));

    public string Encode() => JsonSerializer.Serialize(this, Options);
    public static DockPreset Parse(string json)
    {
        var p = JsonSerializer.Deserialize<DockPreset>(json, Options);
        Require(p?.Format == "SpectraDock/1" && (p.Theme != null || p.Layout != null));
        if (p.Theme is { } t)
        {
            foreach (var c in new[] { t.PrimaryColor, t.AccentColor })
                Require(c != null && Regex.IsMatch(c, @"^#[a-fA-F0-9]{6}\z"));
            Require(t.DockStyle is "Glass" or "Frosted" or "Flat");
            Require(t.NeonMode is "Comet" or "Flow" or "Solid" or "Rainbow" or "Off");
            Require(t.Tint is >= .05 and <= .85 && t.NeonSpeed is >= .3 and <= 3 &&
                t.NeonGlow is >= 0 and <= 1 && t.FrostSoftness is >= 0 and <= 8 &&
                t.FrostStrength is >= .1 and <= .9 && t.FlatOpacity is >= .1 and <= .9);
        }
        if (p.Layout is { } l)
        {
            Require(l.HorizontalEdge is "Top" or "Bottom" && l.VerticalEdge is "Left" or "Right");
            Require(l.PopoutIconScale == PopoutLayout.ClampScale(l.PopoutIconScale));
            Require(l.LiveDockIconSize is >= 24 and <= 96);
            Require(l.IconSize is >= 32 and <= 64 && l.DockScale is >= .7 and <= 1.5);
            Require(l.Panels is { Count: > 0 and <= 10 } && l.HiddenModules != null);
            var ids = new HashSet<string>();
            foreach (var a in l.Panels)
            {
                Require(a?.Modules != null && (a.IsMain || a.Modules.Count > 0) &&
                    Guid.TryParse(a.Id, out _) && ids.Add(a.Id) && a.Scale is >= .5 and <= 2);
                foreach (double v in new double[] { a.X, a.Y, a.PxLeft, a.PxTop, a.PxRight, a.PxBottom })
                    Require(Math.Abs(v) < 1000000);
            }
            Require(l.Panels.Count(a => a.IsMain) == 1);
            var modules = l.Panels.SelectMany(a => a.Modules).Concat(l.HiddenModules).ToArray();
            Require(modules.Length == ModuleIds.All.Length && new HashSet<string>(modules).SetEquals(ModuleIds.All));
        }
        return p;
    }
    private static void Require(bool valid)
    {
        if (!valid) throw new InvalidDataException("Invalid or incompatible SpectraDock preset. Use General for full backups.");
    }
    public void Apply(Settings s)
    {
        Theme?.Apply(s);
        if (Theme != null) s.NeonDefaultsV2 = true;
        if (Layout != null) Parse(Encode()).Layout.Apply(s);
    }
    internal sealed class ThemeData
    {
        public required string PrimaryColor { get; init; }
        public required string AccentColor { get; init; }
        public required bool UseWallpaperColors { get; init; }
        public required string DockStyle { get; init; }
        public required double Tint { get; init; }
        public required double FrostStrength { get; init; }
        public required int FrostSoftness { get; init; }
        public required double FlatOpacity { get; init; }
        public required string NeonMode { get; init; }
        public required double NeonGlow { get; init; }
        public required double NeonSpeed { get; init; }
        public required bool ZoneEdge { get; init; }
        public required bool ZoneGlass { get; init; }
        public required bool ZoneRings { get; init; }
        public required bool ZoneUnderglow { get; init; }
        public static ThemeData From(Settings s) => new()
        {
            PrimaryColor = s.PrimaryColor,
            AccentColor = s.AccentColor,
            UseWallpaperColors = s.UseWallpaperColors,
            DockStyle = s.DockStyle,
            Tint = s.Tint,
            FrostStrength = s.FrostStrength,
            FrostSoftness = s.FrostSoftness,
            FlatOpacity = s.FlatOpacity,
            NeonMode = s.NeonMode,
            NeonGlow = s.NeonGlow,
            NeonSpeed = s.NeonSpeed,
            ZoneEdge = s.ZoneEdge,
            ZoneGlass = s.ZoneGlass,
            ZoneRings = s.ZoneRings,
            ZoneUnderglow = s.ZoneUnderglow,
        };
        public void Apply(Settings s)
        {
            s.PrimaryColor = PrimaryColor;
            s.AccentColor = AccentColor;
            s.UseWallpaperColors = UseWallpaperColors;
            s.DockStyle = DockStyle;
            s.Tint = Tint;
            s.FrostStrength = FrostStrength;
            s.FrostSoftness = FrostSoftness;
            s.FlatOpacity = FlatOpacity;
            s.NeonMode = NeonMode;
            s.NeonGlow = NeonGlow;
            s.NeonSpeed = NeonSpeed;
            s.ZoneEdge = ZoneEdge;
            s.ZoneGlass = ZoneGlass;
            s.ZoneRings = ZoneRings;
            s.ZoneUnderglow = ZoneUnderglow;
        }
    }
    internal sealed class LayoutData
    {
        public required bool Vertical { get; init; }
        public required string VerticalEdge { get; init; }
        public required string HorizontalEdge { get; init; }
        public required double DockScale { get; init; }
        public int PopoutIconScale { get; init; } = 100;
        public int LiveDockIconSize { get; init; } = 24;
        public bool MatchPinnedIconSize { get; init; }
        public required double IconSize { get; init; }
        public required bool ShowLabels { get; init; }
        public required List<PanelLayout> Panels { get; init; }
        public required List<string> HiddenModules { get; init; }
        public static LayoutData From(Settings s) => new()
        {
            Vertical = s.Vertical,
            VerticalEdge = s.VerticalEdge,
            HorizontalEdge = s.HorizontalEdge,
            DockScale = s.DockScale,
            IconSize = s.IconSize,
            PopoutIconScale = s.PopoutIconScale,
            LiveDockIconSize = s.LiveDockIconSize,
            MatchPinnedIconSize = s.MatchPinnedIconSize,
            ShowLabels = s.ShowLabels,
            Panels = s.Panels,
            HiddenModules = s.HiddenModules,
        };
        public void Apply(Settings s)
        {
            s.Vertical = Vertical;
            s.VerticalEdge = VerticalEdge;
            s.HorizontalEdge = HorizontalEdge;
            s.DockScale = DockScale;
            s.IconSize = IconSize;
            s.PopoutIconScale = PopoutIconScale;
            s.LiveDockIconSize = LiveDockIconSize;
            s.MatchPinnedIconSize = MatchPinnedIconSize;
            s.ShowLabels = ShowLabels;
            s.Panels = Panels;
            s.HiddenModules = HiddenModules;
        }
    }
}
