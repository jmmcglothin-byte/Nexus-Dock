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
            var navScroll = new ScrollViewer
            {
                Content = _nav,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0))
            };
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
            _statusTimer.Tick += (s, e) =>
            {
                if (_rules != RuleState() && !IsKeyboardFocusWithinEditor() && Mouse.LeftButton == MouseButtonState.Released) Rebuild();
                RefreshStatus();
            };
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
            ("#", "Dock", ""),
            ("Layout", "Position & windows", "\uF0E2"),
            ("Modules", "Modules", "\uECA5"),
            ("Studio", "Themes & presets", "\uE771"),
            ("Appearance", "Lighting & colors", "\uE790"),
            ("#", "Behavior", ""),
            ("Apps", "Apps & LiveDocks", "\uE71D"),
            ("Tools", "Tools & launch", "\uE90F"),
            ("Gauges", "Gauges & alerts", "\uE9D9"),
            ("Game", "Game mode", "\uE7FC"),
            ("#", "System", ""),
            ("PcCare", "PC care", "\uE90F"),
            ("General", "General & backup", "\uE713")
        };
        private string _page = "Layout";

        /// <summary>Jumps to a page (by its key in the sidebar list).</summary>
        public void ShowPage(string key, string groupId = null)
        {
            key = key switch
            {
                "Taskbar" => "Layout",
                "Running" => "Apps",
                "Connections" or "Downloads" or "Media" => "Modules",
                _ => key
            };
            if (key != "Welcome" && !PageList.Any(p => p.key == key)) return;
            if (_editingGroup != groupId) _iconExpanded = false;
            _editingGroup = groupId;
            _page = key;
            (Content as Grid)?.Children.OfType<ScrollViewer>().LastOrDefault()?.ScrollToTop();
            if (_nav == null) return;
            _root.Children.Clear();
            Build();
        }
        private StackPanel _nav;

        private string _rules;
        private bool IsKeyboardFocusWithinEditor() => Keyboard.FocusedElement is TextBox;
        private string RuleState() => _page switch
        {
            "Appearance" or "Gauges" => $"{S.SignalRgbEnabled && _dock.SignalRgbStreaming}/{S.HiddenModules.Count}/{string.Join(",", S.HiddenModules)}",
            "Modules" or "Layout" or "Apps" or "Tools" => string.Join("|", S.Panels.Select(p => p.Id + string.Join(",", p.Modules))) + SystemParameters.ClientAreaAnimation,
            _ => ""
        };

        private void Build()
        {
            _rules = RuleState();
            _sharedScene = null;
            _sensorStatus = _srgbStatus = null;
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
                case "Modules": PageModules(); break;
                case "Tools": PageTools(); break;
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
                    _nav.Children.Add(new TextBlock
                    {
                        Text = title.ToUpperInvariant(),
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = Ui.Dim,
                        Margin = new Thickness(10, _nav.Children.Count == 0 ? 2 : 14, 0, 4)
                    });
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
                b.Click += (_, _) => ShowPage(k);
                _nav.Children.Add(b);
            }
            var setup = Ui.Button("Quick setup…");
            setup.HorizontalAlignment = HorizontalAlignment.Stretch;
            setup.Margin = new Thickness(0, 18, 0, 0);
            setup.Click += (_, _) => ShowPage("Welcome");
            _nav.Children.Add(setup);
            // Support the developer.
            var coffee = Ui.Button("");
            var cRow = new StackPanel { Orientation = Orientation.Horizontal };
            cRow.Children.Add(new TextBlock { Text = "\u2615", FontFamily = new FontFamily("Segoe UI Emoji"), FontSize = 14, Width = 24, VerticalAlignment = VerticalAlignment.Center });
            cRow.Children.Add(new TextBlock { Text = "Buy me a coffee", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold });
            coffee.Content = cRow;
            coffee.HorizontalAlignment = HorizontalAlignment.Stretch;
            coffee.HorizontalContentAlignment = HorizontalAlignment.Left;
            coffee.Margin = new Thickness(0, 4, 0, 1);
            coffee.Padding = new Thickness(10, 7, 10, 7);
            coffee.Foreground = new SolidColorBrush(Color.FromRgb(255, 214, 10));
            coffee.Background = new SolidColorBrush(Color.FromArgb(0x1A, 255, 214, 10));
            coffee.BorderBrush = new SolidColorBrush(Color.FromRgb(255, 214, 10));
            coffee.ToolTip = "Enjoying SpectraDock? Support it on PayPal.";
            coffee.Click += (s, e) => UpdateService.OpenCoffee();
            _nav.Children.Add(coffee);
        }

        private void ModulePlacement(string id, string label = null)
        {
            var panel = S.Panels.FirstOrDefault(p => p.Modules.Contains(id));
            string location = panel == null ? "Hidden" : panel.IsMain ? "Main dock" : "Floating";
            var controls = new StackPanel { Orientation = Orientation.Horizontal };
            var move = Ui.Button(panel == null ? "Show" : panel.IsMain ? "Detach" : "Return");
            move.Click += (_, _) =>
            {
                if (panel == null) _dock.ShowModule(id);
                else if (panel.IsMain) _dock.DetachModule(id);
                else _dock.ReturnModule(id);
                Rebuild();
            };
            controls.Children.Add(move);
            if (panel != null)
            {
                var hide = Ui.Button("Hide");
                hide.Click += (_, _) => { _dock.HideModule(id); Rebuild(); };
                controls.Children.Add(hide);
            }
            LabeledRow(label ?? ModuleIds.Title(id), controls, location);
        }

        private bool VisibleModule(string id) => !S.HiddenModules.Contains(id);
        private bool MainEmpty => !S.Panels.Any(p => p.IsMain && p.Modules.Count > 0);
        private bool BodySync => S.SignalRgbEnabled && S.ZoneGlass;
        private bool Flat => !BodySync && S.DockStyle == "Flat";
        private bool EdgeSync => S.SignalRgbEnabled && S.ZoneEdge && !Flat;
        private bool BorderOn => !Flat && (EdgeSync || S.NeonMode != "Off");
        private const string EmptyReason = "All modules are hidden or detached. Return a module to the main dock in Modules.";

        private static void Dim(UIElement row, string reason)
        {
            row.IsEnabled = false;
            row.Opacity = .51;
            if (row is FrameworkElement fe)
            {
                fe.ToolTip = reason;
                ToolTipService.SetShowOnDisabled(fe, true);
                System.Windows.Automation.AutomationProperties.SetHelpText(fe, reason);
            }
        }

        private static TextBlock Reason(string reason) => new TextBlock
        {
            Text = reason,
            Foreground = new SolidColorBrush(Color.FromRgb(188, 206, 223)),
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 9)
        };

        private void Locked(UIElement row, bool locked, string reason)
        {
            if (!locked) return;
            Dim(row, reason);
            _root.Children.Insert(_root.Children.IndexOf(row) + 1, Reason(reason));
        }

        // One visible explanation for adjacent controls with the same dependency.
        private void Group(bool locked, string reason, Action build)
        {
            int first = _root.Children.Count;
            build();
            if (!locked) return;
            for (int n = first; n < _root.Children.Count; n++) Dim(_root.Children[n], reason);
            _root.Children.Insert(first, Reason(reason));
        }

        /// <summary>A smaller heading inside a page.</summary>
        private void SubSection(string title)
        {
            _root.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(46, 230, 201)),
                Margin = new Thickness(0, 16, 0, 2)
            });
        }

        private void PageModules()
        {
            Section("Modules");
            Hint("Drag modules in Edit layout to reorder or group them. Return moves a floating module back to the main dock.");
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
            foreach (var id in ModuleIds.All) ModulePlacement(id);
            foreach (var panel in S.Panels.Where(p => !p.IsMain))
            {
                string names = string.Join(" + ", panel.Modules.Select(ModuleIds.Title));
                SliderRow(names + " size", 50, 200, Math.Round(panel.Scale * 100), v => $"{v:0}%",
                    v => { panel.Scale = v / 100; _dock.LayoutChanged(); });
            }
            SubSection("Downloads");
            Locked(Toggle("Pulse the border on download", S.DownloadPulse,
                v => { S.DownloadPulse = v; _dock.SaveSettings(); }),
                !S.ShowDownloads || !BorderOn, !S.ShowDownloads ? "Show Downloads above to enable the pulse." :
                Flat ? "Flat style has no border. Choose Glass or Frosted in Lighting & colors." :
                "Border effect is Off in Lighting & colors.");
        }

        private void PageLayout()
        {
            Section("Position & windows");
            int floating = S.Panels.Count(p => !p.IsMain);
            int main = S.Panels.First(p => p.IsMain).Modules.Count;
            Hint($"{main} modules on the main dock   ·   {floating} floating panels   ·   {S.HiddenModules.Count} hidden");
            Actions(("Arrange or hide modules", () => ShowPage("Modules")));
            SubSection("Main dock");
            Group(MainEmpty, EmptyReason, () =>
            {
                Pills("Screen edge", new[] { "Left", "Top", "Right", "Bottom" },
                    S.Vertical ? S.VerticalEdge : S.HorizontalEdge, edge =>
                    {
                        S.Vertical = edge is "Left" or "Right";
                        if (S.Vertical) S.VerticalEdge = edge; else S.HorizontalEdge = edge;
                        Changed();
                    });
                SliderRow("Dock size", 70, 150, Math.Round(S.DockScale * 100), v => $"{v:0}%",
                    v => { S.DockScale = v / 100; Changed(); });
                MonitorChoice();
            });
            WindowOptions();
            PageTaskbar();
        }

        private void MonitorChoice()
        {
            var monitors = Monitors.Choices();
            if (monitors.Count <= 1)
            {
                Hint("Display   ·   " + (monitors.Count == 1 ? monitors[0].label : "Main monitor"));
                return;
            }
            var ids = new System.Collections.Generic.List<string> { Monitors.Primary, Monitors.FollowMouse };
            ids.AddRange(monitors.Select(m => m.id));
            string current = ids.Contains(S.DockMonitor) ? S.DockMonitor : Monitors.Primary;
            Pills("Monitor", ids.ToArray(), current, v => { S.DockMonitor = v; _dock.SaveSettings(); _dock.ApplyMonitorChoice(); },
                v => v == Monitors.Primary ? "Main monitor" : v == Monitors.FollowMouse ? "Follow the mouse"
                    : monitors.First(m => m.id == v).label);
            Hint("Follow the mouse moves only the main dock.");
        }

        private void WindowOptions()
        {
            SubSection("Window behavior");
            Toggle("Always on top", S.DockOnTop, v => { S.DockOnTop = v; Changed(); Rebuild(); },
                S.DockOnTop ? "Full-screen detection in Game mode can hide the dock." : "Other windows can cover the dock.");
            Locked(Toggle("Show dock during Alt+Tab", S.ShowOnAltTab, v => { S.ShowOnAltTab = v; Changed(); }),
                S.DockOnTop && !S.GameModeEnabled, "Always on top is on and Game mode detection is off. The dock already stays in front.");
        }

        private void PageAppearance()
        {
            Section("Lighting & colors");
            SignalRgbSection();
            SubSection("Surface");
            string style = BodySync ? "Frosted" : S.DockStyle;
            Locked(Pills("Dock style", new[] { "Glass", "Frosted", "Flat" }, style,
                v => { S.DockStyle = v; Changed(); Rebuild(); }), BodySync,
                "SignalRGB controls the body and requires Frosted. Select Outside border or Neither to choose another style.");
            if (style == "Frosted")
            {
                SliderRow("Color strength", 10, 90, Math.Round(S.FrostStrength * 100), v => $"{v:0}%", v => { S.FrostStrength = v / 100; _dock.SaveSettings(); });
                SliderRow("Softness", 0, 8, S.FrostSoftness, v => $"{v:0}", v => { S.FrostSoftness = (int)Math.Round(v); _dock.SaveSettings(); });
            }
            else if (Flat)
                SliderRow("Panel opacity", 10, 90, Math.Round(S.FlatOpacity * 100), v => $"{v:0}%", v => { S.FlatOpacity = v / 100; Changed(); });
            else SliderRow("Glass tint", 5, 85, S.Tint * 100, v => $"{v:0}%", v => { S.Tint = v / 100; Changed(); });

            SubSection("Palette");
            Toggle("Use wallpaper colors", S.UseWallpaperColors, v => { S.UseWallpaperColors = v; Changed(); Rebuild(); });
            Group(S.UseWallpaperColors, "Turn off Use wallpaper colors to choose the palette.", () =>
            {
                ColorRow("Primary", () => S.PrimaryColor, v => { S.PrimaryColor = v; Changed(); });
                ColorRow("Accent (secondary)", () => S.AccentColor, v => { S.AccentColor = v; Changed(); });
            });
            SubSection("Border and motion");
            bool localBody = style == "Frosted" && !(BodySync && _dock.SignalRgbStreaming);
            bool synced = EdgeSync && _dock.SignalRgbStreaming;
            Group(Flat, "Flat style has no border or motion. Choose Glass or Frosted.", () =>
            {
                Locked(Pills(synced && localBody ? "Fallback border effect" : "Border effect", new[] { "Off", "Solid", "Comet", "Flow", "Rainbow" }, S.NeonMode,
                    v => { S.NeonMode = v; Changed(); Rebuild(); }), synced && !localBody,
                    "SignalRGB controls the border. Set SignalRGB zones to Whole body or Neither.");
                Locked(SliderRow("Glow strength", 0, 100, Math.Round(S.NeonGlow * 100), v => $"{v:0}%", v => { S.NeonGlow = v / 100; Changed(); }),
                    !Flat && !BorderOn, "Select a border effect to enable glow.");
                bool moving = localBody || (!synced && S.NeonMode is "Comet" or "Flow" or "Rainbow");
                Locked(SliderRow("Animation speed", 1, 10, Math.Round(S.NeonSpeed / .3), v => $"{v:0}", v => { S.NeonSpeed = v * .3; Changed(); }),
                    !Flat && !moving, synced ? "SignalRGB controls animation speed." : "Border effect is " + S.NeonMode + ". Choose a moving effect.");
            });
            if (localBody) Hint(synced
                ? "SignalRGB lights the border until it disconnects. Rainbow also changes the frosted body now. Other choices use the palette."
                : "Animation speed also controls frosted glass. Rainbow changes its colors.");
            if (EdgeSync && !synced) Hint("SignalRGB is waiting for a scene. Local effects apply until it connects.");
            if (S.SignalRgbEnabled) Effects();
        }

        private void SignalRgbSection()
        {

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
            Pills("SignalRGB zones", new[] { "Border", "Body", "Both", "Neither" }, lights, v =>
            {
                S.ZoneEdge = v == "Border" || v == "Both";
                S.ZoneGlass = v == "Body" || v == "Both";
                Changed(); Rebuild();
            }, v => v == "Border" ? "Outside border" : v == "Body" ? "Whole body" : v);
            if (Flat && S.ZoneEdge) Hint("Flat style hides the border. Select Glass or Frosted to see border lighting.");
            Locked(Toggle("App underglow", S.ZoneUnderglow, v => { S.ZoneUnderglow = v; Changed(); }),
                !VisibleModule(ModuleIds.Apps), "Show Apps in Modules to use underglow.");
            Locked(Toggle("Gauge rings", S.ZoneRings, v => { S.ZoneRings = v; Changed(); }),
                !VisibleModule(ModuleIds.Gauges), "Show Gauges in Modules to light the rings.");
        }

        private Grid _sharedScene;
        private void Effects()
        {
            SubSection("Shared SignalRGB scenes");
            Hint("Alerts take priority over LiveDock scenes, then game mode. Type a scene name or pick one with SignalRGB Pro.");
            var game = EffectRow("While gaming", S.GameEffect, v => { S.GameEffect = v; _dock.SaveSettings(); _dock.SyncEffects(); });
            Locked(game, !S.GameModeEnabled, "Enable full-screen detection in Game mode.");
            var alert = EffectRow("During alerts", S.AlertEffect, v => { S.AlertEffect = v; _dock.SaveSettings(); _dock.SyncEffects(); });
            Locked(alert, !S.AlertsEnabled, "Enable Alerts in Gauges & alerts.");
            _sharedScene = EffectRow("Default scene (all docks)", S.NormalEffect, v => { S.NormalEffect = v; _dock.SaveSettings(); _dock.SyncEffects(); });
            Hint("After the primary app exits, return to this scene when no other override is active. Leave blank to restore the previous scene if available.");
        }

        private void PageGauges()
        {
            Section("Gauges & alerts");
            if (!VisibleModule(ModuleIds.Gauges)) Hint("Gauges are hidden in Modules. Alerts can still run in the background.");

            bool needsPawn = !SensorHost.PawnIoInstalled() || _dock.LastSensors?.CpuNeedsPawnIo == true;

            Toggle("Alerts", S.AlertsEnabled, v => { S.AlertsEnabled = v; Changed(); Rebuild(); },
                "Notify after five consecutive readings at or above a limit. Repeat notifications are at least two minutes apart.");
            SubSection("Gauge and alert limits");
            bool colors = VisibleModule(ModuleIds.Gauges) && !(S.SignalRgbEnabled && S.ZoneRings && _dock.SignalRgbStreaming);
            if (colors && !S.AlertsEnabled) Hint("Alerts are off. The limits still set the warning colors on the gauges.");
            Group(!S.AlertsEnabled && !colors, VisibleModule(ModuleIds.Gauges)
                ? "Alerts are off and SignalRGB controls Gauge rings. Enable Alerts or disable ring sync."
                : "Alerts are off and Gauges are hidden in Modules. Enable either to use limits.", () =>
            {
                SliderRow("CPU limit", 60, 100, S.CpuLimit, v => $"{v:0}°C", v => { S.CpuLimit = Math.Round(v); Changed(); });
                SliderRow("GPU limit", 60, 100, S.GpuLimit, v => $"{v:0}°C", v => { S.GpuLimit = Math.Round(v); Changed(); });
                SliderRow("RAM limit", 60, 100, S.RamLimit, v => $"{v:0}% used", v => { S.RamLimit = Math.Round(v); Changed(); });

            });
            SubSection("Sensors");
            _sensorStatus = Hint(_dock.SensorStatus);
            Hint("Temperature readings use an administrator helper. You can authorize it to start automatically.");
            bool authorized = StartupService.SensorTaskExists();
            var taskButton = Ui.Button(authorized ? "Already authorized at startup ✓" : "Authorize sensor helper at startup");
            if (authorized) Dim(taskButton, "The helper is already authorized to start automatically.");
            taskButton.HorizontalAlignment = HorizontalAlignment.Left;
            taskButton.Click += (s, e) =>
            {
                if (StartupService.RequestSensorTask())
                {
                    taskButton.Content = "Sensor helper authorized ✓";
                    Dim(taskButton, "The helper is already authorized to start automatically.");
                    SensorClient.LaunchHelper();
                }
                else taskButton.Content = "Couldn't set that up. Try again?";
            };
            _root.Children.Add(taskButton);

            // CPU temperatures now go through the PawnIO driver (Windows blocks the old one).
            if (needsPawn)
            {
                Hint("CPU temperature needs the PawnIO driver. GPU and RAM readings work without it.");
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
            if (_editingGroup != null)
            {
                var group = S.Lists.FirstOrDefault(l => l.Id == _editingGroup);
                if (group != null)
                {
                    Section("LiveDock settings");
                    Actions(("‹  All apps & lists", () => ShowPage("Apps")));
                    ListEditor(group);
                    return;
                }
                _editingGroup = null;
            }
            Section("Apps & LiveDocks");
            SubSection("Your LiveDocks");
            Hint("Each named list is a LiveDock. Edit opens the same settings as the gear on its popout.");
            foreach (var list in S.Lists)
            {
                var edit = Ui.Button("Edit…");
                System.Windows.Automation.AutomationProperties.SetName(edit, "Edit " + list.Name);
                edit.Click += (_, _) => EditGroup(list.Id);
                string primary = list.Primary()?.Name;
                LabeledRow(list.Name, edit, list.Apps.Count == 0 ? "Empty" :
                    $"{list.Apps.Count} {(list.Apps.Count == 1 ? "app" : "apps")}" +
                    (string.IsNullOrWhiteSpace(primary) ? "" : "   ·   Primary app — " + primary));
            }
            Actions(("+ New LiveDock", () =>
            {
                var created = new AppList { Name = "List " + (S.Lists.Count + 1) };
                S.Lists.Add(created);
                Changed(true);
                EditGroup(created.Id);
            }), ("Manage modules", () => ShowPage("Modules")));
            Hint("Middle-click a list tab to launch every app, even with popouts off.");
            SubSection("List tabs and popouts");
            bool apps = VisibleModule(ModuleIds.Apps), running = VisibleModule(ModuleIds.Running);
            bool lists = apps || VisibleModule(ModuleIds.Tabs);
            Locked(Toggle("Open popouts from list tabs", S.LiveDock, v => { S.LiveDock = v; Changed(true); Rebuild(); },
                "When off, clicking a tab only switches the pinned apps."),
                !VisibleModule(ModuleIds.Tabs), "Show List tabs in Modules to open LiveDock panels.");
            var scale = PopoutScaleRow();
            Locked(scale, !VisibleModule(ModuleIds.Tabs) || !S.LiveDock, !VisibleModule(ModuleIds.Tabs)
                ? "Show List tabs in Modules to use popouts." : "Turn on “Open popouts from list tabs” above.");
            Hint("Applies to popouts using global scaling. Use a popout’s gear to override its size or turn off primary highlighting.");
            SubSection("Pinned apps and list tabs");
            bool tabs = VisibleModule(ModuleIds.Tabs);
            Locked(SliderRow("Pinned icon size", 32, 64, S.IconSize, v => $"{v:0} px",
                v => { S.IconSize = Math.Round(v); Changed(); }), !apps && !(tabs && S.MatchPinnedIconSize),
                tabs ? "Show Apps in Modules or turn on Match pinned icon size." : "Show Apps in Modules.");
            Group(!tabs, "Show List tabs in Modules to change LiveDock icons.", () =>
            {
                Toggle("Match pinned icon size", S.MatchPinnedIconSize,
                    v => { S.MatchPinnedIconSize = v; Changed(); Rebuild(); },
                    "Use the pinned app size for all group tabs.");
                var size = SliderRow("List tab icon size", 24, 96, S.LiveDockIconSize, v => $"{v:0} px",
                    v => { S.LiveDockIconSize = (int)Math.Round(v); Changed(); });
                Locked(size, tabs && S.MatchPinnedIconSize,
                    "Match pinned icon size is on. Turn it off to use the saved size shown here.");
            });
            Locked(Toggle("Show names under pinned apps", S.ShowLabels, v => { S.ShowLabels = v; Changed(); }),
                !apps, "Show Apps in Modules to display pinned app names.");
            Locked(Toggle("Animate icons on hover", S.AnimateIcons, v => { S.AnimateIcons = v; _dock.SaveSettings(); }),
                (!apps && !running && !(tabs && S.LiveDock)) || !SystemParameters.ClientAreaAnimation,
                !SystemParameters.ClientAreaAnimation ? "Enable Animation effects in Windows accessibility settings." : "Show Apps or Running apps in Modules, or enable list tab popouts.");
            Locked(Toggle("Window previews on hover", S.ShowWindowPreviews, v => { S.ShowWindowPreviews = v; Changed(); }),
                !apps && !running, "Show Apps or Running apps in Modules.");
            Locked(Toggle("Include background apps", S.RunningShowBackground, v => { S.RunningShowBackground = v; Changed(); }),
                !running, "Show Running apps in Modules to include tray apps.");
            SubSection("Automatic switching");
            Locked(Toggle("Switch lists on app focus", S.ContextAware, v => { S.ContextAware = v; Changed(); Rebuild(); },
                "Choose which apps trigger a switch in each LiveDock. Scheduled switches work independently."), !lists, "Show Apps or List tabs in Modules.");
            SubSection("Top used");
            Group(!apps, "Show Apps in Modules to display frequently used apps.", () =>
            {
                SliderRow("Number of apps", 4, 16, S.TopCount, v => $"{v:0} apps", v => { S.TopCount = (int)Math.Round(v); Changed(true); });
                if (S.TopOrder.Count > 0)
                {
                    var resort = Ui.Button("Reset manual order to most used");
                    resort.HorizontalAlignment = HorizontalAlignment.Left;
                    resort.Click += (s, e) => { S.TopOrder.Clear(); Changed(true); Rebuild(); };
                    _root.Children.Add(resort);
                }
                if (S.HiddenFromTop.Count > 0)
                {
                    var unhide = Ui.Button($"Restore hidden apps ({S.HiddenFromTop.Count})");
                    unhide.HorizontalAlignment = HorizontalAlignment.Left;
                    unhide.Click += (s, e) => { S.HiddenFromTop.Clear(); Changed(true); Rebuild(); };
                    _root.Children.Add(unhide);
                }
            });
        }

        private void PageTools()
        {
            Section("Tools & launch");
            bool hidden = !VisibleModule(ModuleIds.Tools);
            Group(hidden, "Tools is hidden. Open Modules and select Show beside Tools.", () =>
            {
                void Tool(string label, bool value, Action<bool> set, string hint = null) =>
                    Toggle(label, value, v => { set(v); Changed(); Rebuild(); }, hint);
                void Launch(string tool, bool enabled, string current, Action<bool> show, Action<string> set)
                {
                    Pills(tool, new[] { "Hidden", "Ask", "Normal", "Admin" }, enabled ? current : "Hidden", choice =>
                    {
                        show(choice != "Hidden");
                        if (choice != "Hidden") set(choice);
                        Changed();
                    });
                }
                SubSection("Power tools");
                Hint("Hidden removes the shortcut. Ask lets you choose each time. Admin requests administrator access through Windows.");
                Launch("Command Prompt", S.ShowCmd, S.CmdOpenAs, v => S.ShowCmd = v, v => S.CmdOpenAs = v);
                Launch("PowerShell", S.ShowPowerShell, S.PowerShellOpenAs, v => S.ShowPowerShell = v, v => S.PowerShellOpenAs = v);
                Launch("Task Manager", S.ShowTaskManager, S.TaskManagerOpenAs, v => S.ShowTaskManager = v, v => S.TaskManagerOpenAs = v);
                Hint("PowerShell uses version 7 when installed, otherwise Windows PowerShell.");
                SubSection("Shortcuts");
                Tool("File Explorer", S.ShowExplorer, v => S.ShowExplorer = v);
                Tool("PC care", S.ShowPcCare, v => S.ShowPcCare = v);
                Tool("All apps", S.ShowAllApps, v => S.ShowAllApps = v);
                Tool("Audio output switcher", S.ShowAudio, v => S.ShowAudio = v);
                Tool("Switch horizontal / vertical", S.ShowRotate, v => S.ShowRotate = v);
                Tool("Power (shut down, restart, sleep, lock, sign out)", S.ShowPower, v => S.ShowPower = v,
                    "Shut down, restart and sign out always ask you to confirm first.");
            });
            if (hidden) Hint("Settings stays available from the system tray.");
            Actions(("Manage modules", () => ShowPage("Modules")));
        }

        private void PageTaskbar()
        {
            SubSection("Windows taskbar");

            Pills("Taskbar behavior", new[] { "Windows", "Auto-hide", "Keep hidden" },
                !S.AutoHideTaskbar ? "Windows" : S.KeepTaskbarHidden ? "Keep hidden" : "Auto-hide", choice =>
                {
                    S.AutoHideTaskbar = choice != "Windows";
                    S.KeepTaskbarHidden = choice == "Keep hidden";
                    Changed();
                    Rebuild();
                });
            Hint(!S.AutoHideTaskbar ? "Windows controls the taskbar." : S.KeepTaskbarHidden
                ? "Move the pointer to the edge without revealing the taskbar. Press Ctrl+Alt+T to peek."
                : "Move the pointer to the screen edge to reveal the taskbar.");
            Hint("Quitting SpectraDock restores the original taskbar setting.");
        }

        private void PageGame()
        {
            Section("Game mode");
            Toggle("Full-screen detection", S.GameModeEnabled, v => { S.GameModeEnabled = v; Changed(); Rebuild(); },
                S.DockOnTop ? "Hide the dock while a full-screen app is in front. Alt+Tab behavior is under Position & windows." : "The dock stays behind the game. Detection still enables the overlay and game scene.");
            Locked(Toggle("Hardware overlay", S.GameOverlay, v => { S.GameOverlay = v; Changed(); Rebuild(); },
                "Show CPU and GPU temperatures and RAM usage over borderless games. Exclusive full screen can cover it."),
                !S.GameModeEnabled, "Turn on Full-screen detection to use the overlay.");
            Locked(Pills("Overlay corner", new[] { "TopLeft", "TopRight", "BottomLeft", "BottomRight" }, S.OverlayCorner,
                v => { S.OverlayCorner = v; Changed(); }, v => v.Replace("Top", "Top ").Replace("Bottom", "Bottom ").ToLower().Trim()),
                !S.GameModeEnabled || !S.GameOverlay, !S.GameModeEnabled ? "Full-screen detection is off." : "Turn on Hardware overlay to choose its corner.");
            Actions(("Window behavior", () => ShowPage("Layout")), ("Lighting & colors", () => ShowPage("Appearance")));
        }

        private void PagePcCare()
        {
            Section("PC care");

            Hint("Review files before cleanup, manage Windows startup apps or run Windows repair tools.");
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
            Toggle("Check for leftover folders after uninstalling", S.ScanLeftovers, v => { S.ScanLeftovers = v; _dock.SaveSettings(); },
                "You approve every folder, and removed ones go to the Recycle Bin.");
        }





        private void PageGeneral()
        {
            Section("General & backup");
            SubSection("Startup");
            Toggle("Start SpectraDock with Windows", StartupService.StartsWithWindows(), v => { StartupService.SetStartWithWindows(v); S.StartWithWindows = v; Changed(); });

            SubSection("Updates");
            _root.Children.Add(new TextBlock
            {
                Text = (UpdateService.CurrentBuild > 0 ? $"You're running {Log.BuildLabel}." : "This is a local test build, so it doesn't update itself.")
                    + "\nMemory right now: " + Log.MemoryLine(),
                Foreground = Ui.Dim,
                Margin = new Thickness(0, 0, 0, 8),
                TextWrapping = TextWrapping.Wrap
            });
            Locked(Toggle("Check for updates automatically", S.AutoUpdateCheck, v => { S.AutoUpdateCheck = v; Changed(); },
                "Checks GitHub shortly after the dock starts and every 6 hours. Nothing is downloaded until you say so."), UpdateService.CurrentBuild == 0, "Automatic updates require a published build.");
            var row = new WrapPanel();
            var check = Ui.Button("Check now");
            check.Click += async (s, e) => { check.IsEnabled = false; check.Content = "Checking…"; await _dock.CheckForUpdatesAsync(true); check.Content = "Check now"; check.IsEnabled = true; };
            var page = Ui.Button("All releases on GitHub");
            page.Click += (s, e) => Process.Start(new ProcessStartInfo(UpdateService.ReleasesPage) { UseShellExecute = true });
            if (UpdateService.CurrentBuild > 0) row.Children.Add(check);
            row.Children.Add(page);
            _root.Children.Add(row);
            if (S.SkippedBuild > 0)
            {
                var unskip = Ui.Button("Restore skipped update");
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
            Hint("A personal backup includes app lists and local settings. To share only appearance or layout, use Themes & presets.");
            var buttons = new WrapPanel();
            var export = Ui.Button("Save full backup…");
            export.Click += (s, e) =>
            {
                var dlg = new Microsoft.Win32.SaveFileDialog { FileName = "SpectraDock-backup.json", Filter = "SpectraDock backup|*.json" };
                if (dlg.ShowDialog(this) == true) { SettingsStore.Export(S, dlg.FileName); export.Content = "Exported ✓"; }
            };
            var import = Ui.Button("Restore backup…");
            import.Click += (s, e) =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "SpectraDock backup|*.json" };
                if (dlg.ShowDialog(this) != true) return;
                try
                {
                    string json = System.IO.File.ReadAllText(dlg.FileName);
                    using var backup = System.Text.Json.JsonDocument.Parse(json);
                    if (backup.RootElement.TryGetProperty("Format", out _))
                        throw new System.IO.InvalidDataException("Open shared presets in Themes & presets.");
                    if (!backup.RootElement.TryGetProperty(nameof(Settings.Lists), out _) &&
                        !backup.RootElement.TryGetProperty(nameof(Settings.PrimaryColor), out _))
                        throw new System.IO.InvalidDataException("Choose a SpectraDock settings backup.");
                    var restored = SettingsStore.Import(dlg.FileName);
                    if (MessageBox.Show(this, "Replace your current settings, app lists and layout with this backup?",
                        "Restore backup", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                    _dock.ReplaceSettings(restored);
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
            if (!S.SignalRgbEnabled) { _srgbStatus.Text = "● Off — enable SignalRGB to configure zones and scenes"; _srgbStatus.Foreground = Ui.Dim; }
            else if (_dock.SignalRgbStreaming) { _srgbStatus.Text = "● Connected to SignalRGB" + (_dock.SignalRgbProtocol == 2 ? " (add-on 1.2.0 with the Glass zone)" : _dock.SignalRgbProtocol == 1 ? ". The add-on is an older version without the Glass zone: click \"Add or update in SignalRGB\"." : ""); _srgbStatus.Foreground = new SolidColorBrush(Color.FromRgb(46, 230, 201)); }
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
            var toggle = Ui.Switch(value, onChange);
            System.Windows.Automation.AutomationProperties.SetName(toggle, label);
            var row = LabeledRow(label, toggle, hint);
            row.Background = Brushes.Transparent;
            row.Cursor = Cursors.Hand;
            // The toggle handles its own click. The label and hint remain clickable too.
            row.MouseLeftButtonUp += (_, e) =>
            {
                if (!row.IsEnabled || toggle.IsMouseOver) return;
                toggle.IsChecked = toggle.IsChecked != true;
                e.Handled = true;
                onChange(toggle.IsChecked == true);
            };
            return row;
        }

        private Grid PopoutScaleRow(AppList group = null)
        {
            string label = group == null ? "Global popout icon scale" : "Popout icon scale";
            var sizes = new TextBlock { Foreground = Ui.Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap };
            string Describe(double percent)
            {
                int size = PopoutLayout.BaseSize((int)percent);
                sizes.Text = group == null ? $"Icons {size} px   ·   Highlighted primary {size * 2} px"
                    : group.HighlightPrimary && group.Apps.Count > 1
                    ? $"Primary {size * 2} px   ·   Companions {size} px" : $"All icons {size} px";
                return $"{percent:0}%";
            }
            // Record the value immediately so switching modes mid-debounce never loses an override.
            var row = SliderRow(label, PopoutLayout.MinScale, PopoutLayout.MaxScale,
                group?.EffectiveIconScale(S) ?? S.PopoutIconScale, Describe, _ => _dock.SaveSettings(), value =>
                {
                    if (group == null) S.PopoutIconScale = (int)value;
                    else group.ManualIconScale = (int)value;
                });
            ((StackPanel)row.Children[0]).Children.Add(sizes);
            return row;
        }

        private Grid SliderRow(string label, double min, double max, double value, Func<double, string> fmt, Action<double> onChange, Action<double> onInput = null)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            var readout = new TextBlock { Text = fmt(value), Width = 70, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Dim };
            var slider = new Slider
            {
                Style = (Style)FindResource("SettingsSlider"),
                Minimum = min, Maximum = max, Value = value, VerticalAlignment = VerticalAlignment.Center,
                IsSnapToTickEnabled = true, TickFrequency = 1
            };
            System.Windows.Automation.AutomationProperties.SetName(slider, label);
            var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            debounce.Tick += (s, e) => { debounce.Stop(); onChange(slider.Value); };
            slider.ValueChanged += (s, e) => { onInput?.Invoke(slider.Value); readout.Text = fmt(slider.Value); debounce.Stop(); if (_page == "Welcome") onChange(slider.Value); else debounce.Start(); };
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
                System.Windows.Automation.AutomationProperties.SetName(b, label + " — " + b.Content);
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
                Width = 56,
                Height = 24,
                CornerRadius = new CornerRadius(6),
                Cursor = Cursors.Hand,
                BorderBrush = Ui.Line,
                BorderThickness = new Thickness(1),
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
        private Grid EffectRow(string label, string value, Action<string> onChange)
        {
            var box = DarkTextBox(value, 170);
            System.Windows.Automation.AutomationProperties.SetName(box, label);
            string saved = box.Text.Trim();
            void Commit()
            {
                string next = box.Text.Trim();
                if (saved == next) return;
                saved = next;
                onChange(next);
            }
            box.LostFocus += (_, _) => Commit();
            box.Unloaded += (_, _) => Commit();
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
            var pick = Ui.Button("Pick…");
            pick.Padding = new Thickness(8, 3, 8, 3);
            pick.Margin = new Thickness(6, 0, 0, 0);
            var popup = new Popup { PlacementTarget = box, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
            var listBox = new ListBox
            {
                MaxHeight = 300,
                Width = 260,
                Background = new SolidColorBrush(Color.FromArgb(245, 14, 28, 32)),
                Foreground = Ui.Text,
                BorderBrush = Ui.Line
            };
            popup.Child = listBox;
            listBox.MouseUp += (s, e) =>
            {
                if (listBox.SelectedItem is ListBoxItem it) { box.Text = (string)it.Content; Commit(); popup.IsOpen = false; }
            };
            pick.Click += async (s, e) =>
            {
                pick.Content = "Loading…";
                pick.IsEnabled = false;
                var names = await SignalRgbService.ListEffectsAsync();
                pick.IsEnabled = true;
                pick.Content = "Pick…";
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
            return LabeledRow(label, row);
        }

        private bool _iconExpanded;
        private FrameworkElement IconPicker(AppList list)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 6) };
            string page = ListIcons.BuiltIn.FirstOrDefault(p => list.IconKey?.StartsWith(p.Name + "/") == true)?.Name
                ?? ListIcons.BuiltIn.FirstOrDefault(p => p.Name == list.Name)?.Name ?? "General";

            void SaveIcon()
            {
                _dock.SaveSettings();
                _dock.RebuildTabs();
                Refresh();
            }

            void Refresh()
            {
                panel.Children.Clear();
                var selected = list.Primary();
                var header = new WrapPanel();
                panel.Children.Add(header);
                header.Children.Add(new ContentControl
                {
                    Content = _dock.ListIcon(list, 32), FontFamily = Ui.Glyphs, FontSize = 20,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 12, 0)
                });

                Button Choice(Panel row, string label, bool active, Action click)
                {
                    var button = Ui.Button(label);
                    button.Padding = new Thickness(8, 4, 8, 4);
                    Highlight(button, active);
                    button.Click += (_, _) => click();
                    row.Children.Add(button);
                    return button;
                }

                bool appMode = list.UseAppIcon && selected != null;
                Choice(header, "Built-in", !appMode, () => { list.UseAppIcon = false; SaveIcon(); });
                var source = Choice(header, "Primary app", appMode, () =>
                {
                    list.PrimaryAppPath = selected.Path;
                    list.UseAppIcon = true;
                    SaveIcon();
                });
                if (list.Apps.Count == 0)
                {
                    const string reason = "Add an app above to use its icon.";
                    Dim(source, reason);
                    panel.Children.Add(Reason(reason));
                }
                if (appMode)
                {
                    panel.Children.Add(Reason("Using " + selected.Name + ". Choose Make primary beside another app above to switch icons."));
                    return;
                }

                var categories = new WrapPanel();
                panel.Children.Add(categories);
                foreach (var category in ListIcons.BuiltIn.Select(p => p.Name).Append("Classic"))
                    Choice(categories, category, page == category, () => { page = category; Refresh(); });

                var icons = new WrapPanel();
                panel.Children.Add(icons);
                if (page == "Classic")
                {
                    foreach (var glyph in GlyphChoices)
                    {
                        var button = Choice(icons, glyph, string.IsNullOrEmpty(list.IconKey) && list.Glyph == glyph,
                            () => { list.IconKey = ""; list.Glyph = glyph; SaveIcon(); });
                        button.FontFamily = Ui.Glyphs;
                    }
                }
                else
                {
                    foreach (var icon in ListIcons.BuiltIn.First(p => p.Name == page).Icons)
                    {
                        string key = page + "/" + icon.Id;
                        var button = Choice(icons, icon.Id, key == list.IconKey,
                            () => { list.IconKey = key; SaveIcon(); });
                        button.Content = new Image { Source = _dock.SymbolPreview(list, icon), Width = 28, Height = 28 };
                        button.ToolTip = icon.Id;
                        System.Windows.Automation.AutomationProperties.SetName(button, icon.Id);
                        button.Padding = new Thickness(4);
                    }
                }
                if (ListIcons.Lookup(list.IconKey) == null)
                {
                    panel.Children.Add(Reason("Choose a vector icon from Gaming, Dev, Create or General to customize colors."));
                    return;
                }

                void Colors(string title, string current, Action<string> set)
                {
                    var row = new WrapPanel();
                    panel.Children.Add(row);
                    row.Children.Add(new TextBlock { Text = title, Width = 68, VerticalAlignment = VerticalAlignment.Center });
                    foreach (var value in new[] { "Primary", "Accent", "Transparent" })
                        Choice(row, value, current == value, () =>
                        {
                            set(value);
                            if (list.TileColor == list.SymbolColor)
                            {
                                if (title == "Symbol") list.TileColor = value == "Transparent" ? "Primary" : "Transparent";
                                else list.SymbolColor = value == "Transparent" ? "Primary" : "Transparent";
                            }
                            SaveIcon();
                        });
                }
                Colors("Symbol", list.SymbolColor, v => list.SymbolColor = v);
                Colors("Tile", list.TileColor, v => list.TileColor = v);
                panel.Children.Add(Reason("Accent is the secondary dock color. Matching choices adjust the other layer for visibility."));
            }

            Refresh();
            return panel;
        }

        private string _editingGroup;

        internal void EditGroup(string id)
        {
            ShowPage("Apps", id);
        }

        private void ListEditor(AppList list)
        {
            var card = new Border
            {
                BorderBrush = Ui.Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 8, 12, 10),
                Margin = new Thickness(0, 8, 0, 4),
                Background = new SolidColorBrush(Color.FromArgb(25, 255, 255, 255))
            };
            var stack = new StackPanel();
            card.Child = stack;

            // Name and removal
            var name = DarkTextBox(list.Name, 220);
            name.MaxLength = 60;
            System.Windows.Automation.AutomationProperties.SetName(name, "LiveDock name");
            stack.Children.Add(new TextBlock { Text = "LiveDock name", Foreground = Ui.Dim, Margin = new Thickness(0, 4, 0, 4) });
            name.HorizontalAlignment = HorizontalAlignment.Left;
            void SaveName()
            {
                string next = name.Text.Trim();
                if (next.Length == 0 || next == list.Name) { name.Text = list.Name; return; }
                list.Name = next;
                _dock.SaveSettings();
                _dock.RebuildTabs();
            }
            name.LostFocus += (_, _) => SaveName();
            name.Unloaded += (_, _) => SaveName();
            name.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { SaveName(); e.Handled = true; }
                if (e.Key == Key.Escape) { name.Text = list.Name; e.Handled = true; }
            };
            var del = Ui.Button("Delete LiveDock", Ui.Danger, Ui.Danger);
            del.Padding = new Thickness(10, 3, 10, 3);
            del.Click += (s, e) =>
            {
                if (MessageBox.Show(this, $"Delete the LiveDock \"{list.Name}\"? Your apps stay installed.", "SpectraDock",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                S.Lists.Remove(list);
                if (S.ActiveList == list.Id) S.ActiveList = Settings.TopListId;
                Changed(true);
                _dock.SyncEffects();
                ShowPage("Apps");
            };
            stack.Children.Add(name);

            void Heading(string text) => stack.Children.Add(new TextBlock
            {
                Text = text, FontWeight = FontWeights.SemiBold, Foreground = Mint,
                Margin = new Thickness(0, 15, 0, 6)
            });
            Heading("Apps and primary app");
            stack.Children.Add(Reason("The primary app controls when the scene returns to your default. Removing an app here keeps it installed."));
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
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                bool chosen = list.Primary() == a;
                var choose = Ui.Button(chosen ? "Primary" : "Make primary");
                choose.Padding = new Thickness(7, 3, 7, 3);
                Highlight(choose, chosen);
                choose.ToolTip = "The primary app controls the launch shortcut and scene restoration.";
                System.Windows.Automation.AutomationProperties.SetName(choose, (chosen ? "Primary app " : "Make primary ") + a.Name);
                choose.Click += (_, _) =>
                {
                    list.PrimaryAppPath = a.Path;
                    _dock.SaveSettings();
                    _dock.SyncEffects();
                    _dock.RebuildTabs();
                    Rebuild();
                };
                Grid.SetColumn(choose, 2);
                row.Children.Add(choose);
                var rm = Ui.Button("");
                rm.FontFamily = Ui.Glyphs;
                rm.Padding = new Thickness(6, 2, 6, 2);
                rm.ToolTip = "Remove from this list";
                System.Windows.Automation.AutomationProperties.SetName(rm, "Remove " + a.Name + " from this list");
                rm.Click += (s, e) => { list.Apps.Remove(a); Changed(true); _dock.SyncEffects(); Rebuild(); };
                Grid.SetColumn(label, 1);
                Grid.SetColumn(rm, 3);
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
                _dock.AddToDock(dlg.Picked.Select(p => new AppEntry
                {
                    Path = p.IsStoreApp ? Targets.StorePath(p.StoreAppId) : p.Path, Name = p.Name
                }), list);
            };
            var addSite = Ui.Button("+ Website…");
            addSite.Padding = new Thickness(10, 3, 10, 3);
            addSite.Click += (s, e) =>
            {
                var dlg = new WebsiteDialog { Owner = this };
                if (dlg.ShowDialog() != true) return;
                _dock.AddToDock(new[] { new AppEntry { Path = dlg.Url, Name = dlg.SiteName } }, list);
            };
            var addApp = Ui.Button("+ File…");
            addApp.ToolTip = "Browse for an .exe, shortcut or script";
            addApp.Padding = new Thickness(10, 3, 10, 3);
            addApp.Click += (s, e) =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Apps and shortcuts|*.exe;*.lnk;*.url;*.bat;*.cmd", Multiselect = true, DereferenceLinks = false };
                if (dlg.ShowDialog(this) != true) return;
                _dock.AddToDock(dlg.FileNames.Select(f => new AppEntry { Path = f, Name = AppCatalog.DisplayName(f) }), list);
            };
            addRow.Children.Add(addInstalled);
            addRow.Children.Add(addSite);
            addRow.Children.Add(addApp);
            stack.Children.Add(addRow);
            Heading("Popout appearance");
            string inactive = !VisibleModule(ModuleIds.Tabs) ? "Show List tabs in Modules." :
                !S.LiveDock ? "Turn on “Open popouts from list tabs” in Apps & LiveDocks." : null;
            void Option(string text, bool value, Action<bool> set, string reason = null, bool refresh = false)
            {
                var control = Ui.Switch(value, enabled => { set(enabled); _dock.SaveSettings(); if (refresh) Rebuild(); }, text);
                control.HorizontalAlignment = HorizontalAlignment.Left;
                control.Margin = new Thickness(0, 3, 0, 3);
                stack.Children.Add(control);
                if (reason == null) return;
                Dim(control, reason);
                if (reason != inactive) stack.Children.Add(Reason(reason));
            }
            if (inactive != null) stack.Children.Add(Reason(inactive));
            Option("Highlight primary app", list.HighlightPrimary, v => list.HighlightPrimary = v,
                inactive ?? (list.Apps.Count < 2 ? "Add a second app to highlight the primary at twice its size." : null), refresh: true);
            Option("Use global icon scale", list.UseGlobalIconScale, v => list.SetGlobalScaling(v, S), inactive, refresh: true);
            var scale = PopoutScaleRow(list);
            _root.Children.Remove(scale);
            stack.Children.Add(scale);
            if (inactive != null) Dim(scale, inactive);
            else if (list.UseGlobalIconScale)
            {
                const string why = "Turn off “Use global icon scale” to adjust this LiveDock independently.";
                Dim(scale, why);
                stack.Children.Add(Reason(why));
            }
            Option("Show names in this popout", list.ShowTileNames, v => list.ShowTileNames = v, inactive);
            Option("Show CPU, GPU and RAM gauges", list.ShowLiveGauges, v => list.ShowLiveGauges = v, inactive);
            Option("Sync launch button color with SignalRGB", list.SyncLaunchColor, v => list.SyncLaunchColor = v,
                inactive ?? (!S.SignalRgbEnabled ? "Turn on SignalRGB control in Lighting & colors." : null), refresh: true);
            if (inactive == null)
                stack.Children.Add(Reason(list.SyncLaunchColor && S.SignalRgbEnabled
                    ? "Uses the live scene when connected and the primary color otherwise."
                    : "The launch button uses the dock’s primary color."));
            Heading("Launch behavior");
            if (inactive != null) stack.Children.Add(Reason("The primary tile is only available in a popout. " + inactive));
            Option("Launch all apps when I click the primary tile", list.LaunchAll, v => list.LaunchAll = v,
                inactive ?? (list.Apps.Count < 2 ? "Add a second app to launch a group." : null));

            if (list.Apps.Count > 1 && inactive == null)
                stack.Children.Add(Reason("The Launch all button always opens every app. This choice only changes the primary tile."));
            var mode = Pills("SignalRGB on launch", new[] { "Global", "Keep", "Custom" },
                list.EffectiveSceneMode(), choice =>
                {
                    list.SceneMode = choice;
                    _dock.SaveSettings();
                    _dock.SyncEffects();
                    Rebuild();
                }, choice => choice switch { "Keep" => "Keep current", "Custom" => "Use scene", _ => "Global" });
            _root.Children.Remove(mode);
            stack.Children.Add(mode);
            var scene = EffectRow("Launch scene", list.Effect, value =>
            {
                list.Effect = value;
                _dock.SaveSettings();
                _dock.SyncEffects();
            });
            _root.Children.Remove(scene);
            stack.Children.Add(scene);
            if (!S.SignalRgbEnabled || list.Apps.Count == 0)
            {
                string reason = !S.SignalRgbEnabled ? "Turn on SignalRGB control in Lighting & colors." : "Add an app above to assign a scene.";
                Dim(mode, reason);
                Dim(scene, reason);
                stack.Children.Add(Reason(reason));
            }
            else if (list.EffectiveSceneMode() != "Custom")
            {
                string reason = list.EffectiveSceneMode() == "Keep"
                    ? "Keep current preserves the active scene. Select Use scene to choose a different one."
                    : "Global follows the general game and alert settings. Select Use scene to override game lighting.";
                Dim(scene, reason);
                stack.Children.Add(Reason(reason));
            }
            else stack.Children.Add(Reason("Enter an installed effect name or use Pick with SignalRGB Pro."));
            if (S.SignalRgbEnabled)
                stack.Children.Add(Reason(string.IsNullOrWhiteSpace(S.NormalEffect)
                    ? "On exit, restore the previous scene when available."
                    : "Shared default on exit — " + S.NormalEffect));
            var lighting = Ui.Button(S.SignalRgbEnabled ? "Edit shared scenes…" : "Open Lighting & colors…");
            lighting.HorizontalAlignment = HorizontalAlignment.Left;
            lighting.Click += (_, _) =>
            {
                ShowPage("Appearance");
                if (S.SignalRgbEnabled) Dispatcher.BeginInvoke(new Action(() => _sharedScene?.BringIntoView()), DispatcherPriority.Loaded);
            };
            stack.Children.Add(lighting);
            var icons = new Expander { Header = "List tab icon and colors", Foreground = Ui.Text,
                Margin = new Thickness(0, 12, 0, 0), IsExpanded = _iconExpanded };
            if (_iconExpanded) icons.Content = IconPicker(list);
            icons.Expanded += (_, _) => { _iconExpanded = true; icons.Content ??= IconPicker(list); };
            icons.Collapsed += (_, _) => _iconExpanded = false;
            stack.Children.Add(icons);
            if (!VisibleModule(ModuleIds.Tabs))
            {
                const string why = "Show List tabs in Modules to display this icon.";
                Dim(icons, why);
                stack.Children.Add(Reason(why));
            }
            Heading("Automatic switching");
            // Profile hours
            var prof = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
            prof.Children.Add(new TextBlock { Text = "Switch to this list from", VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Dim });
            var from = DarkTextBox(list.ActiveFrom?.ToString() ?? "", 40);
            from.Margin = new Thickness(6, 0, 6, 0);
            prof.Children.Add(from);
            prof.Children.Add(new TextBlock { Text = "to", VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Dim });
            var to = DarkTextBox(list.ActiveTo?.ToString() ?? "", 40);
            System.Windows.Automation.AutomationProperties.SetName(from, "Schedule start hour");
            System.Windows.Automation.AutomationProperties.SetName(to, "Schedule end hour");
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
            var scheduleNote = Reason("");
            stack.Children.Add(scheduleNote);
            void ScheduleHint()
            {
                scheduleNote.Text = !list.ActiveFrom.HasValue && !list.ActiveTo.HasValue
                    ? "Optional schedule. Enter both hours to switch once when the time window begins."
                    : !list.ActiveFrom.HasValue || !list.ActiveTo.HasValue || list.ActiveFrom == list.ActiveTo
                    ? "Schedule inactive. Use two different hours from 0 to 23, or clear both."
                    : $"Switch once between {list.ActiveFrom:00}:00 and {list.ActiveTo:00}:00" +
                        (list.ActiveFrom > list.ActiveTo ? " the next day." : ".") + " Changing lists manually still works.";
            }
            ScheduleHint();
            from.LostFocus += (_, _) => ScheduleHint();
            to.LostFocus += (_, _) => ScheduleHint();

            // Context-aware switching for this list
            var ctxRow = new Grid { Margin = new Thickness(0, 6, 0, 2) };
            ctxRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ctxRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ctxRow.Children.Add(new TextBlock { Text = "Switch to this list when one of its apps gains focus", Foreground = Ui.Dim, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            var ctxSwitch = Ui.Switch(list.AutoContext, v => { list.AutoContext = v; _dock.SaveSettings(); Rebuild(); });
            Grid.SetColumn(ctxSwitch, 1);
            ctxRow.Children.Add(ctxSwitch);
            System.Windows.Automation.AutomationProperties.SetName(ctxSwitch, "Switch to this list on app focus");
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
            bool visibleLists = VisibleModule(ModuleIds.Apps) || VisibleModule(ModuleIds.Tabs);
            if (!visibleLists || !S.ContextAware || !list.AutoContext)
            {
                string reason = !visibleLists ? "Show Apps or List tabs in Modules." :
                    !S.ContextAware ? "Turn on “Switch lists on app focus” in Apps & LiveDocks." :
                    "Turn on automatic switching for this list to add trigger apps.";
                if (!visibleLists || !S.ContextAware) Dim(ctxRow, reason);
                Dim(trig, reason);
                stack.Children.Add(Reason(reason));
            }

            del.Margin = new Thickness(0, 20, 0, 4);
            del.HorizontalAlignment = HorizontalAlignment.Left;
            stack.Children.Add(del);
            _root.Children.Add(card);
        }
    }
}
