using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using NexusDock.Interop;
using NexusDock.Models;
using NexusDock.Services;
using WinForms = System.Windows.Forms;

namespace NexusDock.Views
{
    /// <summary>Dock settings. Every change applies immediately and is saved.</summary>
    public partial class SettingsWindow : Window
    {
        private readonly DockWindow _dock;
        private Settings S => _dock.S;
        private readonly StackPanel _root = new StackPanel { Margin = new Thickness(22, 14, 22, 22) };
        private readonly DispatcherTimer _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private TextBlock _srgbStatus, _sensorStatus;

        private static readonly string[] GlyphChoices =
            { "", "", "", "", "", "", "", "", "", "" };

        public SettingsWindow(DockWindow dock)
        {
            _dock = dock;
            Title = "SpectraDock settings · " + Log.BuildLabel;
            Width = Math.Min(940, SystemParameters.WorkArea.Width);
            Height = Math.Min(820, SystemParameters.WorkArea.Height);
            MinWidth = Math.Min(740, SystemParameters.WorkArea.Width);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Foreground = Ui.Text;
            FontFamily = Ui.Font;
            FontSize = 13;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            Background = new SolidColorBrush(Color.FromArgb(226, 12, 21, 30));
            Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/NexusDock.ico"));
            // Sidebar of pages (one per module and topic) + the selected page.
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 200, MaxWidth = 300 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _nav = new StackPanel { Margin = new Thickness(10, 14, 6, 14) };
            var navScroll = new ScrollViewer { Content = _nav, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)) };
            var pageScroll = new ScrollViewer { Content = _root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            Grid.SetColumn(pageScroll, 1);
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition());
            Grid.SetRowSpan(navScroll, 2);
            Grid.SetRow(pageScroll, 1);
            Grid.SetColumn(_preview, 1);
            grid.Children.Add(_preview);
            grid.Children.Add(navScroll);
            grid.Children.Add(pageScroll);
            Content = grid;
            SourceInitialized += OnSourceInitialized;
            Closed += (s, e) => { _statusTimer.Stop(); _preview.Child = null; };
            _statusTimer.Tick += (s, e) => RefreshStatus();
            Build();
            _statusTimer.Start();
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (Environment.OSVersion.Version.Build >= 22621)
            {
                HwndSource.FromHwnd(hwnd).CompositionTarget.BackgroundColor = Colors.Transparent;
                var m = new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                Native.DwmExtendFrameIntoClientArea(hwnd, ref m);
                Ui.Glass(this, true);
            }
            else
            {
                Background = Ui.Panel;
                Ui.Glass(this, false);
            }
        }

        private void Changed(bool lists = false)
        {
            _dock.SaveSettings();
            _dock.ApplySettings();
            if (lists) { _dock.RebuildTabs(); _dock.RebuildApps(); }
        }

        private void Rebuild()
        {
            var pageScroll = (Content as Grid)?.Children.OfType<ScrollViewer>().LastOrDefault();
            double offset = pageScroll?.VerticalOffset ?? 0;
            _root.Children.Clear();
            Build();
            Dispatcher.BeginInvoke(new Action(() => pageScroll?.ScrollToVerticalOffset(offset)), DispatcherPriority.Loaded);
        }

        // =====================================================================

        // Sidebar: "#" entries are headings.
        private static readonly (string key, string title, string glyph)[] PageList =
        {
            ("#", "SpectraDock", ""),
            ("Welcome", "Quick setup", "\uE768"), ("Studio", "Themes and layouts", "\uE771"),
            ("#", "Dock", ""),
            ("Layout", "Layout and position", "\uF0E2"), ("Appearance", "Look, lights and SignalRGB", "\uE790"),
            ("#", "Modules", ""),
            ("Gauges", "Gauges and alerts", "\uE9D9"), ("Apps", "Apps and lists", "\uE71D"), ("Running", "Running apps", "\uE737"),
            ("Media", "Media", "\uE8D6"), ("Connections", "Connections", "\uE701"), ("Downloads", "Downloads", "\uE896"),
            ("Tools", "Tools and Start", "\uE90F"),
            ("#", "System", ""),
            ("Taskbar", "Windows taskbar", "\uE75B"), ("Game", "Game mode", "\uE7FC"),
            ("PcCare", "PC care", "\uE90F"),
            ("#", "General", ""),
            ("General", "General", "\uE713")
        };
        private string _page = "Studio";

        /// <summary>Jumps to a page (by its key in the sidebar list).</summary>
        public void ShowPage(string key)
        {
            if (!PageList.Any(p => p.key == key)) return;
            _page = key;
            (Content as Grid)?.Children.OfType<ScrollViewer>().LastOrDefault()?.ScrollToTop();
            if (_nav == null) return;
            _root.Children.Clear();
            Build();
        }
        private StackPanel _nav;

        private void Build()
        {
            BuildNav();
            Preview();
            if (_page != "Welcome") { _step = 0; _draft = null; }
            if (_page != "Studio") _pending = null;
            switch (_page)
            {
                case "Studio": Studio(); break;
                case "Welcome": Welcome(); break;
                case "Layout": PageLayout(); break;
                case "Appearance": PageAppearance(); break;
                case "Gauges": PageGauges(); break;
                case "Apps": PageApps(); break;
                case "Running": PageRunning(); break;
                case "Media": PageMedia(); break;
                case "Connections": PageConnections(); break;
                case "Downloads": PageDownloads(); break;
                case "Tools": PageTools(); break;
                case "Taskbar": PageTaskbar(); break;
                case "Game": PageGame(); break;
                case "PcCare": PagePcCare(); break;
                default: PageGeneral(); break;
            }
        }

        private void BuildNav()
        {
            if (_nav == null) return;
            _nav.Children.Clear();
            foreach (var (key, title, glyph) in PageList)
            {
                if (key == "#")
                {
                    _nav.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold,
                        Foreground = Ui.Dim, Margin = new Thickness(10, _nav.Children.Count == 0 ? 2 : 14, 0, 4) });
                    continue;
                }
                var k = key;
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new TextBlock { Text = glyph, FontFamily = Ui.Glyphs, FontSize = 14, Width = 24, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 240 });
                var b = Ui.Button("");
                b.Content = row;
                b.HorizontalAlignment = HorizontalAlignment.Stretch;
                b.HorizontalContentAlignment = HorizontalAlignment.Left;
                b.Margin = new Thickness(0, 1, 0, 1);
                b.Padding = new Thickness(10, 6, 10, 6);
                if (k == _page)
                {
                    b.FontWeight = FontWeights.SemiBold;
                    b.Background = new SolidColorBrush(Color.FromArgb(25, 46, 230, 201));
                }
                b.BorderBrush = k == _page ? new SolidColorBrush(Color.FromArgb(110, 46, 230, 201)) : Brushes.Transparent;
                b.Foreground = k == _page ? new SolidColorBrush(Color.FromRgb(124, 250, 226)) : Ui.Text;
                b.Click += (s, e) => { _page = k; _root.Children.Clear(); Build(); (Content as Grid)?.Children.OfType<ScrollViewer>().LastOrDefault()?.ScrollToTop(); };
                _nav.Children.Add(b);
            }
            // Support the developer.
            var coffee = Ui.Button("");
            var cRow = new StackPanel { Orientation = Orientation.Horizontal };
            cRow.Children.Add(new TextBlock { Text = "\u2615", FontFamily = new FontFamily("Segoe UI Emoji"), FontSize = 14, Width = 24, VerticalAlignment = VerticalAlignment.Center });
            cRow.Children.Add(new TextBlock { Text = "Buy me a coffee", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold });
            coffee.Content = cRow;
            coffee.HorizontalAlignment = HorizontalAlignment.Stretch;
            coffee.HorizontalContentAlignment = HorizontalAlignment.Left;
            coffee.Margin = new Thickness(0, 18, 0, 1);
            coffee.Padding = new Thickness(10, 7, 10, 7);
            coffee.Foreground = new SolidColorBrush(Color.FromRgb(255, 214, 10));
            coffee.Background = new SolidColorBrush(Color.FromArgb(0x1A, 255, 214, 10));
            coffee.BorderBrush = new SolidColorBrush(Color.FromRgb(255, 214, 10));
            coffee.ToolTip = "Enjoying SpectraDock? Support it on PayPal.";
            coffee.Click += (s, e) => UpdateService.OpenCoffee();
            _nav.Children.Add(coffee);
        }

        /// <summary>Where this module lives (main dock, a floating panel, or hidden), with quick actions and the panel's own size.</summary>
        /// <summary>One switch to show or hide the module, then where it lives (main dock or a floating panel) and,
        /// for a floating panel, its size.</summary>
        private void ModulePlacement(string id, string label = null)
        {
            var panel = S.Panels.FirstOrDefault(p => p.Modules.Contains(id));
            bool shown = panel != null;
            Toggle(label ?? $"Show {ModuleIds.Title(id).ToLowerInvariant()}", shown, v =>
            {
                if (v) _dock.ShowModule(id); else _dock.HideModule(id);
                Rebuild();
            });
            if (!shown) return;
            string where = panel.IsMain ? "In the main dock" : "In a floating panel" + (panel.Modules.Count > 1 ? $" with {panel.Modules.Count - 1} other module(s)" : "");
            var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            row.Children.Add(new TextBlock { Text = where, Foreground = Ui.Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            var move = Ui.Button(panel.IsMain ? "Detach into its own panel" : "Move back to the main dock");
            move.Click += (s, e) => { if (panel.IsMain) _dock.DetachModule(id); else _dock.ReturnModule(id); Rebuild(); };
            row.Children.Add(move);
            _root.Children.Add(row);
            if (!panel.IsMain)
                SliderRow("Size of its panel", 50, 200, Math.Round(panel.Scale * 100), v => $"{v:0}%", v => { panel.Scale = v / 100; _dock.LayoutChanged(); });
        }

        /// <summary>A smaller heading inside a page.</summary>
        private void SubSection(string title)
        {
            _root.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(46, 230, 201)), Margin = new Thickness(0, 16, 0, 2) });
        }

        private void PageLayout()
        {
            Section("Layout and position");

            SubSection("Modules");
            Hint("Every area of the dock is a module. In edit mode, drag a module to reorder it, drop it on the desktop to give it its own floating panel, or drop it onto another panel to combine them. Each module's own page has a switch to show or hide it.");
            var layoutButtons = new WrapPanel();
            var edit = Ui.Button("Edit layout");
            edit.Click += (s, e) => { _dock.SetEditMode(true); };
            var resetLayout = Ui.Button("Reset layout");
            resetLayout.Click += (s, e) =>
            {
                if (MessageBox.Show(this, "Put every module back in the main dock in its original order?", "SpectraDock", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                { _dock.ResetLayout(); Rebuild(); }
            };
            layoutButtons.Children.Add(edit);
            layoutButtons.Children.Add(resetLayout);
            _root.Children.Add(layoutButtons);
            if (S.HiddenModules.Count > 0)
            {
                Hint("Hidden modules:");
                var hidden = new WrapPanel();
                foreach (var m in S.HiddenModules.ToList())
                {
                    var id = m;
                    var b = Ui.Button("Show " + ModuleIds.Title(id));
                    b.Click += (s, e) => { _dock.ShowModule(id); Rebuild(); };
                    hidden.Children.Add(b);
                }
                _root.Children.Add(hidden);
            }
            int floating = S.Panels.Count(p => !p.IsMain);
            if (floating > 0) Hint($"{floating} floating panel(s). In edit mode, use a panel's grip to move it, flip it, or send its modules back.");

            SubSection("Position");
            Pills("Direction", new[] { "Horizontal", "Vertical" }, S.Vertical ? "Vertical" : "Horizontal",
                v => { S.Vertical = v == "Vertical"; Changed(); Rebuild(); });
            if (S.Vertical) Pills("Sits at the", new[] { "Left", "Right" }, S.VerticalEdge, v => { S.VerticalEdge = v; Changed(); });
            else Pills("Sits at the", new[] { "Bottom", "Top" }, S.HorizontalEdge, v => { S.HorizontalEdge = v; Changed(); });
            SliderRow("Dock size", 70, 150, Math.Round(S.DockScale * 100), v => $"{v:0}%", v => { S.DockScale = v / 100; Changed(); });
            var monitors = Monitors.Choices();
            var ids = new System.Collections.Generic.List<string> { Monitors.Primary, Monitors.FollowMouse };
            ids.AddRange(monitors.Select(m => m.id));
            string current = ids.Contains(S.DockMonitor) ? S.DockMonitor : Monitors.Primary;
            Pills("Monitor", ids.ToArray(), current, v => { S.DockMonitor = v; _dock.SaveSettings(); _dock.ApplyMonitorChoice(); },
                v => v == Monitors.Primary ? "Main monitor" : v == Monitors.FollowMouse ? "Follow the mouse"
                    : monitors.First(m => m.id == v).label);
            Hint(monitors.Count > 1
                ? $"{monitors.Count} monitors found. \"Follow the mouse\" moves the dock to whichever monitor you're using. Floating panels can sit on any monitor."
                : "Only one monitor is connected right now. Plug in another and it shows up here.");

            SubSection("Window behavior");
            Toggle("Keep the dock on top of other windows", S.DockOnTop, v => { S.DockOnTop = v; Changed(); Rebuild(); },
                S.DockOnTop
                    ? "The dock floats over everything." + (S.GameModeEnabled ? " It hides while a game or app is full screen, and comes back afterwards." : " (Game mode is off, so it stays visible over full-screen apps too.)")
                    : "The dock sits behind your apps like a normal window and never disappears. Press Ctrl+Alt+D to bring it to the front, and again to hide it.");
            Toggle("Show the dock while Alt+Tab is open", S.ShowOnAltTab, v => { S.ShowOnAltTab = v; Changed(); },
                S.DockOnTop
                    ? "Brings the dock back during Alt+Tab if game mode has hidden it."
                    : "Hold Alt+Tab and the dock comes to the front; let go and it slips back behind the app you picked. (If you hid it with Ctrl+Alt+D, it stays hidden.)");
        }

        /// <summary>Grays out a setting that SignalRGB is controlling, and says so on hover.</summary>
        private static void Locked(UIElement row, bool locked, string why = "SignalRGB is controlling this. Change it under SignalRGB lights, above.")
        {
            if (!locked || row == null) return;
            row.IsEnabled = false;
            row.Opacity = 0.4;
            if (row is FrameworkElement fe) { fe.ToolTip = why; ToolTipService.SetShowOnDisabled(fe, true); }
        }

        private void PageAppearance()
        {
            Section("Look, lights and SignalRGB");
            bool srgb = S.SignalRgbEnabled, sBorder = srgb && S.ZoneEdge, sBody = srgb && S.ZoneGlass;
            string style = sBody ? "Frosted" : S.DockStyle;

            // SignalRGB first: what it controls decides which settings below are yours to change.
            SignalRgbSection();

            SubSection("Dock style");
            Locked(Pills("Style", new[] { "Glass", "Frosted", "Flat" }, style, v => { S.DockStyle = v; Changed(); Rebuild(); },
                v => v == "Frosted" ? "Frosted neon" : v), sBody, "SignalRGB lights the whole body, so the dock uses the Frosted neon glass. Change it under SignalRGB lights, above.");
            if (style == "Frosted")
            {
                SliderRow("Color strength", 10, 90, Math.Round(S.FrostStrength * 100), v => $"{v:0}%", v => { S.FrostStrength = v / 100; _dock.SaveSettings(); });
                SliderRow("Frost (softness)", 0, 8, S.FrostSoftness, v => $"{v:0}", v => { S.FrostSoftness = (int)Math.Round(v); _dock.SaveSettings(); });
                Hint(sBody
                    ? "SignalRGB lights the whole glass. While SignalRGB isn't running, it glows with your own colors instead."
                    : "The whole glass glows with your own colors: Rainbow neon gives a rainbow wave, any other style a slow wave between your two colors. To let SignalRGB light it, choose Whole body under SignalRGB lights.");
            }
            else if (style == "Flat")
            {
                SliderRow("Panel opacity", 10, 90, Math.Round(S.FlatOpacity * 100), v => $"{v:0}%", v => { S.FlatOpacity = v / 100; Changed(); });
                Hint("No blur, border or neon: a flat panel colored from the part of your wallpaper behind the dock, so it looks built into the desktop. App underglow and gauge rings still follow SignalRGB.");
            }

            SubSection("Colors and glass");
            ColorRow("Primary color", () => S.PrimaryColor, v => { S.PrimaryColor = v; Changed(); });
            ColorRow("Accent color", () => S.AccentColor, v => { S.AccentColor = v; Changed(); });
            Toggle("Match colors to my wallpaper", S.UseWallpaperColors, v => { S.UseWallpaperColors = v; Changed(); });
            Locked(SliderRow("Glass tint", 5, 85, S.Tint * 100, v => $"{v:0}%", v => { S.Tint = v / 100; Changed(); }),
                style != "Glass", style == "Flat" ? "Flat style uses Panel opacity instead." : "The Frosted neon glass uses Color strength instead.");

            SubSection("Neon border");
            if (style == "Flat") { Hint("Flat style has no neon border."); }
            else
            {
                string why = "SignalRGB is lighting the border. Change it under SignalRGB lights, above.";
                Locked(Pills("Style", new[] { "Off", "Solid", "Comet", "Flow", "Rainbow" }, S.NeonMode, v => { S.NeonMode = v; Changed(); }), sBorder, why);
                SliderRow("Glow strength", 0, 100, Math.Round(S.NeonGlow * 100), v => $"{v:0}%", v => { S.NeonGlow = v / 100; Changed(); });
                Locked(SliderRow("Color-shift speed", 1, 10, Math.Round(S.NeonSpeed / 0.3), v => $"{v:0}", v => { S.NeonSpeed = v * 0.3; Changed(); }), sBorder, why);
                Hint(sBorder
                    ? "SignalRGB is lighting the border; glow strength still sets how far its light spreads."
                    : "Comet runs a light around the border with a fading tail; Flow drifts between your two colors; Rainbow cycles every color. Glow strength 0 keeps just the thin line.");
            }
            Hint("App icon size and names are under Apps and lists.");
        }

        private void SignalRgbSection()
        {
            SubSection("SignalRGB");
            Toggle("SignalRGB control", S.SignalRgbEnabled, v => { S.SignalRgbEnabled = v; Changed(); Rebuild(); },
                "Turn this on, then use \"Add or update in SignalRGB\" once. The dock then appears under Devices in SignalRGB.");
            _srgbStatus = Hint("");
            RefreshStatus();
            if (!S.SignalRgbEnabled) return;
                var install = Ui.Button("Add or update in SignalRGB");
                install.HorizontalAlignment = HorizontalAlignment.Left;
                install.Click += (s, e) =>
                {
                    if (SignalRgbService.OpenAddonInstall())
                        MessageBox.Show(this, "SignalRGB will open and ask to install the SpectraDock add-on. Approve it, " +
                            "then \"SpectraDock\" appears under Devices. Place it on your layout like any other device.\n\n" +
                            "If SignalRGB doesn't open, add this under SignalRGB > Settings > Add-ons:\n" + SignalRgbService.AddonRepo,
                            "SpectraDock", MessageBoxButton.OK, MessageBoxImage.Information);
                    else install.Content = "Couldn't open SignalRGB. Is it installed?";
                };
                _root.Children.Add(install);

            string lights = S.ZoneEdge && S.ZoneGlass ? "Both" : S.ZoneEdge ? "Border" : S.ZoneGlass ? "Body" : "Neither";
            Pills("SignalRGB lights", new[] { "Border", "Body", "Both", "Neither" }, lights, v =>
            {
                S.ZoneEdge = v == "Border" || v == "Both";
                S.ZoneGlass = v == "Body" || v == "Both";
                Changed(); Rebuild();
            }, v => v == "Border" ? "Outside border" : v == "Body" ? "Whole body" : v);
            Hint("Whole body lights the entire glass, so the dock switches to the Frosted neon glass. Settings that would fight SignalRGB are grayed out below.");
            Toggle("Also light the app underglow", S.ZoneUnderglow, v => { S.ZoneUnderglow = v; Changed(); });
            Toggle("Also light the gauge rings", S.ZoneRings, v => { S.ZoneRings = v; Changed(); }, "Alerts always stay red so they're easy to spot.");
                Hint("Effects: pick from your library (needs SignalRGB Pro with SignalRGB open) or type the exact name. Leave blank to skip.");
                EffectRow("Effect while gaming", S.GameEffect, v => { S.GameEffect = v; _dock.SaveSettings(); });
                EffectRow("Effect during a heat alert", S.AlertEffect, v => { S.AlertEffect = v; _dock.SaveSettings(); });
                EffectRow("Go back to this effect", S.NormalEffect, v => { S.NormalEffect = v; _dock.SaveSettings(); });
                Hint("With SignalRGB Pro the dock remembers your current effect automatically; otherwise it switches back to the effect above.");
        }

        private void PageGauges()
        {
            Section("Gauges and alerts");
            ModulePlacement(ModuleIds.Gauges, "Show the gauges");

            bool needsPawn = !SensorHost.PawnIoInstalled() || _dock.LastSensors?.CpuNeedsPawnIo == true;
            if (needsPawn)
            {
                var note = Hint("⚠ The CPU temperature isn't reading yet: it needs the free PawnIO driver. Install it under Sensors below.");
                note.Foreground = new SolidColorBrush(Color.FromRgb(255, 214, 10));
            }

            SubSection("Alerts");
            Toggle("Thermal alerts", S.AlertsEnabled, v => { S.AlertsEnabled = v; Changed(); },
                "A gauge turns red and pulses when it passes its limit." + (S.SignalRgbEnabled ? " SignalRGB can also switch effect (Look, lights and SignalRGB)." : ""));
            SliderRow("CPU alert at", 60, 100, S.CpuLimit, v => $"{v:0}°C", v => { S.CpuLimit = Math.Round(v); Changed(); });
            SliderRow("GPU alert at", 60, 100, S.GpuLimit, v => $"{v:0}°C", v => { S.GpuLimit = Math.Round(v); Changed(); });
            SliderRow("RAM alert at", 60, 100, S.RamLimit, v => $"{v:0}% used", v => { S.RamLimit = Math.Round(v); Changed(); });

            SubSection("Sensors");
            _sensorStatus = Hint(_dock.SensorStatus);
            Hint("CPU and GPU temperatures need admin rights, so a small helper runs elevated. Approve it once here and Windows won't ask again.");
            var taskButton = Ui.Button(StartupService.SensorTaskExists() ? "Admin prompt skipped at startup ✓" : "Skip the admin prompt at startup");
            taskButton.HorizontalAlignment = HorizontalAlignment.Left;
            taskButton.Click += (s, e) =>
            {
                if (StartupService.RequestSensorTask())
                {
                    taskButton.Content = "Admin prompt skipped at startup ✓";
                    SensorClient.LaunchHelper();
                }
                else taskButton.Content = "Couldn't set that up. Try again?";
            };
            _root.Children.Add(taskButton);

            // CPU temperatures now go through the PawnIO driver (Windows blocks the old one).
            if (!SensorHost.PawnIoInstalled() || _dock.LastSensors?.CpuNeedsPawnIo == true)
            {
                Hint("CPU temperature needs PawnIO, a free signed driver that LibreHardwareMonitor (which the dock uses for temperatures) now reads the CPU through. Windows Defender blocks the driver it used before. GPU and RAM readings don't need it.");
                var pawn = Ui.Button("Install PawnIO");
                pawn.HorizontalAlignment = HorizontalAlignment.Left;
                pawn.Click += async (s, e) =>
                {
                    pawn.IsEnabled = false;
                    pawn.Content = "Installing… approve the Windows prompt";
                    int code = await _dock.InstallPawnIoAsync();
                    if (code == PawnIoSetup.Ok) pawn.Content = "PawnIO installed ✓ CPU temperature appears within about 15 seconds";
                    else if (code == PawnIoSetup.RestartNeeded) pawn.Content = "PawnIO installed ✓ Restart the PC once to finish";
                    else if (code == PawnIoSetup.Declined) { pawn.Content = "Install PawnIO (admin approval needed)"; pawn.IsEnabled = true; }
                    else
                    {
                        pawn.Content = "Couldn't install automatically: open the PawnIO download page";
                        pawn.IsEnabled = true;
                        pawn.Click += (s2, e2) => Process.Start(new ProcessStartInfo("https://pawnio.eu") { UseShellExecute = true });
                    }
                };
                _root.Children.Add(pawn);
            }
        }

        private void PageApps()
        {
            Section("Apps and lists");
            ModulePlacement(ModuleIds.Apps, "Show the app icons");
            SubSection("List tabs");
            ModulePlacement(ModuleIds.Tabs, "Show the list tabs");
            Hint("The tabs switch between Top used and your own lists. Middle-click a tab to open every app in that list.");
            SubSection("Icons");
            SliderRow("App icon size", 32, 64, S.IconSize, v => $"{v:0}", v => { S.IconSize = Math.Round(v); Changed(); });
            Toggle("Animate icons on hover", S.AnimateIcons, v => { S.AnimateIcons = v; _dock.SaveSettings(); },
                "Enlarge pinned and running app icons without shifting nearby items. Follows Windows animation preferences.");
            Toggle("Show app names under icons", S.ShowLabels, v => { S.ShowLabels = v; Changed(); });

            SubSection("Top used and context");
            Toggle("Context-aware dock", S.ContextAware, v => { S.ContextAware = v; Changed(); },
                "When an app from one of your lists is in front, the dock switches to that list, then goes back to yours afterwards. Click a tab yourself to override.");
            SliderRow("Top used shows", 4, 16, S.TopCount, v => $"{v:0} apps", v => { S.TopCount = (int)Math.Round(v); Changed(true); });
            if (S.TopOrder.Count > 0)
            {
                var resort = Ui.Button("Sort Top used by use again (forget the order I dragged)");
                resort.HorizontalAlignment = HorizontalAlignment.Left;
                resort.Click += (s, e) => { S.TopOrder.Clear(); Changed(true); Rebuild(); };
                _root.Children.Add(resort);
            }
            if (S.HiddenFromTop.Count > 0)
            {
                var unhide = Ui.Button($"Show {S.HiddenFromTop.Count} removed app(s) in Top used again");
                unhide.HorizontalAlignment = HorizontalAlignment.Left;
                unhide.Click += (s, e) => { S.HiddenFromTop.Clear(); Changed(true); Rebuild(); };
                _root.Children.Add(unhide);
            }
            SubSection("Your lists");
            foreach (var list in S.Lists.ToList()) ListEditor(list);
            var add = Ui.Button("+ New list");
            add.HorizontalAlignment = HorizontalAlignment.Left;
            add.Click += (s, e) => { S.Lists.Add(new AppList { Name = "List " + (S.Lists.Count + 1) }); Changed(true); Rebuild(); };
            _root.Children.Add(add);
            Hint("Tip: drag .exe files or shortcuts onto the dock to pin them. Middle-click a list's tab to open all of its apps.");
        }



        private void PageMedia()
        {
            Section("Media");
            ModulePlacement(ModuleIds.Media, "Show media controls");
            Hint("Appears while something is playing in Spotify, your browser or any app that uses Windows' media controls.");
        }

        private void PageRunning()
        {
            Section("Running apps");
            ModulePlacement(ModuleIds.Running, "Show running apps");
            Hint("Apps you have open, like the taskbar. Click to open, right-click to close or pin.");
            Toggle("Window previews on hover", S.ShowWindowPreviews, v => { S.ShowWindowPreviews = v; Changed(); },
                "Hover an open app, here or in your lists, to see live thumbnails of its windows. Click one to switch to it, or × to close it.");
            Toggle("Also show background apps", S.RunningShowBackground, v => { S.RunningShowBackground = v; Changed(); },
                "Adds apps that are running with no open window, such as Discord, Steam or SignalRGB minimized to the tray. They show slightly dimmed.");
        }

        private void PageConnections()
        {
            Section("Connections");
            ModulePlacement(ModuleIds.Connections, "Show Wi-Fi, Ethernet and Bluetooth status");
            Hint("Icons light up when connected. Hover for details; click for quick actions. Windows may need Location turned on to show your Wi-Fi network's name.");
        }

        private void PageDownloads()
        {
            Section("Downloads");
            ModulePlacement(ModuleIds.Downloads, "Show the downloads shelf");
            Hint("Your newest downloads, ready to open or drag into any app. A badge counts new ones.");
            Toggle("Pulse the neon border when a download finishes", S.DownloadPulse, v => { S.DownloadPulse = v; _dock.SaveSettings(); });
        }

        private void PageTools()
        {
            Section("Tools and Start");
            ModulePlacement(ModuleIds.Tools, "Show the tools");
            Hint("Choose which shortcuts the tools show.");
            void Tool(string label, bool value, Action<bool> set, string hint = null) =>
                Toggle(label, value, v => { set(v); Changed(); Rebuild(); }, hint);
            Tool("File Explorer (normal, or an admin file browser and terminal)", S.ShowExplorer, v => S.ShowExplorer = v);
            Tool("Command Prompt", S.ShowCmd, v => S.ShowCmd = v);
            if (S.ShowCmd) OpenAsPills("Command Prompt opens", S.CmdOpenAs, v => S.CmdOpenAs = v);
            Tool("PowerShell", S.ShowPowerShell, v => S.ShowPowerShell = v,
                S.ShowPowerShell ? "Uses PowerShell 7 if it's installed, otherwise the Windows PowerShell built into Windows." : null);
            if (S.ShowPowerShell) OpenAsPills("PowerShell opens", S.PowerShellOpenAs, v => S.PowerShellOpenAs = v);
            Tool("Task Manager", S.ShowTaskManager, v => S.ShowTaskManager = v);
            if (S.ShowTaskManager) OpenAsPills("Task Manager opens", S.TaskManagerOpenAs, v => S.TaskManagerOpenAs = v);
            Tool("PC care (clean junk, startup apps, repair Windows)", S.ShowPcCare, v => S.ShowPcCare = v);
            Tool("All apps", S.ShowAllApps, v => S.ShowAllApps = v);
            Tool("Audio output switcher", S.ShowAudio, v => S.ShowAudio = v);
            Tool("Switch horizontal / vertical", S.ShowRotate, v => S.ShowRotate = v);
            Tool("Power (shut down, restart, sleep, lock, sign out)", S.ShowPower, v => S.ShowPower = v,
                "Shut down, restart and sign out always ask you to confirm first.");
            Hint("The Settings button always stays in Tools, so settings are never hard to find.");
            SubSection("Start button");
            ModulePlacement(ModuleIds.Start, "Show the Start button");
        }

        private void OpenAsPills(string label, string current, Action<string> set) =>
            Pills(label, new[] { "Ask", "Normal", "Admin" }, current, v => { set(v); Changed(); },
                v => v == "Ask" ? "ask each time" : v == "Admin" ? "as administrator" : "normally");

        private void PageTaskbar()
        {
            Section("Windows taskbar");

            UIElement keep = null;
            Toggle("Auto-hide taskbar", S.AutoHideTaskbar, v =>
            {
                S.AutoHideTaskbar = v;
                if (!v) S.KeepTaskbarHidden = false;
                Changed();
                Rebuild();
            });
            keep = Toggle("Keep it hidden", S.KeepTaskbarHidden, v => { S.KeepTaskbarHidden = v; Changed(); },
                "Stops it sliding up by accident. Ctrl+Alt+T to peek; the Windows key still opens Start.");
            keep.IsEnabled = S.AutoHideTaskbar;
            keep.Opacity = S.AutoHideTaskbar ? 1 : 0.4;
            Hint("Your original taskbar setting comes back when you quit the dock, even after a crash.");
        }

        private void PageGame()
        {
            Section("Game mode");
            Toggle("Detect full-screen games and apps", S.GameModeEnabled, v => { S.GameModeEnabled = v; Changed(); Rebuild(); },
                "While one is running: " + (S.DockOnTop ? "the dock hides" : "the dock stays where it is (it's set to sit behind windows)") +
                ", the overlay below can show, and SignalRGB can switch to your gaming effect. Whether the dock hides is set by \"Keep the dock on top\" under Layout and position.");
            if (!S.GameModeEnabled) return;
            Toggle("Show a small temperature overlay", S.GameOverlay, v => { S.GameOverlay = v; Changed(); },
                "Works with borderless/windowed full screen. Exclusive full-screen games draw over it.");
            Pills("Overlay corner", new[] { "TopLeft", "TopRight", "BottomLeft", "BottomRight" }, S.OverlayCorner,
                v => { S.OverlayCorner = v; Changed(); }, v => v.Replace("Top", "Top ").Replace("Bottom", "Bottom ").ToLower().Trim());
        }

        private void PagePcCare()
        {
            Section("PC care");

            Hint("Safe cleanup tools. There's deliberately no registry cleaner: Microsoft doesn't support them, and they can break Windows for no real speed gain.");
            var care = new WrapPanel();
            var junk = Ui.Button("Clean junk files…");
            junk.Click += (s, e) => new JunkWindow { Owner = this }.Show();
            var startup = Ui.Button("Startup apps…");
            startup.Click += (s, e) => new StartupAppsWindow { Owner = this }.Show();
            var repair = Ui.Button("Repair Windows…");
            repair.Click += (s, e) =>
            {
                if (MessageBox.Show(this, "This runs Microsoft's own repair tools (DISM, then System File Checker) in an admin window. " +
                        "It can take 15–30 minutes and is safe to use while you work.\n\nStart now?", "Repair Windows",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes && !WindowsRepair.Run())
                    MessageBox.Show(this, "Admin approval was declined, so the repair didn't start.", "SpectraDock");
            };
            care.Children.Add(junk);
            care.Children.Add(startup);
            care.Children.Add(repair);
            _root.Children.Add(care);
            Toggle("After uninstalling from the dock, look for leftover folders", S.ScanLeftovers, v => { S.ScanLeftovers = v; _dock.SaveSettings(); },
                "You approve every folder, and removed ones go to the Recycle Bin.");
        }





        private void PageGeneral()
        {
            Section("General");
            SubSection("Startup");
            Toggle("Start SpectraDock with Windows", StartupService.StartsWithWindows(), v => { StartupService.SetStartWithWindows(v); S.StartWithWindows = v; Changed(); });

            SubSection("Updates");
            _root.Children.Add(new TextBlock
            {
                Text = (UpdateService.CurrentBuild > 0 ? $"You're running {Log.BuildLabel}." : "This is a local test build, so it doesn't update itself.")
                    + "\nMemory right now: " + Log.MemoryLine(),
                Foreground = Ui.Dim, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap
            });
            Toggle("Check for updates automatically", S.AutoUpdateCheck, v => { S.AutoUpdateCheck = v; Changed(); },
                "Checks GitHub shortly after the dock starts and every 6 hours. Nothing is downloaded until you say so.");
            var row = new WrapPanel();
            var check = Ui.Button("Check now");
            check.Click += async (s, e) => { check.IsEnabled = false; check.Content = "Checking…"; await _dock.CheckForUpdatesAsync(true); check.Content = "Check now"; check.IsEnabled = true; };
            var page = Ui.Button("All releases on GitHub");
            page.Click += (s, e) => Process.Start(new ProcessStartInfo(UpdateService.ReleasesPage) { UseShellExecute = true });
            row.Children.Add(check); row.Children.Add(page);
            _root.Children.Add(row);
            if (S.SkippedBuild > 0)
            {
                var unskip = Ui.Button("Offer the update you skipped again");
                unskip.HorizontalAlignment = HorizontalAlignment.Left;
                unskip.Click += (s, e) => { S.SkippedBuild = 0; Changed(); Rebuild(); };
                _root.Children.Add(unskip);
            }
        
            SubSection("Keyboard shortcuts");
            foreach (var (keys, what) in new[]
            {
                ("Ctrl+Alt+D", S.DockOnTop ? "Show or hide the dock" : "Bring the dock to the front; press again to hide it"),
                ("Ctrl+Alt+T", "Peek at the Windows taskbar while it's kept hidden"),
                ("Shift+click an app", "Open a new window instead of switching to the open one"),
                ("Middle-click a list tab", "Open every app in that list"),
            })
            {
                var line = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var k = new TextBlock { Text = keys, FontWeight = FontWeights.SemiBold };
                var w = new TextBlock { Text = what, Foreground = Ui.Dim, TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(w, 1);
                line.Children.Add(k); line.Children.Add(w);
                _root.Children.Add(line);
            }

            SubSection("Backup and troubleshooting");
            var buttons = new WrapPanel();
            var export = Ui.Button("Export settings…");
            export.Click += (s, e) =>
            {
                var dlg = new Microsoft.Win32.SaveFileDialog { FileName = "SpectraDock-backup.json", Filter = "SpectraDock backup|*.json" };
                if (dlg.ShowDialog(this) == true) { SettingsStore.Export(S, dlg.FileName); export.Content = "Exported ✓"; }
            };
            var import = Ui.Button("Import settings…");
            import.Click += (s, e) =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "SpectraDock backup|*.json" };
                if (dlg.ShowDialog(this) != true) return;
                try
                {
                    string json = System.IO.File.ReadAllText(dlg.FileName);
                    using var backup = System.Text.Json.JsonDocument.Parse(json);
                    if (backup.RootElement.TryGetProperty("Format", out _))
                        throw new System.IO.InvalidDataException("Open shared presets in Themes and layouts.");
                    _dock.ReplaceSettings(SettingsStore.Import(dlg.FileName));
                    _undo = null;
                    Rebuild();
                }
                catch (Exception ex) { MessageBox.Show(this, "That backup couldn't be loaded: " + ex.Message, "SpectraDock"); }
            };
            var logs = Ui.Button("Open log folder");
            logs.Click += (s, e) => Process.Start(new ProcessStartInfo("explorer.exe", Log.Folder) { UseShellExecute = true });
            buttons.Children.Add(export);
            buttons.Children.Add(import);
            buttons.Children.Add(logs);
            _root.Children.Add(buttons);

        
        }

        private void RefreshStatus()
        {
            if (_sensorStatus != null) _sensorStatus.Text = "Sensors: " + _dock.SensorStatus;
            if (_srgbStatus == null) return;
            if (!S.SignalRgbEnabled) { _srgbStatus.Text = "● Off: the dock uses its own colors"; _srgbStatus.Foreground = Ui.Dim; }
            else if (_dock.SignalRgbStreaming) { _srgbStatus.Text = "● Connected: SignalRGB is driving the dock" + (_dock.SignalRgbProtocol == 2 ? " (add-on 1.2.0 with the Glass zone)" : _dock.SignalRgbProtocol == 1 ? ". The add-on is an older version without the Glass zone: click \"Add or update in SignalRGB\"." : ""); _srgbStatus.Foreground = new SolidColorBrush(Color.FromRgb(46, 230, 201)); }
            else { _srgbStatus.Text = "● Waiting for SignalRGB. Add the add-on below if you have not yet, and check SpectraDock is enabled under Devices."; _srgbStatus.Foreground = new SolidColorBrush(Color.FromRgb(255, 214, 10)); }
        }

        // =====================================================================
        // Row builders
        // =====================================================================

        private void Section(string title)
        {
            _root.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = _root.Children.Count == 0 ? 22 : 16,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, _root.Children.Count == 0 ? 0 : 22, 0, 6)
            });
            _root.Children.Add(new Rectangle { Height = 1, Fill = Ui.Line, Margin = new Thickness(0, 0, 0, 6) });
        }

        private TextBlock Hint(string text)
        {
            var t = new TextBlock { Text = text, Foreground = Ui.Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) };
            _root.Children.Add(t);
            return t;
        }

        private Grid LabeledRow(string label, UIElement control, string hint = null)
        {
            var g = new Grid { Margin = new Thickness(0, 5, 0, 5) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
            if (hint != null) left.Children.Add(new TextBlock { Text = hint, Foreground = Ui.Dim, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 10, 0) });
            g.Children.Add(left);
            Grid.SetColumn(control, 1);
            g.Children.Add(control);
            _root.Children.Add(g);
            return g;
        }

        private UIElement Toggle(string label, bool value, Action<bool> onChange, string hint = null)
        {
            bool state = value;
            var knob = new Ellipse { Width = 16, Height = 16, Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(2, 0, 0, 0) };
            var track = new Border { Width = 40, Height = 22, CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1), Child = knob, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
            void Paint()
            {
                var teal = new SolidColorBrush(Color.FromRgb(46, 230, 201));
                track.Background = state ? teal : new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
                track.BorderBrush = state ? teal : new SolidColorBrush(Color.FromArgb(70, 255, 255, 255));
                knob.Margin = new Thickness(state ? 20 : 2, 0, 0, 0);
                knob.Fill = state ? new SolidColorBrush(Color.FromRgb(10, 26, 31)) : Brushes.White;
            }
            Paint();
            var row = LabeledRow(label, track, hint);
            row.Background = Brushes.Transparent;
            row.Cursor = Cursors.Hand;
            row.MouseLeftButtonUp += (s, e) =>
            {
                if (!row.IsEnabled) return;
                state = !state;
                Paint();
                onChange(state);
            };
            return row;
        }

        private Grid SliderRow(string label, double min, double max, double value, Func<double, string> fmt, Action<double> onChange)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            var readout = new TextBlock { Text = fmt(value), Width = 70, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Dim };
            var slider = new Slider { Minimum = min, Maximum = max, Value = value, Width = 170, VerticalAlignment = VerticalAlignment.Center, IsSnapToTickEnabled = true, TickFrequency = 1 };
            var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            debounce.Tick += (s, e) => { debounce.Stop(); onChange(slider.Value); };
            slider.ValueChanged += (s, e) => { readout.Text = fmt(slider.Value); debounce.Stop(); if (_page == "Welcome") onChange(slider.Value); else debounce.Start(); };
            panel.Children.Add(slider);
            panel.Children.Add(readout);
            return LabeledRow(label, panel);
        }

        private Grid Pills(string label, string[] options, string current, Action<string> onChange, Func<string, string> display = null)
        {
            var panel = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 260 };
            var buttons = new System.Collections.Generic.List<Button>();
            foreach (var opt in options)
            {
                var o = opt;
                var b = Ui.Button(display?.Invoke(o) ?? o);
                b.Padding = new Thickness(10, 3, 10, 3);
                b.Margin = new Thickness(2);
                b.Tag = o;
                b.Click += (s, e) =>
                {
                    foreach (var x in buttons) Highlight(x, (string)x.Tag == o);
                    onChange(o);
                };
                Highlight(b, o == current);
                buttons.Add(b);
                panel.Children.Add(b);
            }
            return LabeledRow(label, panel);
        }

        private static void Highlight(Button b, bool on)
        {
            var yellow = Mint;
            b.BorderBrush = on ? yellow : Ui.Line;
            b.Foreground = on ? yellow : Ui.Text;
        }

        private Grid ColorRow(string label, Func<string> get, Action<string> set)
        {
            var swatch = new Border
            {
                Width = 56, Height = 24, CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand,
                BorderBrush = Ui.Line, BorderThickness = new Thickness(1),
                Background = new SolidColorBrush(DockWindow.ParseColor(get(), Colors.Teal)),
                ToolTip = "Pick a color"
            };
            swatch.MouseLeftButtonUp += (s, e) =>
            {
                var c = DockWindow.ParseColor(get(), Colors.Teal);
                using var dlg = new WinForms.ColorDialog { FullOpen = true, Color = System.Drawing.Color.FromArgb(c.R, c.G, c.B) };
                if (dlg.ShowDialog() != WinForms.DialogResult.OK) return;
                string hex = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
                swatch.Background = new SolidColorBrush(Color.FromRgb(dlg.Color.R, dlg.Color.G, dlg.Color.B));
                set(hex);
            };
            return LabeledRow(label, swatch);
        }

        private static TextBox DarkTextBox(string text, double width) => new TextBox
        {
            Text = text ?? "",
            Width = width,
            Padding = new Thickness(6, 3, 6, 3),
            Background = new SolidColorBrush(Color.FromArgb(50, 0, 0, 0)),
            Foreground = Ui.Text,
            CaretBrush = Ui.Text,
            BorderBrush = Ui.Line,
            VerticalAlignment = VerticalAlignment.Center
        };

        private void TextRow(string label, string value, Action<string> onChange)
        {
            var box = DarkTextBox(value, 190);
            box.LostFocus += (s, e) => onChange(box.Text.Trim());
            LabeledRow(label, box);
        }

        /// <summary>Text box for an effect name plus a "Pick…" list of the installed effects when SignalRGB's API answers.</summary>
        private void EffectRow(string label, string value, Action<string> onChange)
        {
            var box = DarkTextBox(value, 170);
            box.LostFocus += (s, e) => onChange(box.Text.Trim());
            var pick = Ui.Button("Pick…");
            pick.Padding = new Thickness(8, 3, 8, 3);
            pick.Margin = new Thickness(6, 0, 0, 0);
            var popup = new Popup { PlacementTarget = box, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
            var listBox = new ListBox { MaxHeight = 300, Width = 260, Background = new SolidColorBrush(Color.FromArgb(245, 14, 28, 32)),
                Foreground = Ui.Text, BorderBrush = Ui.Line };
            popup.Child = listBox;
            listBox.MouseUp += (s, e) =>
            {
                if (listBox.SelectedItem is ListBoxItem it) { box.Text = (string)it.Content; onChange(box.Text); popup.IsOpen = false; }
            };
            pick.Click += async (s, e) =>
            {
                pick.IsEnabled = false;
                var names = await SignalRgbService.ListEffectsAsync();
                pick.IsEnabled = true;
                if (names == null || names.Count == 0)
                {
                    pick.ToolTip = "Couldn't read your effects. The list needs SignalRGB Pro, with SignalRGB open. You can still type the name.";
                    pick.Content = "Not available";
                    return;
                }
                listBox.Items.Clear();
                listBox.Items.Add(new ListBoxItem { Content = "", Foreground = Ui.Dim, ToolTip = "None" });
                foreach (var n in names) listBox.Items.Add(new ListBoxItem { Content = n, Foreground = Ui.Text });
                popup.IsOpen = true;
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(box);
            row.Children.Add(pick);
            LabeledRow(label, row);
        }

        private void ListEditor(AppList list)
        {
            var card = new Border
            {
                BorderBrush = Ui.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 8, 12, 10), Margin = new Thickness(0, 8, 0, 4),
                Background = new SolidColorBrush(Color.FromArgb(25, 255, 255, 255))
            };
            var stack = new StackPanel();
            card.Child = stack;

            // Name + delete
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = DarkTextBox(list.Name, 220);
            name.HorizontalAlignment = HorizontalAlignment.Left;
            name.LostFocus += (s, e) => { if (name.Text.Trim().Length > 0 && name.Text.Trim() != list.Name) { list.Name = name.Text.Trim(); Changed(true); } };
            var del = Ui.Button("Delete list", Ui.Danger, Ui.Danger);
            del.Padding = new Thickness(10, 3, 10, 3);
            del.Click += (s, e) =>
            {
                if (MessageBox.Show(this, $"Delete the list \"{list.Name}\"? Your apps stay installed.", "SpectraDock",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                S.Lists.Remove(list);
                if (S.ActiveList == list.Id) S.ActiveList = Settings.TopListId;
                Changed(true);
                Rebuild();
            };
            Grid.SetColumn(del, 1);
            head.Children.Add(name);
            head.Children.Add(del);
            stack.Children.Add(head);

            // Icon choice
            var glyphs = new WrapPanel { Margin = new Thickness(0, 6, 0, 2) };
            var glyphButtons = new System.Collections.Generic.List<Button>();
            foreach (var gl in GlyphChoices)
            {
                var g = gl;
                var b = Ui.Button(g);
                b.FontFamily = Ui.Glyphs;
                b.Padding = new Thickness(6, 4, 6, 4);
                b.Margin = new Thickness(0, 0, 4, 4);
                b.Tag = g;
                Highlight(b, list.Glyph == g);
                b.Click += (s, e) => { list.Glyph = g; foreach (var x in glyphButtons) Highlight(x, (string)x.Tag == g); Changed(true); };
                glyphButtons.Add(b);
                glyphs.Children.Add(b);
            }
            stack.Children.Add(glyphs);

            // Profile hours
            var prof = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
            prof.Children.Add(new TextBlock { Text = "Switch to this list from", VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Dim });
            var from = DarkTextBox(list.ActiveFrom?.ToString() ?? "", 40);
            from.Margin = new Thickness(6, 0, 6, 0);
            prof.Children.Add(from);
            prof.Children.Add(new TextBlock { Text = "to", VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Dim });
            var to = DarkTextBox(list.ActiveTo?.ToString() ?? "", 40);
            to.Margin = new Thickness(6, 0, 6, 0);
            prof.Children.Add(to);
            prof.Children.Add(new TextBlock { Text = "(hours 0–23, blank = off)", VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Dim, FontSize = 11.5 });
            void SaveHours()
            {
                list.ActiveFrom = int.TryParse(from.Text.Trim(), out int f) && f >= 0 && f <= 23 ? f : (int?)null;
                list.ActiveTo = int.TryParse(to.Text.Trim(), out int t) && t >= 0 && t <= 23 ? t : (int?)null;
                from.Text = list.ActiveFrom?.ToString() ?? "";
                to.Text = list.ActiveTo?.ToString() ?? "";
                _dock.SaveSettings();
            }
            from.LostFocus += (s, e) => SaveHours();
            to.LostFocus += (s, e) => SaveHours();
            stack.Children.Add(prof);

            // Context-aware switching for this list
            var ctxRow = new Grid { Margin = new Thickness(0, 6, 0, 2) };
            ctxRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ctxRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ctxRow.Children.Add(new TextBlock { Text = "Show this list while its apps are in front", Foreground = Ui.Dim, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            var ctxSwitch = Ui.Switch(list.AutoContext, v => { list.AutoContext = v; _dock.SaveSettings(); });
            Grid.SetColumn(ctxSwitch, 1);
            ctxRow.Children.Add(ctxSwitch);
            stack.Children.Add(ctxRow);

            var trig = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
            trig.Children.Add(new TextBlock { Text = "Also switch here for:", Foreground = Ui.Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            foreach (var t in list.TriggerApps.ToList())
            {
                var trigger = t;
                var chip = Ui.Button(System.IO.Path.GetFileNameWithoutExtension(trigger) + "  \u2715");
                chip.Padding = new Thickness(8, 2, 8, 2);
                chip.Margin = new Thickness(0, 2, 4, 2);
                chip.ToolTip = "Remove " + trigger;
                chip.Click += (s, e) => { list.TriggerApps.Remove(trigger); _dock.SaveSettings(); Rebuild(); };
                trig.Children.Add(chip);
            }
            var addTrig = Ui.Button("+ App…");
            addTrig.Padding = new Thickness(8, 2, 8, 2);
            addTrig.Margin = new Thickness(0, 2, 4, 2);
            addTrig.Click += (s, e) =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Apps and shortcuts|*.exe;*.lnk", DereferenceLinks = true, Multiselect = true };
                if (dlg.ShowDialog(this) != true) return;
                foreach (var f in dlg.FileNames)
                {
                    string exe = System.IO.Path.GetFileName(AppCatalog.ResolveTarget(f));
                    if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !list.TriggerApps.Contains(exe, StringComparer.OrdinalIgnoreCase))
                        list.TriggerApps.Add(exe);
                }
                _dock.SaveSettings();
                Rebuild();
            };
            trig.Children.Add(addTrig);
            stack.Children.Add(trig);

            // Apps
            foreach (var app in list.Apps.ToList())
            {
                var a = app;
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var img = new Image { Width = 20, Height = 20, Margin = new Thickness(0, 0, 8, 0) };
                System.Threading.Tasks.Task.Run(() => AppCatalog.GetIcon(a.Path)).ContinueWith(t => img.Source = t.Result,
                    System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
                var label = new TextBlock { Text = a.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = a.Path };
                var rm = Ui.Button("");
                rm.FontFamily = Ui.Glyphs;
                rm.Padding = new Thickness(6, 2, 6, 2);
                rm.ToolTip = "Remove from this list";
                rm.Click += (s, e) => { list.Apps.Remove(a); Changed(true); Rebuild(); };
                Grid.SetColumn(label, 1);
                Grid.SetColumn(rm, 2);
                row.Children.Add(img); row.Children.Add(label); row.Children.Add(rm);
                stack.Children.Add(row);
            }
            var addRow = new WrapPanel();
            var addInstalled = Ui.Button("+ Installed app…");
            addInstalled.Padding = new Thickness(10, 3, 10, 3);
            addInstalled.ToolTip = "Pick from everything in your Start menu, including Microsoft Store apps like Claude";
            addInstalled.Click += (s, e) =>
            {
                var dlg = new AppPickerWindow(list.Name) { Owner = this };
                if (dlg.ShowDialog() != true) return;
                foreach (var p in dlg.Picked)
                {
                    string path = p.IsStoreApp ? Targets.StorePath(p.StoreAppId) : p.Path;
                    if (!list.Apps.Any(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
                        list.Apps.Add(new AppEntry { Path = path, Name = p.Name });
                }
                Changed(true);
                Rebuild();
            };
            var addSite = Ui.Button("+ Website…");
            addSite.Padding = new Thickness(10, 3, 10, 3);
            addSite.Click += (s, e) =>
            {
                var dlg = new WebsiteDialog { Owner = this };
                if (dlg.ShowDialog() != true) return;
                if (!list.Apps.Any(x => x.Path.Equals(dlg.Url, StringComparison.OrdinalIgnoreCase)))
                    list.Apps.Add(new AppEntry { Path = dlg.Url, Name = dlg.SiteName });
                Changed(true);
                Rebuild();
            };
            var addApp = Ui.Button("+ File…");
            addApp.ToolTip = "Browse for an .exe, shortcut or script";
            addApp.Padding = new Thickness(10, 3, 10, 3);
            addApp.Click += (s, e) =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Apps and shortcuts|*.exe;*.lnk;*.url;*.bat;*.cmd", Multiselect = true, DereferenceLinks = false };
                if (dlg.ShowDialog(this) != true) return;
                foreach (var f in dlg.FileNames)
                    if (!list.Apps.Any(x => x.Path.Equals(f, StringComparison.OrdinalIgnoreCase)))
                        list.Apps.Add(new AppEntry { Path = f, Name = AppCatalog.DisplayName(f) });
                Changed(true);
                Rebuild();
            };
            addRow.Children.Add(addInstalled);
            addRow.Children.Add(addSite);
            addRow.Children.Add(addApp);
            stack.Children.Add(addRow);
            _root.Children.Add(card);
        }
    }
}
