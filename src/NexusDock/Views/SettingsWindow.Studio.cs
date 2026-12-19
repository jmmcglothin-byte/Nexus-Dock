using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using NexusDock.Models;
using NexusDock.Services;
using Microsoft.Win32;

namespace NexusDock.Views;

public partial class SettingsWindow
{
    private static readonly Brush Mint = new SolidColorBrush(Color.FromRgb(114, 242, 219));
    private readonly Border _preview = new() { Margin = new Thickness(22, 18, 22, 0),
        Background = new SolidColorBrush(Color.FromRgb(6, 14, 23)), CornerRadius = new CornerRadius(10),
        Padding = new Thickness(16, 12, 16, 12), BorderBrush = Ui.Line, BorderThickness = new Thickness(1) };
    private DockPreset _pending, _undo;
    private Settings _draft;
    private int _step;

    // Mirror the actual WPF visuals without creating extra dock windows, timers or sensor clients.
    private void Preview()
    {
        _preview.Child = null;
        _preview.Visibility = _page is "Studio" or "Appearance"
            ? Visibility.Visible : Visibility.Collapsed;
        if (_preview.Visibility != Visibility.Visible) return;
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = "LIVE PREVIEW", FontSize = 11, Foreground = Mint,
            FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,0,0,8) });
        var panels = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
        void Mirror(Visual source) => panels.Children.Add(new Rectangle
        {
            Height = S.Vertical ? 108 : 70, Margin = new Thickness(2),
            Fill = new VisualBrush(source) { Stretch = Stretch.Uniform, AutoLayoutContent = false }
        });
        if (S.Panels.Any(p => p.IsMain && p.Modules.Count > 0)) Mirror(_dock.Root);
        foreach (var f in _dock.FloatingPanels) if (f.Content is Visual visual) Mirror(visual);
        content.Children.Add(panels);
        _preview.Child = content;
    }

    private void Actions(params (string Label, Action Run)[] actions)
    {
        var row = new WrapPanel { Margin = new Thickness(-4,6,0,4) };
        foreach (var item in actions)
        {
            var button = Ui.Button(item.Label, row.Children.Count == 0 ? Mint : Ui.Line);
            button.Click += (_, _) =>
            {
                try { item.Run(); }
                catch (Exception e) { MessageBox.Show(this, e.Message, "SpectraDock", MessageBoxButton.OK, MessageBoxImage.Warning); }
            };
            row.Children.Add(button);
        }
        _root.Children.Add(row);
    }

    private static readonly (string Name, string Body, string Primary, string Accent)[] Styles =
    {
        ("Lagoon", "Glass", "#2EE6C9", "#FFD60A"),
        ("Aurora", "Frosted", "#7DB4FF", "#DF76FF"),
        ("Ember", "Frosted", "#FF865E", "#FFDD85"),
        ("Slate", "Flat", "#C9DAEA", "#70CBFF")
    };

    private void Palettes(Action<Settings> choose)
    {
        var row = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(-3,8,-3,6) };
        foreach (var style in Styles)
        {
            var b = Ui.Button(style.Name);
            b.Padding = new Thickness(4,9,4,9);
            var tile = new StackPanel { Width = 72 };
            tile.Children.Add(new Border { Height = 20, CornerRadius = new CornerRadius(5),
                Background = new LinearGradientBrush(DockWindow.ParseColor(style.Primary, Colors.White),
                    DockWindow.ParseColor(style.Accent, Colors.White), 15) });
            tile.Children.Add(new TextBlock { Text = style.Name, Margin = new Thickness(0,6,0,0), FontWeight = FontWeights.SemiBold });
            tile.Children.Add(new TextBlock { Text = style.Body, Foreground = Ui.Dim, FontSize = 11 });
            b.Content = tile;
            b.Click += (_, _) =>
            {
                var draft = new Settings { DockStyle = style.Body, PrimaryColor = style.Primary, AccentColor = style.Accent };
                choose(draft);
            };
            row.Children.Add(b);
        }
        _root.Children.Add(row);
    }

    private static void Palette(Settings target, Settings sample)
    {
        target.PrimaryColor = sample.PrimaryColor;
        target.AccentColor = sample.AccentColor;
        target.DockStyle = sample.DockStyle;
        target.UseWallpaperColors = false;
    }

    private void Summary(Settings s)
    {
        var main = s.Panels.First(p => p.IsMain);
        var edge = s.Vertical ? s.VerticalEdge : s.HorizontalEdge;
        var colors = new LinearGradientBrush(DockWindow.ParseColor(s.PrimaryColor, Colors.White),
            DockWindow.ParseColor(s.AccentColor, Colors.White), 0);
        _root.Children.Add(new Border { Background = colors, CornerRadius = new CornerRadius(6), Height = 12, Margin = new Thickness(0,8,0,4) });
        Hint($"{s.DockStyle}   ·   {edge}   ·   {s.DockScale:P0}   ·   {s.IconSize:0} px pinned icons   ·   Popouts {s.PopoutIconScale}%");
        Hint("Main dock   " + (main.Modules.Count == 0 ? "Empty" : string.Join("  ·  ", main.Modules.Select(ModuleIds.Title))));
        foreach (var f in s.Panels.Where(p => !p.IsMain))
            Hint((f.Vertical ? "Vertical panel   " : "Horizontal panel   ") + string.Join("  ·  ", f.Modules.Select(ModuleIds.Title)));
        if (s.HiddenModules.Count > 0) Hint("Hidden   " + string.Join("  ·  ", s.HiddenModules.Select(ModuleIds.Title)));
        if (s.SignalRgbEnabled && s.ZoneGlass) Hint("SignalRGB controls the glass. The palette appears when the scene stops.");
        if (s.UseWallpaperColors) Hint("Wallpaper colors override the saved palette.");
    }

    private void Studio()
    {
        Section("Themes & presets");
        if (_pending != null)
        {
            Hint("The live preview above shows your current dock. Review the incoming " + _pending.Kind.ToLowerInvariant() + " below.");
            var sample = new Settings { SignalRgbEnabled = S.SignalRgbEnabled };
            DockPreset.Capture(S).Apply(sample);
            _pending.Apply(sample);
            Summary(sample);
            Actions(("Apply preset", () => Commit(_pending)), ("Cancel", () => { _pending = null; Rebuild(); }));
            return;
        }
        Hint("Choosing a theme changes the palette and surface and turns off wallpaper colors. SignalRGB stays connected if already enabled.");
        Palettes(sample =>
        {
            var draft = new Settings();
            DockPreset.Capture(S, true, false).Apply(draft);
            Palette(draft, sample);
            Commit(DockPreset.Capture(draft, true, false));
        });
        if (_undo != null) Actions(("Undo last design change", () =>
        {
            var previous = _undo;
            Commit(previous);
            _undo = null;
            Rebuild();
        }));
        Actions(("Customize lighting", () => ShowPage("Appearance")), ("Arrange modules", () => ShowPage("Modules")));
        Section("Share a preset");
        Hint("Themes include colors, lighting zones and glass effects. Layouts include module order, floating panels, placement, icon sizes and pinned labels. Apps, usage history and monitor selection stay local.");
        Actions(("Export theme", () => ExportPreset(true,false)), ("Export layout", () => ExportPreset(false,true)),
            ("Export both", () => ExportPreset(true,true)));
        Actions(("Import preset…", ImportPreset), ("Personal backups…", () => ShowPage("General")));
    }

    private const string Filter = "SpectraDock preset (*.spectradock)|*.spectradock";
    private void ExportPreset(bool theme, bool layout)
    {
        var preset = DockPreset.Capture(S,theme,layout);
        var dialog = new SaveFileDialog { Filter = Filter, DefaultExt = ".spectradock", FileName = preset.Kind + ".spectradock" };
        if (dialog.ShowDialog(this) == true) System.IO.File.WriteAllText(dialog.FileName, preset.Encode());
    }

    private void ImportPreset()
    {
        var dialog = new OpenFileDialog { Filter = Filter };
        if (dialog.ShowDialog(this) != true) return;
        using var stream = dialog.OpenFile();
        if (stream.Length > 65536) throw new System.IO.InvalidDataException("Preset exceeds 64 KB.");
        using var reader = new System.IO.StreamReader(stream);
        _pending = DockPreset.Parse(reader.ReadToEnd());
        Rebuild();
    }

    private void Commit(DockPreset preset)
    {
        var before = DockPreset.Capture(S, preset.Theme != null, preset.Layout != null);
        try
        {
            preset.Apply(S);
            _dock.ApplySettings();
            _dock.SaveSettings();
        }
        catch
        {
            before.Apply(S);
            _dock.ApplySettings();
            _dock.SaveSettings();
            throw;
        }
        _undo = before;
        _pending = null;
        ShowPage("Studio");
    }

    private void Welcome()
    {
        if (_draft == null)
        {
            _draft = new Settings { SignalRgbEnabled = S.SignalRgbEnabled };
            DockPreset.Capture(S).Apply(_draft);
        }
        var draft = _draft;
        Hint($"QUICK SETUP     /     {_step+1} OF 3");
        _root.Children.Add(new ProgressBar { Value = _step+1, Maximum = 3, Height = 3, Foreground = Mint });
        if (_step == 0)
        {
            Section("Make SpectraDock yours");
            Hint("Choose a starting theme or keep your current design. Nothing changes until you select Finish.");
            Palettes(sample => { Palette(draft, sample); Rebuild(); });
        }
        else if (_step == 1)
        {
            Section("Choose a screen edge");
            Pills("Placement", new[] { "Bottom", "Top", "Left", "Right" }, draft.Vertical ? draft.VerticalEdge : draft.HorizontalEdge,
                v => { draft.Vertical = v is "Left" or "Right"; if (draft.Vertical) draft.VerticalEdge = v; else draft.HorizontalEdge = v; Rebuild(); });
            SliderRow("Dock size",70,150,draft.DockScale*100,v => $"{v:0}%",v => draft.DockScale=v/100);
        }
        else
        {
            Section("Choose your modules");
            Hint("Move or detach modules later in Edit layout. Ctrl+Alt+D toggles the dock.");
            foreach (string id in ModuleIds.All)
            {
                Toggle(ModuleIds.Title(id), !draft.HiddenModules.Contains(id), on =>
                {
                    if (on)
                    {
                        draft.HiddenModules.Remove(id);
                        draft.Panels.First(p => p.IsMain).Modules.Add(id);
                    }
                    else
                    {
                        foreach (var p in draft.Panels) p.Modules.Remove(id);
                        draft.HiddenModules.Add(id);
                    }
                    Rebuild();
                });
            }
        }
        if (_step != 1) Summary(draft);
        Actions((_step == 2 ? "Finish" : "Next", () =>
        {
            if (_step < 2) { _step++; Rebuild(); return; }
            if (draft.HiddenModules.Count == ModuleIds.All.Length) throw new InvalidOperationException("Choose at least one module.");
            SettingsStore.NormalizeLayout(draft);
            Commit(DockPreset.Capture(draft));
        }), (_step == 0 ? "Skip setup" : "Back", () => { if (_step == 0) ShowPage("Studio"); else { _step--; Rebuild(); } }),
            ("Cancel", Close));
    }
}
