using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using NexusDock.Interop;
using NexusDock.Models;
using NexusDock.Services;
using NexusDock.ViewModels;
using WinForms = System.Windows.Forms;

namespace NexusDock.Views
{
    public partial class DockWindow : Window
    {
        public Settings S { get; private set; }
        private readonly DockViewModel VM = new DockViewModel();

        private readonly SensorClient _sensors = new SensorClient();
        private readonly TaskbarService _taskbar = new TaskbarService();
        private readonly MediaService _media = new MediaService();
        private readonly SignalRgbService _srgb = new SignalRgbService();
        private GameModeService _game;
        private MiniOverlay _overlay;
        private SettingsWindow _settingsWindow;
        private WinForms.NotifyIcon _tray;

        private readonly DispatcherTimer _runningTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        private readonly DispatcherTimer _profileTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        private readonly DispatcherTimer _netTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        private ConnectivityState _net = new ConnectivityState();
        private bool _netRefreshing;
        private readonly HashSet<string> _profilesActive = new HashSet<string>();

        private IntPtr _hwnd;
        private bool _noBackdrop;
        private bool _hiddenByUser;
        private double _neonPhase;
        private ContextWatcher _context;
        private readonly DownloadsService _downloads = new DownloadsService();
        private string _manualList;          // the list the user picked; context switching returns here
        private bool _contextActive;
        private long _pulseUntilMs;
        private double[] _smooth;
        private long _lastSmoothMs;
        private readonly System.Diagnostics.Stopwatch _neonClock = System.Diagnostics.Stopwatch.StartNew();
        private long _lastLightFrame;
        private int _runningTick;
        private bool _scanPending;
        private bool _runningAppsBusy;
        private List<RunningApp> _runningAll = new List<RunningApp>();
        private const int RunningShown = 8;
        private bool _lightsWereStreaming;
        private string _effectBeforeOverride;
        private bool _alertEffectActive;
        private string _helperStatus = "";
        private Color _primary = Color.FromRgb(0x2E, 0xE6, 0xC9), _accent = Color.FromRgb(0xFF, 0xD6, 0x0A);
        private static readonly Color AlertRed = Color.FromRgb(255, 77, 77);

        public DockWindow(Settings settings)
        {
            S = settings;
            InitializeComponent();
            DataContext = VM;
            InitModules();
            StartUpdateChecks();
            InitMonitors();

            SourceInitialized += OnSourceInitialized;
            Loaded += (s, e) => { Reposition(); ApplyModuleLayout(); };
            SizeChanged += (s, e) => Reposition();
            DragOver += Window_DragOver;
            Drop += Window_Drop;

            foreach (var g in new[] { CpuGauge, GpuGauge, RamGauge })
            {
                g.MouseLeftButtonUp += Gauge_Click;
                g.ToolTipOpening += Gauge_ToolTipOpening;
                ToolTipService.SetInitialShowDelay(g, 400);
            }



            _sensors.Updated += d => Dispatcher.BeginInvoke(new Action(() => OnSensors(d)));
            _media.Changed += () => Dispatcher.BeginInvoke(new Action(OnMediaChanged));
            _runningTimer.Tick += async (s, e) =>
            {
                EnsureRenderLoop();
                CheckAddonVersion();
                if (!IsVisible && !FloatingPanels.Any(f => f.IsVisible)) return; // nothing on screen: skip the process scans
                if (_scanPending) return;
                _scanPending = true;
                try
                {
                    await RefreshRunningAsync();
                    UpdateSeparators();
                    if (S.ShowRunningApps && (_runningTick++ % 2 == 0)) await RefreshRunningAppsAsync();
                }
                finally { _scanPending = false; }
            };
            _profileTimer.Tick += (s, e) => CheckProfiles();
            // Lighting runs on the display's own frame clock (capped near 60 fps) so motion is smooth, but only while
            // something is actually moving: being hooked to that clock keeps WPF redrawing every frame.
            IsVisibleChanged += (s, e) => EnsureRenderLoop();

            _game = new GameModeService(() => OwnWindows());
            _context = new ContextWatcher(() => S, () => OwnWindows());
            _context.ListWanted += OnContextList;
            _downloads.Changed += () => Dispatcher.BeginInvoke(new Action(UpdateDownloadsBadge));
            _downloads.Finished += path => Dispatcher.BeginInvoke(new Action(() =>
            {
                UpdateDownloadsBadge();
                if (S.ShowDownloads && S.DownloadPulse) { _pulseUntilMs = _neonClock.ElapsedMilliseconds + 1600; EnsureRenderLoop(); }
            }));
            _downloads.Start();
            _game.Entered += OnGameEntered;
            _game.Exited += OnGameExited;
            _game.Tick += () => _overlay?.KeepOnTop();

            SetupTray();
            _modulesReady = true;
            ApplySettings();
            RebuildTabs();
            RebuildApps();

            _sensors.Start();
            _ = _media.StartAsync();
            _runningTimer.Start();
            _profileTimer.Start();
            _netTimer.Tick += async (s, e) =>
            {
                if (IsVisible || FloatingPanels.Any(f => f.IsVisible)) await RefreshConnectionsAsync();
            };
            _netTimer.Start();
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += (s, e) =>
                Dispatcher.BeginInvoke(new Action(async () => await RefreshConnectionsAsync()));
            _ = RefreshConnectionsAsync();
            CheckProfiles();

            if (!S.Seeded) _ = SeedUsageAsync();
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += (s, e) =>
            {
                if (S.UseWallpaperColors && e.Category == Microsoft.Win32.UserPreferenceCategory.Desktop)
                    Dispatcher.BeginInvoke(new Action(ApplyColors));
            };
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (s, e) => Dispatcher.BeginInvoke(new Action(Reposition));
        }

        // =====================================================================
        // Window setup: glass, tool window, hotkeys
        // =====================================================================

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            var src = HwndSource.FromHwnd(_hwnd);
            src.CompositionTarget.BackgroundColor = Colors.Transparent;
            src.AddHook(WndProc);

            int ex = Native.GetWindowLong(_hwnd, Native.GWL_EXSTYLE);
            Native.SetWindowLong(_hwnd, Native.GWL_EXSTYLE, (ex | Native.WS_EX_TOOLWINDOW) & ~Native.WS_EX_APPWINDOW);

            int dark = 1, corner = Native.DWMWCP_ROUND, backdrop = Native.DWMSBT_TRANSIENTWINDOW;
            Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            int hr = Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
            _noBackdrop = hr != 0 || Environment.OSVersion.Version.Build < 22621;
            if (_noBackdrop) Log.Info("Acrylic backdrop unavailable (needs Windows 11 22H2+); using a solid tint");
            // The full style (not just the tint), so Frosted neon and Flat are right from the first frame after a restart.
            ApplyStyle();

            Native.RegisterHotKey(_hwnd, 1, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, (uint)'T');
            Native.RegisterHotKey(_hwnd, 2, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, (uint)'D');
        }

        private static readonly int WmTaskbarCreated = (int)RegisterWindowMessage("TaskbarCreated");
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string name);

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmTaskbarCreated && WmTaskbarCreated != 0)
            {
                // Explorer (re)started, e.g. right after sign-in: its icon cache is fresh, so reload ours.
                AppCatalog.ClearIconCache();
                Dispatcher.BeginInvoke(new Action(RebuildTabs));
                Dispatcher.BeginInvoke(new Action(RebuildApps));
                foreach (var v in VM.RunningApps) v.Icon = null;
            }
            if (msg == Native.WM_HOTKEY)
            {
                int id = wParam.ToInt32();
                if (id == 1) _taskbar.Peek();
                else if (id == 2) ToggleDock();
                handled = true;
            }
            return IntPtr.Zero;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

        public void ToggleDock()
        {
            bool anyVisible = IsVisible || FloatingPanels.Any(f => f.IsVisible);
            if (anyVisible && !S.DockOnTop)
            {
                // Behind-windows mode: if apps are covering the dock, the shortcut brings it forward first.
                IntPtr fg = GetForegroundWindow();
                bool dockInFront = fg == _hwnd || FloatingPanels.Any(f => f.Handle == fg);
                if (!dockInFront)
                {
                    foreach (var f in FloatingPanels.Where(f => f.IsVisible)) f.Activate();
                    if (IsVisible) Activate();
                    return;
                }
            }
            _hiddenByUser = anyVisible;
            if (anyVisible) { CloseRecentPopup(); Hide(); SetFloatsVisible(false); }
            else if (!_game.Active || !S.DockOnTop)
            {
                if (S.Panels.First(p => p.IsMain).Modules.Count > 0) { Show(); Reposition(); }
                SetFloatsVisible(true);
            }
        }

        private void Reposition()
        {
            if (!IsLoaded || _hwnd == IntPtr.Zero) return;
            // Work in the chosen monitor's real pixels, then convert with that monitor's own scaling, so the dock lands
            // in the right place on any monitor, including ones set to a different scale than the main one.
            var screen = DockScreen();
            double k = Monitors.Scale(screen);
            var px = S.AutoHideTaskbar ? screen.Bounds : screen.WorkingArea;
            Rect area = new Rect(px.Left / k, px.Top / k, px.Width / k, px.Height / k); // in this monitor's DIPs
            const double margin = 8;

            // Shrink the whole dock if it's longer than the screen edge it sits on (lots of apps, vertical on 1080p, etc.).
            double length = S.Vertical ? ActualHeight : ActualWidth;
            double room = (S.Vertical ? area.Height : area.Width) - 2 * margin;
            double want = Math.Clamp(S.DockScale, 0.7, 1.5);
            double natural = length / _fitScale;            // length at 100%
            double scale = Math.Min(want, Math.Max(0.5, room / natural));
            if (_scaleDirty || Math.Abs(scale - _fitScale) > 0.01)
            {
                _scaleDirty = false;
                if (Math.Abs(scale - _fitScale) <= 0.001) goto place;
                _fitScale = scale;
                MainStack.LayoutTransform = Math.Abs(scale - 1) < 0.001 ? Transform.Identity : new ScaleTransform(scale, scale);
                return; // SizeChanged will call Reposition again with the new size
            }
            place:

            double w = ActualWidth * k, h = ActualHeight * k, m = margin * k;
            double x, y;
            if (!S.Vertical)
            {
                x = px.Left + (px.Width - w) / 2;
                y = S.HorizontalEdge == "Top" ? px.Top + m : px.Bottom - h - m;
            }
            else
            {
                y = px.Top + (px.Height - h) / 2;
                x = S.VerticalEdge == "Right" ? px.Right - w - m : px.Left + m;
            }
            // Moving onto a monitor with different scaling makes Windows resize the dock; SizeChanged then runs this again.
            Monitors.MoveTo(_hwnd, (int)Math.Round(x), (int)Math.Round(y));
        }

        // ---------- multiple monitors ----------

        private System.Windows.Forms.Screen _followScreen, _followCandidate;
        private int _followTicks;
        private DispatcherTimer _followTimer;

        private System.Windows.Forms.Screen DockScreen() => Monitors.Resolve(S.DockMonitor, _followScreen);

        /// <summary>Starts or stops "follow the mouse" and listens for monitors being plugged in, unplugged or rearranged.</summary>
        private void InitMonitors()
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
            _followTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _followTimer.Tick += (s, e) =>
            {
                if (S.DockMonitor != Monitors.FollowMouse || _editMode) return;
                var under = Monitors.UnderCursor();
                if (_followScreen != null && under.DeviceName == _followScreen.DeviceName) { _followTicks = 0; return; }
                // Only move once the mouse has stayed on the other monitor for a moment, so passing through doesn't drag the dock along.
                if (_followCandidate?.DeviceName == under.DeviceName) _followTicks++; else { _followCandidate = under; _followTicks = 1; }
                if (_followTicks >= 2) { _followScreen = under; _followTicks = 0; Reposition(); }
            };
            ApplyMonitorChoice();
        }

        public void ApplyMonitorChoice()
        {
            _followScreen = S.DockMonitor == Monitors.FollowMouse ? Monitors.UnderCursor() : null;
            if (S.DockMonitor == Monitors.FollowMouse) _followTimer?.Start(); else _followTimer?.Stop();
            _scaleDirty = true;
            Reposition();
        }

        private void OnDisplaysChanged(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Log.Info("Displays changed: " + string.Join(", ", Monitors.Choices().Select(c => c.label)));
                if (_followScreen != null) _followScreen = Monitors.UnderCursor();
                _scaleDirty = true;
                Reposition();
                foreach (var f in _floats.Values) if (f.IsVisible) f.PlaceOnScreen();
            }), DispatcherPriority.Background);
        }

        private double _fitScale = 1.0;
        private bool _modulesReady;

        private IntPtr[] OwnWindows()
        {
            var list = new List<IntPtr> { _hwnd, _overlay?.Handle ?? IntPtr.Zero };
            if (_settingsWindow != null) list.Add(new WindowInteropHelper(_settingsWindow).Handle);
            if (_editBanner != null) list.Add(new WindowInteropHelper(_editBanner).Handle);
            foreach (var f in _floats.Values) list.Add(f.Handle);
            return list.ToArray();
        }
        private bool _scaleDirty = true;

        private PlacementMode PopupPlacement()
        {
            if (!S.Vertical) return S.HorizontalEdge == "Top" ? PlacementMode.Bottom : PlacementMode.Top;
            return S.VerticalEdge == "Right" ? PlacementMode.Left : PlacementMode.Right;
        }

        // =====================================================================
        // Settings
        // =====================================================================

        public void SaveSettings() => SettingsStore.Save(S);

        public void ReplaceSettings(Settings s)
        {
            S = s;
            SaveSettings();
            ApplySettings();
            RebuildTabs();
            RebuildApps();
        }

        public void ApplySettings()
        {
            // One switch per module: a module is "on" when it isn't hidden.
            S.ShowMedia = !S.HiddenModules.Contains(ModuleIds.Media);
            S.ShowRunningApps = !S.HiddenModules.Contains(ModuleIds.Running);
            S.ShowConnections = !S.HiddenModules.Contains(ModuleIds.Connections);
            S.ShowDownloads = !S.HiddenModules.Contains(ModuleIds.Downloads);
            S.ShowStart = !S.HiddenModules.Contains(ModuleIds.Start);
            VM.PanelOrientation = S.Vertical ? Orientation.Vertical : Orientation.Horizontal;
            NexusDock.Controls.DockLayout.SetOrientation(this, VM.PanelOrientation);
            VM.IconSize = S.IconSize;
            VM.ShowMedia = S.ShowMedia;
            VM.ShowAudio = S.ShowAudio;
            VM.ShowConnections = S.ShowConnections;
            VM.ShowLabels = S.ShowLabels;
            VM.DownloadsVisibility = S.ShowDownloads ? Visibility.Visible : Visibility.Collapsed;
            UpdateDownloadsBadge();
            _context?.SetEnabled(S.ContextAware);
            if (!S.ContextAware && _contextActive) OnContextList(null);
            VM.TaskManagerVisibility = S.ShowTaskManager ? Visibility.Visible : Visibility.Collapsed;
            VM.PowerVisibility = S.ShowPower ? Visibility.Visible : Visibility.Collapsed;
            static Visibility Vis(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
            ExplorerButton.Visibility = Vis(S.ShowExplorer);
            CmdButton.Visibility = Vis(S.ShowCmd);
            PowerShellButton.Visibility = Vis(S.ShowPowerShell);
            PcCareButton.Visibility = Vis(S.ShowPcCare);
            AllAppsButton.Visibility = Vis(S.ShowAllApps);
            RotateButton.Visibility = Vis(S.ShowRotate);
            SettingsButton.Visibility = Visibility.Visible; // always there, so settings can't get lost
            VM.StartVisibility = S.ShowStart ? Visibility.Visible : Visibility.Collapsed;
            if (!S.ShowRunningApps) { VM.RunningApps.Clear(); VM.RunningVisibility = Visibility.Collapsed; }
            else _ = RefreshRunningAppsAsync();
            _neonStaticPainted = false; // repaint once with the new colours, then let the loop stop if nothing moves
            EnsureRenderLoop();
            _scaleDirty = true; // re-apply the dock size
            bool neonOn = !IsFlat && (S.NeonMode != "Off" || (S.SignalRgbEnabled && S.ZoneEdge));
            NeonGlow.Visibility = NeonCore.Visibility = neonOn ? Visibility.Visible : Visibility.Collapsed;
            ApplyColors();
            ApplyStyle();

            _taskbar.Apply(S.AutoHideTaskbar, S.KeepTaskbarHidden);
            _game.SetEnabled(S.GameModeEnabled);
            ApplyLayer();

            if (S.SignalRgbEnabled) { _srgb.Start(); EnsurePlugin(); }
            else _srgb.Stop();
            // (lighting is driven by CompositionTarget.Rendering)
            if (!S.NeonDefaultsV2) { S.NeonDefaultsV2 = true; if (S.NeonMode == "Flow") S.NeonMode = "Comet"; SaveSettings(); }
            double glow = Math.Clamp(S.NeonGlow, 0, 1);
            NeonGlow.Opacity = glow * 0.9;
            NeonGlow.Visibility = glow <= 0.01 || NeonCore.Visibility != Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            NeonBlur.Radius = 2 + glow * 6;
            if (_modulesReady) ApplyNeonToFloats();
            _lightsWereStreaming = true;
            RenderLights();

            // Windows' own startup list is the truth (the installer sets it too); the setting just mirrors it.
            S.StartWithWindows = StartupService.StartsWithWindows();
            if (_modulesReady) ApplyModuleLayout();
            Dispatcher.BeginInvoke(new Action(Reposition), DispatcherPriority.Loaded);
        }

        private bool _pluginChecked;

        /// <summary>The first time SignalRGB control is on, offer SignalRGB's own add-on installer.</summary>
        private void EnsurePlugin()
        {
            if (_pluginChecked) return;
            _pluginChecked = true;
            SignalRgbService.RemoveLegacyPluginCopy();
            if (!S.SignalRgbLightsAddonOffered)
            {
                S.SignalRgbLightsAddonOffered = true;
                SaveSettings();
                if (SignalRgbService.OpenAddonInstall())
                    Notify("SignalRGB is opening to add SpectraDock. Approve the add-on there, then find \"SpectraDock\" under Devices.");
            }
        }

        private void ApplyColors()
        {
            _primary = ParseColor(S.PrimaryColor, Color.FromRgb(0x2E, 0xE6, 0xC9));
            _accent = ParseColor(S.AccentColor, Color.FromRgb(0xFF, 0xD6, 0x0A));
            if (S.UseWallpaperColors)
            {
                var wc = WallpaperColors.Extract();
                if (wc.HasValue) { _primary = wc.Value.primary; _accent = wc.Value.accent; }
            }
            bool paletteChanged = (VM.PrimaryBrush as SolidColorBrush)?.Color != _primary ||
                                  (VM.AccentBrush as SolidColorBrush)?.Color != _accent;
            VM.PrimaryBrush = Frozen(_primary);
            VM.AccentBrush = Frozen(_accent);
            if (paletteChanged) RebuildTabs();
            _lightsWereStreaming = true; // force a repaint of the default light colors
            _neonStaticPainted = false;
            RenderLights();
        }

        private void ApplyTint()
        {
            double alpha = _noBackdrop ? Math.Max(0.88, S.Tint) : S.Tint;
            VM.TintBrush = Frozen(Color.FromArgb((byte)(alpha * 255), 8, 22, 26));
            // The plain tint replaces the Frosted neon layer, so have that layer rebuilt (and put back) on the next
            // frame. Without this, a restart could leave SignalRGB painting a layer that's no longer on screen.
            _frostBmp = null;
        }

        public static Color ParseColor(string hex, Color fallback)
        {
            try { return (Color)ColorConverter.ConvertFromString(hex); } catch { return fallback; }
        }

        private static SolidColorBrush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        // =====================================================================
        // Tabs & apps
        // =====================================================================

        internal ImageSource SymbolPreview(AppList list, ListIcons.Symbol icon) =>
            ListIcons.Draw(icon, list, VM.PrimaryBrush, VM.AccentBrush);

        internal object ListIcon(AppList list, int size)
        {
            var symbol = ListIcons.Lookup(list.IconKey);
            bool useApp = list.UseAppIcon && !string.IsNullOrEmpty(list.PrimaryAppPath) &&
                list.Apps.Any(a => string.Equals(a.Path, list.PrimaryAppPath, StringComparison.OrdinalIgnoreCase));
            object fallback = symbol == null ? list.Glyph :
                new Image { Width = size, Height = size, Source = SymbolPreview(list, symbol) };
            if (!useApp) return fallback;
            var slot = new ContentControl
            {
                Content = fallback, Width = size, Height = size, FontFamily = Ui.Glyphs,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center, Focusable = false
            };
            LoadPrimaryIcon(slot, list.PrimaryAppPath);
            return slot;
        }

        private static async void LoadPrimaryIcon(ContentControl slot, string path)
        {
            try
            {
                var source = await Task.Run(() => AppCatalog.GetIcon(path));
                if (source != null) slot.Content = new Image { Source = source, Width = slot.Width, Height = slot.Height };
            }
            catch (Exception ex) { Log.Error("Primary app icon", ex); }
        }

        public void RebuildTabs()
        {
            VM.Tabs.Clear();
            VM.Tabs.Add(new TabVM { Id = Settings.TopListId, Name = "Top used (middle-click to open all)", Glyph = "", IsActive = S.ActiveList == Settings.TopListId });
            foreach (var l in S.Lists)
                VM.Tabs.Add(new TabVM { Id = l.Id, Name = l.Name + " (middle-click to open all)", Glyph = ListIcon(l, 24), IsActive = S.ActiveList == l.Id });
        }

        private List<AppEntry> EntriesFor(string listId)
        {
            if (listId == Settings.TopListId)
            {
                // One entry per app: a shortcut and the exe it points to (Steam.lnk and steam.exe) count as the same app,
                // their launches are added together, and the shortcut is shown because it carries the proper name and icon.
                var hidden = new HashSet<string>(S.HiddenFromTop.Select(AppCatalog.AppKey));
                return S.LaunchCounts
                    .Where(kv => AppCatalog.Exists(kv.Key) && !AppCatalog.IsOneOffTool(kv.Key))
                    .Select(kv => new { kv.Key, kv.Value, App = AppCatalog.AppKey(kv.Key) })
                    .Where(x => !hidden.Contains(x.App) && (x.App.EndsWith(".lnk") || AppCatalog.Exists(x.App)))
                    .GroupBy(x => x.App)
                    .Select(g => new
                    {
                        Path = g.OrderByDescending(x => x.Key.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)).ThenByDescending(x => x.Value).First().Key,
                        Count = g.Sum(x => x.Value)
                    })
                    .GroupBy(x => AppCatalog.DisplayName(x.Path), StringComparer.OrdinalIgnoreCase) // same name twice: keep the busier one
                    .Select(g => g.OrderByDescending(x => x.Count).First())
                    .OrderByDescending(x => x.Count)
                    .Take(S.TopCount)
                    // Apps you've dragged into place keep that order; anything new goes after them, busiest first.
                    .Select((x, i) => new { x.Path, Rank = TopRank(x.Path, i) })
                    .OrderBy(x => x.Rank)
                    .Select(x => new AppEntry { Path = x.Path, Name = AppCatalog.DisplayName(x.Path) })
                    .ToList();
            }
            return S.Lists.FirstOrDefault(l => l.Id == listId)?.Apps ?? new List<AppEntry>();
        }

        public void RebuildApps()
        {
            VM.Apps.Clear();
            int slot = 0;
            foreach (var entry in EntriesFor(S.ActiveList))
            {
                if (string.IsNullOrEmpty(entry.Name)) entry.Name = AppCatalog.DisplayName(entry.Path);
                var item = new AppItemVM(entry, AppCatalog.ResolveTarget(entry.Path)) { Slot = slot++ };
                VM.Apps.Add(item);
                Task.Run(() => AppCatalog.GetIcon(entry.Path)).ContinueWith(t =>
                {
                    if (t.Result != null) item.Icon = t.Result;
                }, TaskScheduler.FromCurrentSynchronizationContext());
            }
            VM.EmptyHint = VM.Apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            RetryMissingIcons();
            _ = RefreshRunningAsync();
            _lightsWereStreaming = true;
            RenderLights();
        }

        private int TopRank(string path, int byUse)
        {
            int i = S.TopOrder.IndexOf(AppCatalog.AppKey(path));
            return i >= 0 ? i : 10000 + byUse;
        }

        // ---------- drag to rearrange ----------
        // Press on an app and move it a few pixels: it follows the cursor along the dock and the others make room.
        // Letting go saves the order (in your list, or as the Top used order) and doesn't launch anything.

        private AppItemVM _dragApp;
        private Point _dragFrom;
        private bool _reordering, _suppressClick;

        private void App_PreviewLeftDown(object sender, MouseButtonEventArgs e)
        {
            _suppressClick = false;
            if (!(((FrameworkElement)sender).Tag is AppItemVM app)) return;
            _dragApp = app;
            _dragFrom = e.GetPosition(AppsList);
        }

        private void Apps_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_dragApp == null) return;
            if (e.LeftButton != MouseButtonState.Pressed) { EndReorder(false); return; }
            var pos = e.GetPosition(AppsList);
            if (!_reordering)
            {
                if (Math.Abs(pos.X - _dragFrom.X) < 8 && Math.Abs(pos.Y - _dragFrom.Y) < 8) return;
                _reordering = true;
                CloseRecentPopup();
                AppsList.CaptureMouse();
                SetDragLook(_dragApp, true);
            }
            int from = VM.Apps.IndexOf(_dragApp);
            int to = IndexAt(pos);
            if (from >= 0 && to >= 0 && to != from)
            {
                VM.Apps.Move(from, to);
                SetDragLook(_dragApp, true); // the container is reused after a move; keep it dimmed
            }
            e.Handled = true;
        }

        private void Apps_PreviewLeftUp(object sender, MouseButtonEventArgs e)
        {
            if (_reordering) { e.Handled = true; _suppressClick = true; EndReorder(true); }
            else _dragApp = null;
        }

        private void Apps_LostCapture(object sender, MouseEventArgs e)
        {
            if (_reordering) EndReorder(true);
        }

        private void EndReorder(bool save)
        {
            var app = _dragApp;
            bool was = _reordering;
            _dragApp = null; _reordering = false;
            if (AppsList.IsMouseCaptured) AppsList.ReleaseMouseCapture();
            if (!was || app == null) return;
            SetDragLook(app, false);
            for (int i = 0; i < VM.Apps.Count; i++) VM.Apps[i].Slot = i;
            if (save) SaveAppOrder();
            RenderLights();
        }

        private void SaveAppOrder()
        {
            var list = S.Lists.FirstOrDefault(l => l.Id == S.ActiveList);
            if (list != null)
                list.Apps = VM.Apps.Select(a => a.Entry).ToList();
            else if (S.ActiveList == Settings.TopListId)
                S.TopOrder = VM.Apps.Select(a => AppCatalog.AppKey(a.Path)).ToList();
            SaveSettings();
        }

        /// <summary>Which position the cursor is over, along the dock's direction.</summary>
        private int IndexAt(Point pos)
        {
            int n = VM.Apps.Count;
            if (n == 0) return -1;
            var first = AppsList.ItemContainerGenerator.ContainerFromIndex(0) as FrameworkElement;
            var last = AppsList.ItemContainerGenerator.ContainerFromIndex(n - 1) as FrameworkElement;
            if (first == null || last == null) return -1;
            Point a = first.TranslatePoint(new Point(0, 0), AppsList), b = last.TranslatePoint(new Point(0, 0), AppsList);
            bool horizontal = n < 2 ? first.ActualWidth >= first.ActualHeight : Math.Abs(b.X - a.X) > Math.Abs(b.Y - a.Y);
            for (int i = 0; i < n; i++)
            {
                if (!(AppsList.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement c)) continue;
                var o = c.TranslatePoint(new Point(0, 0), AppsList);
                double end = horizontal ? o.X + c.ActualWidth : o.Y + c.ActualHeight;
                if ((horizontal ? pos.X : pos.Y) < end) return i;
            }
            return n - 1;
        }

        private void SetDragLook(AppItemVM app, bool dragging)
        {
            int i = VM.Apps.IndexOf(app);
            if (i >= 0 && AppsList.ItemContainerGenerator.ContainerFromIndex(i) is UIElement c)
            {
                c.Opacity = dragging ? 0.55 : 1.0;
                Panel.SetZIndex(c, dragging ? 1 : 0);
            }
            Cursor = dragging ? Cursors.SizeAll : null;
        }

        private int _iconRetryGen;

        /// <summary>Right after sign-in Windows' icon service isn't ready, so some icons come back empty.
        /// Keep asking for the missing ones for a couple of minutes instead of leaving blank tiles.</summary>
        private async void RetryMissingIcons()
        {
            int gen = ++_iconRetryGen;
            foreach (int delay in new[] { 1500, 4000, 8000, 15000, 30000, 60000, 120000 })
            {
                await Task.Delay(delay);
                if (gen != _iconRetryGen) return; // the list was rebuilt; that rebuild runs its own retries
                var missing = VM.Apps.Where(a => a.Icon == null).ToList();
                if (missing.Count == 0) return;
                foreach (var a in missing)
                {
                    var img = await Task.Run(() => AppCatalog.GetIcon(a.Path));
                    if (img != null) a.Icon = img;
                }
                Log.Info($"Icon retry: {missing.Count(a => a.Icon == null)} of {missing.Count} still missing");
            }
        }

        private void SwitchList(string id)
        {
            S.ActiveList = id;
            foreach (var t in VM.Tabs) t.IsActive = t.Id == id;
            SaveSettings();
            RebuildApps();
        }

        private void Tab_Click(object sender, RoutedEventArgs e)
        {
            if (!(((FrameworkElement)sender).Tag is TabVM tab)) return;
            _manualList = tab.Id;
            _contextActive = false;
            _context?.UserChoseList();
            SwitchList(tab.Id);
        }

        private void Tab_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Middle || !(((FrameworkElement)sender).Tag is TabVM tab)) return;
            e.Handled = true;
            var running = AppCatalog.RunningExePaths();
            foreach (var entry in EntriesFor(tab.Id))
                if (!running.Contains(AppCatalog.ResolveTarget(entry.Path))) AppCatalog.Launch(entry.Path, entry.Args);
        }

        private async Task RefreshRunningAsync()
        {
            var running = await Task.Run(() => AppCatalog.RunningExePaths());
            foreach (var a in VM.Apps) a.IsRunning = running.Contains(a.ExePath);
        }

        private async Task SeedUsageAsync()
        {
            var counts = await Task.Run(() => AppCatalog.ReadUserAssist());
            foreach (var kv in counts.OrderByDescending(k => k.Value).Take(20))
                if (!S.LaunchCounts.ContainsKey(kv.Key)) S.LaunchCounts[kv.Key] = kv.Value;
            S.Seeded = true;
            SaveSettings();
            if (S.ActiveList == Settings.TopListId) RebuildApps();
            Log.Info($"Seeded {counts.Count} apps from Windows usage history");
        }

        private void CountLaunch(string path)
        {
            S.LaunchCounts[path] = S.LaunchCounts.TryGetValue(path, out int c) ? c + 1 : 1;
            SaveSettings();
        }

        private void CheckProfiles()
        {
            int hour = DateTime.Now.Hour;
            foreach (var l in S.Lists)
            {
                if (!l.ActiveFrom.HasValue || !l.ActiveTo.HasValue) { _profilesActive.Remove(l.Id); continue; }
                int from = l.ActiveFrom.Value, to = l.ActiveTo.Value;
                bool inside = from <= to ? hour >= from && hour < to : hour >= from || hour < to;
                if (inside && _profilesActive.Add(l.Id) && S.ActiveList != l.Id) SwitchList(l.Id);
                else if (!inside) _profilesActive.Remove(l.Id);
            }
        }

        // ---------- app clicks ----------

        private void App_LeftUp(object sender, MouseButtonEventArgs e)
        {
            if (!(((FrameworkElement)sender).Tag is AppItemVM app)) return;
            if (_suppressClick) { _suppressClick = false; return; } // that press was a drag, not a click
            CloseRecentPopup();
            bool forceNew = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            if (!forceNew && app.IsRunning && AppCatalog.FocusExisting(app.ExePath)) return;
            AppCatalog.Launch(app.Path, app.Entry.Args);
            CountLaunch(app.Path);
            Bounce((FrameworkElement)sender);
            app.IsRunning = true;
        }

        private void Bounce(FrameworkElement slot)
        {
            // Transforms declared in a DataTemplate are frozen and shared, so give each slot its own.
            if (!(slot.RenderTransform is TranslateTransform tt) || tt.IsFrozen)
            {
                tt = new TranslateTransform();
                slot.RenderTransform = tt;
            }
            double up = S.Vertical ? 0 : (S.HorizontalEdge == "Top" ? 8 : -8);
            double side = !S.Vertical ? 0 : (S.VerticalEdge == "Right" ? -8 : 8);
            var dp = S.Vertical ? TranslateTransform.XProperty : TranslateTransform.YProperty;
            double amount = S.Vertical ? side : up;
            var anim = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(650) };
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(amount, KeyTime.FromPercent(0.3), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.6), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(amount / 3, KeyTime.FromPercent(0.8)));
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1.0)));
            tt.BeginAnimation(dp, anim);
        }

        private void App_RightUp(object sender, MouseButtonEventArgs e)
        {
            if (!(((FrameworkElement)sender).Tag is AppItemVM app)) return;
            e.Handled = true;
            CloseRecentPopup();
            ShowAppMenu((FrameworkElement)sender, app);
        }

        private void ShowAppMenu(FrameworkElement target, AppItemVM app)
        {
            var popup = NewPopup(target);
            var stack = new StackPanel { MinWidth = 210 };
            stack.Children.Add(new TextBlock { Text = app.Name, Opacity = 0.65, FontSize = 12, Margin = new Thickness(8, 2, 8, 6), TextTrimming = TextTrimming.CharacterEllipsis });

            void Item(object glyph, string text, Action act, bool danger = false, double indent = 0)
            {
                var b = MenuButton(glyph, text, danger, indent);
                b.Click += (s, e) => { popup.IsOpen = false; act(); };
                stack.Children.Add(b);
            }

            Item("", "Open", () => { if (!(app.IsRunning && AppCatalog.FocusExisting(app.ExePath))) { AppCatalog.Launch(app.Path, app.Entry.Args); CountLaunch(app.Path); } });
            Item("", "Open new window", () => { AppCatalog.Launch(app.Path, app.Entry.Args); CountLaunch(app.Path); });
            stack.Children.Add(new TextBlock { Text = "Add to list", Opacity = 0.65, FontSize = 12, Margin = new Thickness(8, 6, 8, 2) });
            foreach (var list in S.Lists.Where(l => l.Id != S.ActiveList))
            {
                var l = list;
                Item(ListIcon(l, 18), l.Name, () => AddToList(l, app.Path), indent: 14);
            }
            Item("", "New list…", () =>
            {
                var l = new AppList { Name = "List " + (S.Lists.Count + 1), Glyph = "" };
                S.Lists.Add(l);
                AddToList(l, app.Path);
                RebuildTabs();
            }, indent: 14);
            if (!Targets.IsSpecial(app.Path))
                Item("", "Open file location", () => AppCatalog.OpenFileLocation(app.Path));
            Item("", "Remove from dock", () => RemoveFromCurrent(app));

            var uninstall = UninstallService.Find(app.Path);
            if (uninstall == null && Targets.IsStore(app.Path) && Targets.StorePackage(app.Path) is string pkg)
                uninstall = new UninstallInfo { DisplayName = app.Name, Publisher = "Microsoft Store app", SizeText = "Store app", PackageFullName = pkg };
            if (uninstall != null)
                Item("", "Uninstall…", () => ConfirmUninstall(app, uninstall), danger: true);

            popup.Child = PopupChrome(stack);
            popup.IsOpen = true;
        }

        private void AddToList(AppList list, string path, string name = null)
        {
            if (!list.Apps.Any(a => a.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
                list.Apps.Add(new AppEntry { Path = path, Name = name ?? AppCatalog.DisplayName(path) });
            SaveSettings();
            Notify($"Added to {list.Name}");
        }

        private void RemoveFromCurrent(AppItemVM app)
        {
            if (S.ActiveList == Settings.TopListId)
            {
                if (!S.HiddenFromTop.Contains(app.Path, StringComparer.OrdinalIgnoreCase)) S.HiddenFromTop.Add(app.Path);
            }
            else
            {
                S.Lists.FirstOrDefault(l => l.Id == S.ActiveList)?.Apps
                    .RemoveAll(a => a.Path.Equals(app.Path, StringComparison.OrdinalIgnoreCase));
            }
            RebuildTabs();
            SaveSettings();
            RebuildApps();
        }

        private async void ConfirmUninstall(AppItemVM app, UninstallInfo info)
        {
            var dlg = new ConfirmDialog(info.DisplayName, info.Publisher, info.SizeText,
                info.IsStoreApp ? "This Microsoft Store app will be removed for your account."
                                : "The app's own uninstaller will run. Windows may ask for admin approval.") { Owner = this };
            if (dlg.ShowDialog() != true) return;
            try
            {
                Notify($"Uninstalling {info.DisplayName}…");
                bool gone = await UninstallService.UninstallAsync(info, app.Path);
                if (gone)
                {
                    foreach (var l in S.Lists) l.Apps.RemoveAll(a => a.Path.Equals(app.Path, StringComparison.OrdinalIgnoreCase));
                    RebuildTabs();
                    S.LaunchCounts.Remove(app.Path);
                    SaveSettings();
                    RebuildApps();
                    Notify($"{info.DisplayName} uninstalled");
                    if (S.ScanLeftovers && !info.IsStoreApp)
                    {
                        var leftovers = await Task.Run(() => LeftoverFinder.Find(info, app.ExePath));
                        if (leftovers.Count > 0) new LeftoversWindow(info.DisplayName, leftovers) { Owner = this }.ShowDialog();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("Uninstall", ex);
                MessageBox.Show(this, "The uninstall didn't finish: " + ex.Message, "SpectraDock", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // ---------- recent files on hover ----------

        private Popup _recentPopup;
        private FrameworkElement _recentTarget;
        private readonly DispatcherTimer _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        private PreviewWindow _preview;
        private readonly DispatcherTimer _hoverCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        private bool _hoverWired;

        private void App_MouseEnter(object sender, MouseEventArgs e)
        {
            AnimateIcon(sender, true);
            WireHover();
            _recentTarget = (FrameworkElement)sender;
            _hoverTimer.Stop();
            _hoverTimer.Start();
        }

        private void Running_MouseEnter(object sender, MouseEventArgs e) => App_MouseEnter(sender, e);

        private void App_MouseLeave(object sender, MouseEventArgs e)
        {
            AnimateIcon(sender, false);
            _hoverTimer.Stop();
            _hoverCloseTimer.Start();
        }

        // Animate only the image. Slot hit testing, drag targets and the launch bounce stay independent.
        private void AnimateIcon(object sender, bool entering)
        {
            var tile = sender as Border ?? (sender as Grid)?.Children.OfType<Border>().FirstOrDefault();
            if (tile?.Child is not Image icon) return;
            if (!S.AnimateIcons || !SystemParameters.ClientAreaAnimation || _editMode)
            {
                icon.RenderTransform = Transform.Identity;
                return;
            }
            if (icon.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
            {
                if (!entering) return;
                icon.RenderTransformOrigin = new Point(.5, .5);
                icon.RenderTransform = scale = new ScaleTransform();
            }
            double target = entering ? 1.20 : 1;
            var motion = new DoubleAnimation(scale.ScaleX, target, TimeSpan.FromMilliseconds(entering ? 125 : 160))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            scale.ScaleX = scale.ScaleY = target;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, motion);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, motion);
        }

        private void WireHover()
        {
            if (_hoverWired) return;
            _hoverWired = true;
            _hoverTimer.Tick += async (s, e) =>
            {
                _hoverTimer.Stop();
                var target = _recentTarget;
                if (target == null || !target.IsMouseOver || _reordering) return;
                if (_preview != null && _previewAnchor == target) return; // already showing this one

                // Pinned app: its open windows (if it's running) plus recent files. Running app: its open windows.
                AppItemVM app = target.Tag as AppItemVM;
                RunningAppVM running = target.Tag as RunningAppVM;
                if (app == null && running == null) return;
                string exe = app != null ? app.Path : running.App.ExePath;
                var (windows, files) = await Task.Run(() =>
                {
                    var w = S.ShowWindowPreviews ? PreviewWindow.WindowsOf(AppCatalog.ResolveTarget(exe)) : new List<PreviewWindow.Target>();
                    var f = app != null ? AppCatalog.RecentFilesFor(app.Path) : new List<string>();
                    return (w, f);
                });
                if (!target.IsMouseOver || _reordering) return;
                if (windows.Count > 0)
                    ShowPreview(target, app?.Name ?? running.App.Name, app?.Icon ?? running.Icon, windows, files);
                else if (files.Count > 0 && app != null)
                    ShowRecent(target, app, files);
            };
            _hoverCloseTimer.Tick += (s, e) =>
            {
                if (_recentPopup == null && _preview == null) { _hoverCloseTimer.Stop(); return; }
                bool overPopup = _recentPopup?.Child?.IsMouseOver == true || _preview?.IsMouseOver == true;
                bool overTarget = _recentTarget?.IsMouseOver == true;
                if (!overPopup && !overTarget) CloseRecentPopup();
            };
        }

        private void ShowRecent(FrameworkElement target, AppItemVM app, List<string> files)
        {
            CloseRecentPopup();
            var stack = new StackPanel { MinWidth = 220, MaxWidth = 320 };
            stack.Children.Add(new TextBlock { Text = "Recent in " + app.Name, Opacity = 0.65, FontSize = 12, Margin = new Thickness(8, 2, 8, 6) });
            _recentPopup = NewPopup(target);
            _recentPopup.StaysOpen = true;
            foreach (var f in files)
            {
                string file = f;
                var b = MenuButton("", System.IO.Path.GetFileName(file));
                b.ToolTip = file;
                b.Click += (s, e) => { CloseRecentPopup(); AppCatalog.Launch(app.Path, fileToOpen: file); CountLaunch(app.Path); };
                stack.Children.Add(b);
            }
            _recentPopup.Child = PopupChrome(stack);
            _recentPopup.Child.MouseLeave += (s, e) => _hoverCloseTimer.Start();
            _recentPopup.IsOpen = true;
            _hoverCloseTimer.Start();
        }

        private void CloseRecentPopup()
        {
            _hoverCloseTimer.Stop();
            if (_recentPopup != null) { _recentPopup.IsOpen = false; _recentPopup = null; }
            ClosePreview();
        }

        // ---------- window previews ----------

        private FrameworkElement _previewAnchor;

        private void ShowPreview(FrameworkElement target, string name, ImageSource icon, List<PreviewWindow.Target> windows, List<string> files)
        {
            CloseRecentPopup();
            string edge = PopupPlacement(target) switch
            {
                PlacementMode.Bottom => "Top",
                PlacementMode.Right => "Left",
                PlacementMode.Left => "Right",
                _ => "Bottom"
            };
            _preview = new PreviewWindow(target, edge, name, icon, windows, files, VM.AccentBrush);
            _previewAnchor = target;
            // The preview shows the name, so hide the icon's own tooltip while it's open.
            ToolTipService.SetIsEnabled(target, false);
            var closing = _preview;
            closing.Closed += (s, e) =>
            {
                ToolTipService.SetIsEnabled(target, true);
                if (_preview == closing) { _preview = null; _previewAnchor = null; }
            };
            closing.Emptied += () => _ = RefreshRunningAsync();
            _preview.Show();
        }

        private void ClosePreview()
        {
            var p = _preview;
            _preview = null; _previewAnchor = null;
            try { p?.Close(); } catch { }
        }

        // ---------- drag & drop ----------

        private void App_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void App_Drop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (!(((FrameworkElement)sender).Tag is AppItemVM app) || !(e.Data.GetData(DataFormats.FileDrop) is string[] files)) return;
            foreach (var f in files) AppCatalog.Launch(app.Path, fileToOpen: f);
            CountLaunch(app.Path);
        }

        /// <summary>A web address dragged from a browser (the address bar, a link or a tab), if any.</summary>
        private static string DroppedUrl(IDataObject data)
        {
            try
            {
                foreach (var fmt in new[] { "UniformResourceLocatorW", "UniformResourceLocator", DataFormats.UnicodeText, DataFormats.Text })
                {
                    if (!data.GetDataPresent(fmt)) continue;
                    object o = data.GetData(fmt);
                    string text = o is System.IO.MemoryStream ms
                        ? (fmt.EndsWith("W") ? System.Text.Encoding.Unicode : System.Text.Encoding.Default).GetString(ms.ToArray())
                        : o as string;
                    text = text?.Split('\0', '\r', '\n')[0].Trim();
                    if (Targets.IsWeb(text)) return Targets.NormalizeUrl(text);
                }
            }
            catch { }
            return null;
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) || DroppedUrl(e.Data) != null ? DragDropEffects.Link : DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null && DroppedUrl(e.Data) is string url) files = new[] { url };
            if (files == null) return;
            var pinnable = files.Where(f => Targets.IsWeb(f) || new[] { ".exe", ".lnk", ".url", ".bat", ".cmd" }
                .Contains(System.IO.Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)).ToList();
            if (pinnable.Count == 0) return;

            AppList target = S.Lists.FirstOrDefault(l => l.Id == S.ActiveList);
            if (target == null)
            {
                target = S.Lists.FirstOrDefault(l => l.Name == "Pinned");
                if (target == null)
                {
                    target = new AppList { Name = "Pinned", Glyph = "" };
                    S.Lists.Insert(0, target);
                }
            }
            foreach (var f in pinnable)
                if (!target.Apps.Any(a => a.Path.Equals(f, StringComparison.OrdinalIgnoreCase)))
                    target.Apps.Add(new AppEntry { Path = f, Name = AppCatalog.DisplayName(f) });
            SaveSettings();
            if (S.ActiveList != target.Id) { S.ActiveList = target.Id; RebuildTabs(); }
            RebuildApps();
        }

        // =====================================================================
        // Sensors, gauges, alerts
        // =====================================================================

        private SensorData _last = new SensorData();

        private void OnSensors(SensorData d)
        {
            _last = d;
            _helperStatus = _sensors.HelperStatus;

            UpdateGauge(VM.Cpu, d.CpuTemp, d.CpuTemp.HasValue ? d.CpuTemp.Value / 100 : (d.CpuLoad ?? 0) / 100,
                d.CpuTemp.HasValue ? $"{d.CpuTemp:0}°" : "--", S.CpuLimit,
                $"{d.CpuName ?? "CPU"}\nTemperature: {Fmt(d.CpuTemp, "°C")}   Load: {Fmt(d.CpuLoad, "%")}" +
                (d.CpuClockGhz.HasValue ? $"   {d.CpuClockGhz:0.0} GHz" : "") +
                (d.CpuTempSource == "motherboard" ? "\n(from the motherboard's CPU sensor)" : d.CpuTempSource == "acpi" ? "\n(estimate from Windows' thermal zone)" : "") +
                (d.CpuNeedsPawnIo ? "\nFor the processor's own temperature, install the free PawnIO driver: Settings › Gauges" : ""));
            if (d.CpuNeedsPawnIo && !_pawnNoticeShown)
            {
                _pawnNoticeShown = true;
                if (!S.PawnIoOffered)
                {
                    S.PawnIoOffered = true;
                    SaveSettings();
                    Dispatcher.BeginInvoke(new Action(OfferPawnIo), System.Windows.Threading.DispatcherPriority.Background);
                }
            }

            UpdateGauge(VM.Gpu, d.GpuTemp, (d.GpuTemp ?? 0) / 100,
                d.GpuTemp.HasValue ? $"{d.GpuTemp:0}°" : "--", S.GpuLimit,
                $"{d.GpuName ?? "GPU"}\nTemperature: {Fmt(d.GpuTemp, "°C")}   Load: {Fmt(d.GpuLoad, "%")}");

            UpdateGauge(VM.Ram, d.RamLoad, (d.RamLoad ?? 0) / 100,
                d.RamLoad.HasValue ? $"{d.RamLoad:0}%" : "--", S.RamLimit,
                $"Memory\nIn use: {Fmt(d.RamUsedGb, " GB", "0.0")} of {Fmt(d.RamTotalGb, " GB", "0")}   Load: {Fmt(d.RamLoad, "%")}" +
                (d.RamTemp.HasValue ? $"\nRAM temperature: {d.RamTemp:0}°C" : "\nRAM temperature: no sensor on these modules"));

            if (!_sensors.HelperConnected)
            {
                VM.Cpu.Detail += "\n\n" + _helperStatus;
                VM.Gpu.Detail += "\n\n" + _helperStatus;
            }

            UpdateAlertEffect();
            _overlay?.SetText($"CPU {Fmt(d.CpuTemp, "°")}   GPU {Fmt(d.GpuTemp, "°")}   RAM {Fmt(d.RamLoad, "%")}");
        }

        /// <summary>Asked once per PC: the CPU temperature needs PawnIO, so offer to install it (one admin prompt).</summary>
        private void OfferPawnIo()
        {
            var r = MessageBox.Show("To show the CPU temperature on this PC, SpectraDock needs PawnIO, a free, signed driver " +
                "used by LibreHardwareMonitor and other hardware monitors.\n\nInstall it now? Windows will ask for admin approval once, " +
                "then it installs quietly from PawnIO's official release.", "SpectraDock: CPU temperature",
                MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (r == MessageBoxResult.Yes) _ = InstallPawnIoAsync();
            else Notify("You can install PawnIO any time from Settings › Gauges and alerts.");
        }

        public async System.Threading.Tasks.Task<int> InstallPawnIoAsync()
        {
            Notify("Installing PawnIO…");
            int code = await PawnIoSetup.RequestInstallAsync();
            if (code == PawnIoSetup.Ok) Notify("PawnIO installed. The CPU temperature appears in about 15 seconds.");
            else if (code == PawnIoSetup.RestartNeeded) Notify("PawnIO installed. Restart the PC once for the CPU temperature to appear.");
            else if (code == PawnIoSetup.Declined) Notify("Admin approval was declined, so PawnIO wasn't installed.");
            else Notify("PawnIO couldn't be installed automatically. Settings › Gauges has a download link.");
            return code;
        }

        private static string Fmt(double? v, string unit, string format = "0") => v.HasValue ? v.Value.ToString(format) + unit : "--";

        private void UpdateGauge(GaugeVM g, double? reading, double fill, string text, double limit, string detail)
        {
            g.Reading = reading;
            g.Value = Math.Clamp(fill, 0, 1);
            g.Text = text;
            g.Detail = detail;
            if (reading.HasValue) g.Push(reading.Value);

            bool over = S.AlertsEnabled && reading.HasValue && reading.Value >= limit;
            g.OverLimitSeconds = over ? g.OverLimitSeconds + 1 : 0;
            bool alert = g.OverLimitSeconds >= 5;
            if (alert && !g.IsAlert && (DateTime.Now - g.LastNotified).TotalMinutes >= 2)
            {
                g.LastNotified = DateTime.Now;
                string unit = g.Kind == "ram" ? "%" : "°C";
                Notify($"{g.Label} is at {reading:0}{unit} (your limit is {limit:0}{unit})", warning: true);
            }
            g.IsAlert = alert;

            // Teal when comfortable, accent (yellow) within 15 of the limit, red at the limit.
            if (!(S.SignalRgbEnabled && S.ZoneRings && _srgb.IsStreaming))
            {
                Color c = !reading.HasValue ? _primary : reading.Value >= limit ? AlertRed : reading.Value >= limit - 15 ? _accent : _primary;
                if (!(g.Brush is SolidColorBrush sb) || sb.Color != c) g.Brush = Frozen(c);
            }
        }

        private void UpdateAlertEffect()
        {
            if (!S.SignalRgbEnabled || string.IsNullOrWhiteSpace(S.AlertEffect)) return;
            bool anyAlert = VM.Cpu.IsAlert || VM.Gpu.IsAlert || VM.Ram.IsAlert;
            if (anyAlert && !_alertEffectActive)
            {
                _alertEffectActive = true;
                _ = OverrideEffectAsync(S.AlertEffect);
            }
            else if (!anyAlert && _alertEffectActive)
            {
                _alertEffectActive = false;
                RestoreEffect(_game.Active && !string.IsNullOrWhiteSpace(S.GameEffect) ? S.GameEffect : null);
            }
        }

        private async Task OverrideEffectAsync(string effect)
        {
            if (_effectBeforeOverride == null)
                _effectBeforeOverride = await SignalRgbService.GetCurrentEffectAsync() ?? S.NormalEffect;
            SignalRgbService.ApplyEffect(effect);
        }

        private void RestoreEffect(string instead = null)
        {
            if (!string.IsNullOrWhiteSpace(instead)) { SignalRgbService.ApplyEffect(instead); return; }
            string back = _effectBeforeOverride ?? S.NormalEffect;
            _effectBeforeOverride = null;
            if (!string.IsNullOrWhiteSpace(back)) SignalRgbService.ApplyEffect(back);
        }

        // ---------- gauge popups ----------

        private void Gauge_ToolTipOpening(object sender, ToolTipEventArgs e)
        {
            var el = (FrameworkElement)sender;
            GaugeVM g = GaugeFor(el);
            var panel = new StackPanel { Margin = new Thickness(2) };
            panel.Children.Add(new TextBlock { Text = g.Detail, Foreground = Brushes.White, FontSize = 12 });
            panel.Children.Add(Sparkline(g, 220, 46));
            panel.Children.Add(new TextBlock { Text = "Last 10 minutes · click for top apps", Opacity = 0.6, FontSize = 11, Foreground = Brushes.White });
            el.ToolTip = new ToolTip
            {
                Content = panel,
                Background = new SolidColorBrush(Color.FromArgb(240, 16, 36, 40)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)),
                Foreground = Brushes.White
            };
        }

        private GaugeVM GaugeFor(FrameworkElement el) => (string)el.Tag == "gpu" ? VM.Gpu : (string)el.Tag == "ram" ? VM.Ram : VM.Cpu;

        private FrameworkElement Sparkline(GaugeVM g, double w, double h)
        {
            var canvas = new Canvas { Width = w, Height = h, Margin = new Thickness(0, 6, 0, 4) };
            canvas.Children.Add(new Rectangle { Width = w, Height = h, Fill = new SolidColorBrush(Color.FromArgb(25, 255, 255, 255)), RadiusX = 4, RadiusY = 4 });
            var data = g.History.ToArray();
            if (data.Length >= 2)
            {
                double min = Math.Min(data.Min(), 20), max = Math.Max(data.Max(), g.Kind == "ram" ? 100 : 90);
                var line = new Polyline { Stroke = g.Brush, StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round };
                for (int i = 0; i < data.Length; i++)
                    line.Points.Add(new Point(i * (w - 4) / (data.Length - 1) + 2, h - 3 - (data[i] - min) / (max - min) * (h - 6)));
                canvas.Children.Add(line);
            }
            return canvas;
        }

        private void Gauge_Click(object sender, MouseButtonEventArgs e)
        {
            var el = (FrameworkElement)sender;
            GaugeVM g = GaugeFor(el);
            var popup = NewPopup(el);
            var stack = new StackPanel { Width = 250 };
            stack.Children.Add(new TextBlock { Text = g.Detail, FontSize = 12, Margin = new Thickness(6, 2, 6, 0), TextWrapping = TextWrapping.Wrap });
            var spark = Sparkline(g, 236, 50);
            spark.Margin = new Thickness(6, 6, 6, 6);
            stack.Children.Add(spark);
            stack.Children.Add(new TextBlock { Text = "Who's hogging it?", Opacity = 0.65, FontSize = 12, Margin = new Thickness(6, 4, 6, 2) });
            var list = new StackPanel();
            list.Children.Add(new TextBlock { Text = "Measuring…", Opacity = 0.6, Margin = new Thickness(6, 4, 6, 4) });
            stack.Children.Add(list);
            popup.Child = PopupChrome(stack);
            popup.IsOpen = true;
            _ = FillHogsAsync(g.Kind, list);
        }

        private async Task FillHogsAsync(string kind, StackPanel list)
        {
            var top = await Task.Run(() => kind == "ram" ? ProcessStats.TopRam() : kind == "gpu" ? ProcessStats.TopGpu() : ProcessStats.TopCpu());
            list.Children.Clear();
            if (top.Count == 0) { list.Children.Add(new TextBlock { Text = "Nothing to show", Opacity = 0.6, Margin = new Thickness(6, 4, 6, 4) }); return; }
            foreach (var p in top)
            {
                var row = new Grid { Margin = new Thickness(6, 2, 2, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var name = new TextBlock { Text = p.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                var val = new TextBlock { Text = p.Value, Opacity = 0.75, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                var end = new Button { Content = "End", Padding = new Thickness(10, 3, 10, 3), Style = (Style)FindResource("GlassButton"),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(160, 255, 120, 110)), Foreground = new SolidColorBrush(Color.FromRgb(255, 138, 128)) };
                string procName = p.Name;
                end.Click += async (s, e) =>
                {
                    int n = ProcessStats.EndByName(procName);
                    Notify(n > 0 ? $"Ended {procName}" : $"Couldn't end {procName} (it may need admin rights)");
                    await FillHogsAsync(kind, list);
                };
                Grid.SetColumn(val, 1);
                Grid.SetColumn(end, 2);
                row.Children.Add(name); row.Children.Add(val); row.Children.Add(end);
                list.Children.Add(row);
            }
        }

        // =====================================================================
        // Media, audio, orientation, settings buttons
        // =====================================================================

        private void OnMediaChanged()
        {
            VM.HasMedia = _media.HasSession && !string.IsNullOrWhiteSpace(_media.Title);
            VM.MediaTitle = string.IsNullOrWhiteSpace(_media.Artist) ? _media.Title : $"{_media.Title} — {_media.Artist}";
            VM.MediaTooltip = VM.MediaTitle;
            VM.PlayGlyph = _media.IsPlaying ? "" : "";
        }

        private void MediaPrev_Click(object sender, RoutedEventArgs e) => _media.Previous();
        private void MediaPlay_Click(object sender, RoutedEventArgs e) => _media.PlayPause();
        private void MediaNext_Click(object sender, RoutedEventArgs e) => _media.Next();

        private AudioMixerWindow _mixer;
        private DateTime _mixerClosedAt;

        /// <summary>The sound mixer: devices, apps, volumes, drag an app to another device.</summary>
        private void Audio_Click(object sender, RoutedEventArgs e)
        {
            if (_mixer != null) { _mixer.Close(); return; }
            // Clicking the button while the mixer is open closes it (it closes as soon as the dock is clicked).
            if ((DateTime.Now - _mixerClosedAt).TotalMilliseconds < 350) return;
            _mixer = new AudioMixerWindow(this, AudioButton);
            _mixer.Closed += (s, a) => { _mixer = null; _mixerClosedAt = DateTime.Now; };
            _mixer.Show();
            _mixer.Activate();
        }

        /// <summary>Right-click: the quick list to switch the default device.</summary>
        private void Audio_RightClick(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            var popup = NewPopup(AudioButton);
            var stack = new StackPanel { MinWidth = 230 };
            stack.Children.Add(new TextBlock { Text = "Play sound through", Opacity = 0.65, FontSize = 12, Margin = new Thickness(8, 2, 8, 6) });
            foreach (var dev in AudioService.GetOutputs())
            {
                var d = dev;
                var b = MenuButton(d.IsDefault ? "" : "", d.Name);
                if (d.IsDefault) b.Foreground = VM.AccentBrush;
                b.Click += (s, a) =>
                {
                    popup.IsOpen = false;
                    if (!AudioService.SetDefault(d.Id)) Notify("Couldn't switch the audio device");
                };
                stack.Children.Add(b);
            }
            if (stack.Children.Count == 1) stack.Children.Add(new TextBlock { Text = "No playback devices found", Margin = new Thickness(8) });
            popup.Child = PopupChrome(stack);
            popup.IsOpen = true;
        }

        private void Orientation_Click(object sender, RoutedEventArgs e)
        {
            S.Vertical = !S.Vertical;
            SaveSettings();
            ApplySettings();
        }

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            // While an update is waiting, the (yellow) Settings button opens it.
            if (_pendingUpdate != null) { ShowUpdateWindow(_pendingUpdate); return; }
            OpenSettings();
        }

        public void OpenSettings() => OpenSettings(null);

        public void OpenSettings(string page)
        {
            if (_settingsWindow != null && _settingsWindow.IsLoaded)
            {
                if (page != null) _settingsWindow.ShowPage(page);
                _settingsWindow.Activate();
                return;
            }
            _settingsWindow = new SettingsWindow(this);
            if (page != null) _settingsWindow.ShowPage(page);
            _settingsWindow.Closed += (s, e) => _settingsWindow = null; // let the closed window's memory go
            _settingsWindow.Show();
        }

        public string SensorStatus => _sensors.HelperConnected ? "Connected" : _helperStatus;
        public SensorData LastSensors => _last;
        private bool _pawnNoticeShown;
        public bool SignalRgbStreaming => _srgb.IsStreaming;
        public int SignalRgbProtocol => _srgb.Protocol;

        // =====================================================================
        // Context-aware dock
        // =====================================================================

        private void OnContextList(string listId)
        {
            if (listId == null)
            {
                if (!_contextActive) return;
                _contextActive = false;
                string back = _manualList ?? Settings.TopListId;
                if (S.ActiveList != back) ShowListTemporarily(back);
                return;
            }
            if (S.ActiveList == listId) return;
            if (!_contextActive) _manualList = S.ActiveList;
            _contextActive = true;
            ShowListTemporarily(listId);
        }

        // Switches the visible list without saving it, so a restart opens your own list, not the automatic one.
        private void ShowListTemporarily(string id)
        {
            if (id != Settings.TopListId && !S.Lists.Any(l => l.Id == id)) id = Settings.TopListId;
            S.ActiveList = id;
            foreach (var t in VM.Tabs) t.IsActive = t.Id == id;
            RebuildApps();
        }

        // =====================================================================
        // Downloads shelf
        // =====================================================================

        private void UpdateDownloadsBadge()
        {
            if (!S.ShowDownloads) { VM.DownloadsBadge = ""; return; }
            int n = _downloads.CountSince(S.DownloadsSeen);
            VM.DownloadsBadge = n <= 0 ? "" : n > 9 ? "9+" : n.ToString();
        }

        private void Downloads_Click(object sender, RoutedEventArgs e)
        {
            S.DownloadsSeen = DateTime.Now;
            SaveSettings();
            VM.DownloadsBadge = "";

            var popup = NewPopup(DownloadsButton);
            var stack = new StackPanel { Width = 330 };
            stack.Children.Add(new TextBlock { Text = "Downloads · drag a file into any app", Opacity = 0.65, FontSize = 12, Margin = new Thickness(8, 2, 8, 6) });
            var list = new StackPanel();
            foreach (var d in _downloads.Latest())
            {
                var item = d;
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var icon = new Image { Width = 26, Height = 26, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(new TextBlock { Text = item.Name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 250 });
                string sub = item.InProgress ? "Downloading…" : item.IsFolder ? "Folder · " + DownloadsService.Ago(item.Modified)
                    : WindowsRepair.FormatBytes(item.Bytes) + " · " + DownloadsService.Ago(item.Modified);
                text.Children.Add(new TextBlock { Text = sub, FontSize = 11, Opacity = item.InProgress ? 0.9 : 0.55,
                    Foreground = item.InProgress ? VM.AccentBrush : null });
                Grid.SetColumn(text, 1);
                row.Children.Add(icon);
                row.Children.Add(text);
                var b = new Button { Content = row, Style = (Style)FindResource("GlassButton"), HorizontalContentAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(8, 5, 8, 5), ToolTip = item.Path, IsEnabled = !item.InProgress };
                Task.Run(() => AppCatalog.GetIcon(item.Path)).ContinueWith(t => { if (t.Result != null) icon.Source = t.Result; },
                    TaskScheduler.FromCurrentSynchronizationContext());

                // Drag out to other apps.
                Point down = default;
                bool pressed = false;
                b.PreviewMouseLeftButtonDown += (s, a) => { down = a.GetPosition(b); pressed = true; };
                b.PreviewMouseLeftButtonUp += (s, a) => pressed = false;
                b.PreviewMouseMove += (s, a) =>
                {
                    if (!pressed || a.LeftButton != MouseButtonState.Pressed) return;
                    var p = a.GetPosition(b);
                    if (Math.Abs(p.X - down.X) < 6 && Math.Abs(p.Y - down.Y) < 6) return;
                    pressed = false;
                    popup.StaysOpen = true;
                    try
                    {
                        var data = new DataObject(DataFormats.FileDrop, new[] { item.Path });
                        DragDrop.DoDragDrop(b, data, DragDropEffects.Copy | DragDropEffects.Link | DragDropEffects.Move);
                    }
                    catch (Exception ex) { Log.Error("Drag from downloads", ex); }
                    popup.IsOpen = false;
                };
                b.Click += (s, a) =>
                {
                    popup.IsOpen = false;
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(item.Path) { UseShellExecute = true }); }
                    catch (Exception ex) { Notify("Couldn't open " + item.Name + ": " + ex.Message); }
                };
                b.MouseRightButtonUp += (s, a) => { a.Handled = true; ShowDownloadMenu(b, item, popup); };
                list.Children.Add(b);
            }
            if (list.Children.Count == 0) list.Children.Add(new TextBlock { Text = "Your Downloads folder is empty", Opacity = 0.6, Margin = new Thickness(8) });
            stack.Children.Add(new ScrollViewer { Content = list, MaxHeight = 470, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            var open = MenuButton("\uE838", "Open Downloads folder");
            open.Click += (s, a) =>
            {
                popup.IsOpen = false;
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", AppCatalog.Quote(_downloads.Folder)) { UseShellExecute = true });
            };
            stack.Children.Add(open);
            popup.Child = PopupChrome(stack);
            popup.IsOpen = true;
        }

        private void ShowDownloadMenu(FrameworkElement target, DownloadItem item, Popup parent)
        {
            var popup = NewPopup(target);
            popup.Placement = PlacementMode.Right;
            var stack = new StackPanel { MinWidth = 190 };
            void Item(string glyph, string text, Action act, bool danger = false)
            {
                var b = MenuButton(glyph, text, danger);
                b.Click += (s, e) => { popup.IsOpen = false; parent.IsOpen = false; act(); };
                stack.Children.Add(b);
            }
            Item("\uE768", "Open", () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(item.Path) { UseShellExecute = true }));
            Item("\uE838", "Show in folder", () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "/select," + AppCatalog.Quote(item.Path)) { UseShellExecute = true }));
            Item("\uE8C8", "Copy", () =>
            {
                var files = new System.Collections.Specialized.StringCollection { item.Path };
                Clipboard.SetFileDropList(files);
                Notify("Copied " + item.Name + ". Paste it anywhere.");
            });
            Item("\uE74D", "Move to Recycle Bin", () =>
            {
                try
                {
                    if (item.IsFolder)
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(item.Path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin, Microsoft.VisualBasic.FileIO.UICancelOption.DoNothing);
                    else
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(item.Path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin, Microsoft.VisualBasic.FileIO.UICancelOption.DoNothing);
                }
                catch (Exception ex) { Notify("Couldn't move it to the Recycle Bin: " + ex.Message); }
            }, danger: true);
            popup.Child = PopupChrome(stack);
            popup.IsOpen = true;
        }

        // =====================================================================
        // Running apps, Task Manager, power, Start
        // =====================================================================

        private async Task RefreshRunningAppsAsync()
        {
            if (_runningAppsBusy || !S.ShowRunningApps) return;
            _runningAppsBusy = true;
            try
            {
                var list = await Task.Run(() => RunningAppsService.List());
                if (!S.RunningShowBackground) list = list.Where(a => a.HasWindow).ToList();
                _runningAll = list;
                var shown = list.Take(RunningShown).ToList();
                bool same = shown.Count == VM.RunningApps.Count &&
                            shown.Select(a => a.ExePath + a.HasWindow).SequenceEqual(VM.RunningApps.Select(v => v.App.ExePath + v.App.HasWindow));
                if (!same)
                {
                    var icons = VM.RunningApps.ToDictionary(v => v.App.ExePath, v => v.Icon, StringComparer.OrdinalIgnoreCase);
                    VM.RunningApps.Clear();
                    foreach (var a in shown)
                    {
                        var vm = new RunningAppVM { App = a, Icon = icons.TryGetValue(a.ExePath, out var ic) ? ic : null };
                        VM.RunningApps.Add(vm);
                        if (vm.Icon == null)
                        {
                            var img = await Task.Run(() => AppCatalog.GetIcon(a.ExePath));
                            vm.Icon = img;
                        }
                    }
                }
                foreach (var vm in VM.RunningApps.Where(v => v.Icon == null).ToList())
                    vm.Icon = await Task.Run(() => AppCatalog.GetIcon(vm.App.ExePath));
                VM.RunningVisibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex) { Log.Error("Running apps", ex); }
            finally { _runningAppsBusy = false; }
        }

        private void Running_LeftUp(object sender, MouseButtonEventArgs e)
        {
            ClosePreview();
            if (((FrameworkElement)sender).Tag is RunningAppVM vm) RunningAppsService.Open(vm.App);
        }

        private void Running_RightUp(object sender, MouseButtonEventArgs e)
        {
            if (!(((FrameworkElement)sender).Tag is RunningAppVM vm)) return;
            e.Handled = true;
            ClosePreview();
            ShowRunningMenu((FrameworkElement)sender, vm.App);
        }

        private void ShowRunningMenu(FrameworkElement target, RunningApp app, Popup parent = null)
        {
            var popup = NewPopup(target);
            var stack = new StackPanel { MinWidth = 200 };
            stack.Children.Add(new TextBlock { Text = app.Name, Opacity = 0.65, FontSize = 12, Margin = new Thickness(8, 2, 8, 6) });
            void Item(string glyph, string text, Action act, bool danger = false)
            {
                var b = MenuButton(glyph, text, danger);
                b.Click += (s, e) => { popup.IsOpen = false; if (parent != null) parent.IsOpen = false; act(); };
                stack.Children.Add(b);
            }
            Item("\uE768", "Open", () => RunningAppsService.Open(app));
            Item("\uE718", "Pin to the dock", () =>
            {
                var list = S.Lists.FirstOrDefault(l => l.Id == S.ActiveList) ?? S.Lists.FirstOrDefault();
                if (list == null) { list = new AppList { Name = "Pinned", Glyph = "\uE718" }; S.Lists.Add(list); RebuildTabs(); }
                AddToList(list, app.ExePath);
                if (S.ActiveList == list.Id) RebuildApps();
            });
            Item("\uE838", "Open file location", () => AppCatalog.OpenFileLocation(app.ExePath));
            Item("\uE711", "Close app", async () =>
            {
                int n = await Task.Run(() => RunningAppsService.Close(app));
                Notify(n > 0 ? $"Closed {app.Name}" : $"Couldn't close {app.Name} (it may need admin rights)");
                await RefreshRunningAppsAsync();
            }, danger: true);
            popup.Child = PopupChrome(stack);
            popup.IsOpen = true;
        }

        private async void RunningMore_Click(object sender, RoutedEventArgs e)
        {
            await RefreshRunningAppsAsync();
            var popup = NewPopup(RunningMoreButton);
            var stack = new StackPanel { Width = 280 };
            stack.Children.Add(new TextBlock { Text = "Running apps", Opacity = 0.65, FontSize = 12, Margin = new Thickness(8, 2, 8, 6) });
            var list = new StackPanel();
            foreach (var a in _runningAll)
            {
                var app = a;
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new Image { Source = AppCatalog.GetIcon(app.ExePath), Width = 20, Height = 20, Margin = new Thickness(0, 0, 10, 0) });
                row.Children.Add(new TextBlock { Text = app.Name + (app.HasWindow ? "" : "  (background)"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 220 });
                var b = new Button { Content = row, Style = (Style)FindResource("GlassButton"), HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 5, 8, 5) };
                b.Click += (s, a2) => { popup.IsOpen = false; RunningAppsService.Open(app); };
                b.MouseRightButtonUp += (s, a2) => { a2.Handled = true; ShowRunningMenu(b, app, popup); };
                list.Children.Add(b);
            }
            if (_runningAll.Count == 0) list.Children.Add(new TextBlock { Text = "Nothing running", Opacity = 0.6, Margin = new Thickness(8) });
            stack.Children.Add(new ScrollViewer { Content = list, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            popup.Child = PopupChrome(stack);
            popup.IsOpen = true;
        }

        private void TaskManager_Click(object sender, RoutedEventArgs e) =>
            OpenConsoleTool(TaskManagerButton, "\uE9D9", "Task Manager", S.TaskManagerOpenAs,
                admin => AdminTools.OpenConsole(System.IO.Path.Combine(Environment.SystemDirectory, "Taskmgr.exe"), admin));

        private void Start_Click(object sender, RoutedEventArgs e)
        {
            // Let the click finish first so the Start menu isn't closed again by focus returning to the dock.
            Dispatcher.BeginInvoke(new Action(SystemActions.OpenStartMenu), DispatcherPriority.Background);
        }

        private void Power_Click(object sender, RoutedEventArgs e)
        {
            var popup = NewPopup(PowerButton);
            var stack = new StackPanel { MinWidth = 200 };
            void Item(string glyph, string text, Action act, string confirm = null, bool danger = false)
            {
                var b = MenuButton(glyph, text, danger);
                b.Click += (s, a) =>
                {
                    popup.IsOpen = false;
                    if (confirm != null && MessageBox.Show(this, confirm, "SpectraDock", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                        return;
                    act();
                };
                stack.Children.Add(b);
            }
            Item("\uE72E", "Lock", SystemActions.Lock);
            Item("\uE708", "Sleep", SystemActions.Sleep);
            Item("\uE748", "Sign out", SystemActions.SignOut, "Sign out now? Unsaved work in open apps may be lost.");
            Item("\uE777", "Restart", () => { Cleanup(); SystemActions.Restart(); }, "Restart your PC now? Unsaved work in open apps may be lost.", danger: true);
            Item("\uE7E8", "Shut down", () => { Cleanup(); SystemActions.Shutdown(); }, "Shut down your PC now? Unsaved work in open apps may be lost.", danger: true);
            popup.Child = PopupChrome(stack);
            popup.IsOpen = true;
        }

        // =====================================================================
        // File Explorer (normal / administrator)
        // =====================================================================

        private void Explorer_Click(object sender, RoutedEventArgs e)
        {
            var popup = NewPopup(ExplorerButton);
            var stack = new StackPanel { MinWidth = 250 };
            void Item(string glyph, string text, Action act)
            {
                var b = MenuButton(glyph, text);
                b.Click += (s, a) => { popup.IsOpen = false; act(); };
                stack.Children.Add(b);
            }
            Item("\uEC50", "File Explorer", () => AdminTools.OpenExplorer());
            Item("\uE7EF", "File browser as administrator", () =>
            {
                if (!AdminTools.OpenAdminFileBrowser()) Notify("Admin approval was declined, so the admin file browser didn't open.");
            });
            Item("\uE756", "Terminal as administrator", () =>
            {
                if (!AdminTools.OpenAdminTerminal()) Notify("Admin approval was declined, so the terminal didn't open.");
            });
            stack.Children.Add(new TextBlock
            {
                Text = "Windows doesn't allow File Explorer itself to run as administrator, so the admin browser is a file window running with admin rights.",
                Opacity = 0.55, FontSize = 11, TextWrapping = TextWrapping.Wrap, MaxWidth = 250, Margin = new Thickness(8, 6, 8, 2)
            });
            popup.Child = PopupChrome(stack);
            popup.IsOpen = true;
        }

        // ---------- Command Prompt, PowerShell, PC care ----------

        private void Cmd_Click(object sender, RoutedEventArgs e) =>
            OpenConsoleTool(CmdButton, "\uE756", "Command Prompt", S.CmdOpenAs, admin => AdminTools.OpenConsole(System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe"), admin));

        private void PowerShell_Click(object sender, RoutedEventArgs e) =>
            OpenConsoleTool(PowerShellButton, "\uE756", "PowerShell", S.PowerShellOpenAs, admin => AdminTools.OpenConsole(AdminTools.PowerShellExe(), admin));

        /// <summary>Opens it straight away when it's set to always open normally or always as administrator;
        /// otherwise shows a small menu with both.</summary>
        private void OpenConsoleTool(Button anchor, string glyph, string name, string openAs, Func<bool, bool> open)
        {
            void Go(bool admin)
            {
                if (!open(admin)) Notify($"Could not open {name}. Check Windows permissions and try again.");
            }
            if (openAs == "Normal") { Go(false); return; }
            if (openAs == "Admin") { Go(true); return; }
            var popup = NewPopup(anchor);
            var stack = new StackPanel { MinWidth = 230 };
            var normal = MenuButton(glyph, name);
            normal.Click += (s, a) => { popup.IsOpen = false; Go(false); };
            var admin = MenuButton("\uE7EF", name + " as administrator");
            admin.Click += (s, a) => { popup.IsOpen = false; Go(true); };
            stack.Children.Add(normal);
            stack.Children.Add(admin);
            popup.Child = PopupChrome(stack);
            popup.IsOpen = true;
        }

        private void PcCare_Click(object sender, RoutedEventArgs e)
        {
            var popup = NewPopup(PcCareButton);
            var stack = new StackPanel { MinWidth = 230 };
            void Item(string glyph, string text, Action act)
            {
                var b = MenuButton(glyph, text);
                b.Click += (s, a) => { popup.IsOpen = false; act(); };
                stack.Children.Add(b);
            }
            Item("\uE74D", "Clean junk files…", () => new JunkWindow().Show());
            Item("\uE7B5", "Startup apps…", () => new StartupAppsWindow().Show());
            Item("\uE90F", "Repair Windows…", () =>
            {
                if (MessageBox.Show("This runs Microsoft's own repair tools (DISM, then System File Checker) in an admin window. " +
                        "It can take 15–30 minutes and is safe to use while you work.\n\nStart now?", "Repair Windows",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes && !WindowsRepair.Run())
                    Notify("Admin approval was declined, so the repair didn't start.");
            });
            Item("\uE713", "PC care settings", () => OpenSettings("PcCare"));
            popup.Child = PopupChrome(stack);
            popup.IsOpen = true;
        }

        // =====================================================================
        // All installed apps
        // =====================================================================

        private List<InstalledApp> _allApps;
        private bool _allAppsLoading;

        private async void AllApps_Click(object sender, RoutedEventArgs e)
        {
            var popup = NewPopup(AllAppsButton);
            popup.StaysOpen = false;
            var root = new StackPanel { Width = 340 };
            var search = new TextBox
            {
                Margin = new Thickness(4, 2, 4, 8), Padding = new Thickness(8, 5, 8, 5), FontSize = 13,
                Background = new SolidColorBrush(Color.FromArgb(60, 0, 0, 0)), Foreground = Brushes.White,
                CaretBrush = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255))
            };
            var hint = new TextBlock { Text = "Type to search", Opacity = 0.45, Margin = new Thickness(14, 7, 0, 0), IsHitTestVisible = false, FontSize = 13 };
            var searchGrid = new Grid();
            searchGrid.Children.Add(search);
            searchGrid.Children.Add(hint);
            root.Children.Add(searchGrid);
            var list = new StackPanel();
            root.Children.Add(new ScrollViewer { Content = list, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            popup.Child = PopupChrome(root);
            popup.IsOpen = true;
            popup.Opened += (s, a) => search.Focus();
            Activate();
            search.Focus();

            void Fill()
            {
                list.Children.Clear();
                if (_allApps == null) { list.Children.Add(new TextBlock { Text = "Loading your apps…", Opacity = 0.6, Margin = new Thickness(8) }); return; }
                string q = search.Text.Trim();
                hint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                var matches = q.Length == 0 ? _allApps : _allApps.Where(a => a.Name.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
                if (matches.Count == 0) { list.Children.Add(new TextBlock { Text = "No apps match", Opacity = 0.6, Margin = new Thickness(8) }); return; }
                foreach (var app in matches)
                {
                    var a = app;
                    var row = new StackPanel { Orientation = Orientation.Horizontal };
                    row.Children.Add(new Image { Source = a.Icon, Width = 22, Height = 22, Margin = new Thickness(0, 0, 10, 0) });
                    row.Children.Add(new TextBlock { Text = a.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 270 });
                    var b = new Button { Content = row, Style = (Style)FindResource("GlassButton"), HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 5, 8, 5) };
                    b.Click += (s2, a2) => { popup.IsOpen = false; AllAppsService.Launch(a); CountLaunch(a.IsStoreApp ? Targets.StorePath(a.StoreAppId) : a.Path); };
                    b.MouseRightButtonUp += (s2, a2) => { a2.Handled = true; ShowInstalledAppMenu(b, a, popup); };
                    list.Children.Add(b);
                }
            }

            search.TextChanged += (s, a) => Fill();
            search.KeyDown += (s, a) =>
            {
                if (a.Key == Key.Enter && list.Children.OfType<Button>().FirstOrDefault() is Button first)
                    first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else if (a.Key == Key.Escape) popup.IsOpen = false;
            };
            Fill();

            if (_allApps == null || !_allAppsLoading)
            {
                _allAppsLoading = true;
                try
                {
                    var fresh = await Task.Run(() => AllAppsService.LoadAsync());
                    _allApps = fresh;
                    if (popup.IsOpen) Fill();
                }
                catch (Exception ex) { Log.Error("All apps", ex); }
                finally { _allAppsLoading = false; }
            }
        }

        private void ShowInstalledAppMenu(FrameworkElement target, InstalledApp app, Popup parent)
        {
            var popup = NewPopup(target);
            popup.Placement = PlacementMode.Right;
            var stack = new StackPanel { MinWidth = 200 };
            stack.Children.Add(new TextBlock { Text = app.Name, Opacity = 0.65, FontSize = 12, Margin = new Thickness(8, 2, 8, 6) });
            void Item(object glyph, string text, Action act, bool danger = false, double indent = 0)
            {
                var b = MenuButton(glyph, text, danger, indent);
                b.Click += (s, e) => { popup.IsOpen = false; parent.IsOpen = false; act(); };
                stack.Children.Add(b);
            }
            string dockPath = app.IsStoreApp ? Targets.StorePath(app.StoreAppId) : app.Path;
            Item("\uE768", "Open", () => { AllAppsService.Launch(app); CountLaunch(dockPath); });
            stack.Children.Add(new TextBlock { Text = "Add to list", Opacity = 0.65, FontSize = 12, Margin = new Thickness(8, 6, 8, 2) });
            foreach (var list in S.Lists)
            {
                var l = list;
                Item(ListIcon(l, 18), l.Name, () => { AddToList(l, dockPath, app.Name); if (S.ActiveList == l.Id) RebuildApps(); }, indent: 14);
            }
            if (!app.IsStoreApp)
            {
                Item("\uE838", "Open file location", () => AppCatalog.OpenFileLocation(app.Path));
                var info = UninstallService.Find(app.Path);
                if (info != null)
                    Item("\uE74D", "Uninstall…", () => ConfirmUninstall(new AppItemVM(new AppEntry { Path = app.Path, Name = app.Name }, AppCatalog.ResolveTarget(app.Path)), info), danger: true);
            }
            else
            {
                Item("\uE74D", "Uninstall…", () => ConfirmUninstall(new AppItemVM(new AppEntry { Path = "", Name = app.Name }, ""),
                    new UninstallInfo { DisplayName = app.Name, Publisher = "Microsoft Store app", SizeText = "Store app", PackageFullName = app.PackageFullName }), danger: true);
            }
            popup.Child = PopupChrome(stack);
            popup.IsOpen = true;
        }

        // =====================================================================
        // Wi-Fi, Ethernet, Bluetooth
        // =====================================================================

        private async Task RefreshConnectionsAsync()
        {
            if (!S.ShowConnections || _netRefreshing) return;
            _netRefreshing = true;
            try
            {
                var n = await Task.Run(() => ConnectivityService.ReadAsync());
                _net = n;
                var dim = Frozen(Color.FromArgb(110, 234, 255, 251));

                VM.WifiVisibility = n.WifiAdapter ? Visibility.Visible : Visibility.Collapsed;
                VM.WifiBrush = n.WifiConnected ? VM.PrimaryBrush : dim;
                VM.WifiGlyph = !n.WifiConnected ? "\uE701" : n.WifiBars >= 4 ? "\uE701" : n.WifiBars >= 3 ? "\uE874" : n.WifiBars >= 2 ? "\uE873" : "\uE872";
                VM.WifiTip = n.WifiConnected
                    ? $"Wi-Fi: {n.WifiSsid ?? "connected"}\nSignal: {n.WifiBars * 20}%" + (n.WifiIp != null ? $"\nIP: {n.WifiIp}" : "") + (n.Internet ? "" : "\nNo internet access")
                    : "Wi-Fi: not connected";

                VM.LanVisibility = n.LanAdapter ? Visibility.Visible : Visibility.Collapsed;
                VM.LanBrush = n.LanConnected ? VM.PrimaryBrush : dim;
                VM.LanTip = n.LanConnected
                    ? $"Ethernet: connected ({ConnectivityService.FormatSpeed(n.LanSpeedBps)})" + (n.LanIp != null ? $"\nIP: {n.LanIp}" : "") + (n.Internet ? "" : "\nNo internet access")
                    : "Ethernet: cable unplugged";

                VM.BtVisibility = n.BluetoothAdapter ? Visibility.Visible : Visibility.Collapsed;
                VM.BtBrush = !n.BluetoothOn ? dim : n.BluetoothDevices.Count > 0 ? VM.PrimaryBrush : VM.AccentBrush;
                VM.BtTip = !n.BluetoothOn ? "Bluetooth: off"
                    : n.BluetoothDevices.Count == 0 ? "Bluetooth: on, nothing connected"
                    : "Bluetooth: " + string.Join(", ", n.BluetoothDevices);
            }
            catch (Exception ex) { Log.Error("Connections refresh", ex); }
            finally { _netRefreshing = false; }
        }

        private void Wifi_Click(object sender, RoutedEventArgs e)
        {
            var popup = NewPopup(WifiButton);
            var stack = new StackPanel { MinWidth = 230 };
            stack.Children.Add(new TextBlock { Text = VM.WifiTip, Margin = new Thickness(8, 4, 8, 8), TextWrapping = TextWrapping.Wrap });
            var open = MenuButton("\uE713", "Wi-Fi settings and networks");
            open.Click += (s, a) => { popup.IsOpen = false; ConnectivityService.OpenSettings("network-wifi"); };
            stack.Children.Add(open);
            popup.Child = PopupChrome(stack);
            popup.IsOpen = true;
        }

        private void Lan_Click(object sender, RoutedEventArgs e)
        {
            var popup = NewPopup(LanButton);
            var stack = new StackPanel { MinWidth = 230 };
            stack.Children.Add(new TextBlock { Text = VM.LanTip + (_net.LanName != null ? "\n" + _net.LanName : ""), Margin = new Thickness(8, 4, 8, 8), TextWrapping = TextWrapping.Wrap });
            var open = MenuButton("\uE713", "Ethernet settings");
            open.Click += (s, a) => { popup.IsOpen = false; ConnectivityService.OpenSettings("network-ethernet"); };
            stack.Children.Add(open);
            popup.Child = PopupChrome(stack);
            popup.IsOpen = true;
        }

        private void Bt_Click(object sender, RoutedEventArgs e)
        {
            var popup = NewPopup(BtButton);
            var stack = new StackPanel { MinWidth = 240 };
            stack.Children.Add(new TextBlock { Text = _net.BluetoothOn ? "Bluetooth is on" : "Bluetooth is off", Opacity = 0.65, FontSize = 12, Margin = new Thickness(8, 2, 8, 6) });
            foreach (var d in _net.BluetoothDevices)
                stack.Children.Add(new TextBlock { Text = "\u2022 " + d, Margin = new Thickness(12, 1, 8, 1) });
            var toggle = MenuButton("\uE702", _net.BluetoothOn ? "Turn Bluetooth off" : "Turn Bluetooth on");
            toggle.Click += async (s, a) =>
            {
                popup.IsOpen = false;
                if (!await ConnectivityService.SetBluetoothAsync(!_net.BluetoothOn))
                    Notify("Windows didn't allow the Bluetooth change. Try it from Bluetooth settings.");
                await Task.Delay(800);
                await RefreshConnectionsAsync();
            };
            stack.Children.Add(toggle);
            var open = MenuButton("\uE713", "Bluetooth and devices settings");
            open.Click += (s, a) => { popup.IsOpen = false; ConnectivityService.OpenSettings("bluetooth"); };
            stack.Children.Add(open);
            popup.Child = PopupChrome(stack);
            popup.IsOpen = true;
        }

        // =====================================================================
        // Game mode
        // =====================================================================

        private void OnGameEntered()
        {
            // Behind-windows mode: the full-screen app already covers the dock, so don't hide it (no pop-back-in later).
            if (S.DockOnTop && !_altTabOn)
            {
                Hide();
                SetFloatsVisible(false);
            }
            if (S.GameOverlay)
            {
                _overlay ??= new MiniOverlay();
                _overlay.ShowAt(S.OverlayCorner);
            }
            if (S.SignalRgbEnabled && !string.IsNullOrWhiteSpace(S.GameEffect) && !_alertEffectActive)
                _ = OverrideEffectAsync(S.GameEffect);
        }

        /// <summary>On top of everything, or an ordinary window other apps can cover.</summary>
        private void ApplyLayer()
        {
            ApplyAltTab();
            Topmost = S.DockOnTop;
            foreach (var f in FloatingPanels) f.Topmost = S.DockOnTop;
            if (!S.DockOnTop && _game.Active && !_hiddenByUser)
            {
                // Switched to behind-windows while a game had the dock hidden: bring it back (behind the game).
                if (S.Panels.First(p => p.IsMain).Modules.Count > 0) Show();
                SetFloatsVisible(true);
            }
        }

        private void OnGameExited()
        {
            _overlay?.Hide();
            if (!_hiddenByUser)
            {
                if (S.Panels.First(p => p.IsMain).Modules.Count > 0) { Show(); Reposition(); }
                SetFloatsVisible(true);
            }
            if (S.SignalRgbEnabled && !string.IsNullOrWhiteSpace(S.GameEffect) && !_alertEffectActive)
                RestoreEffect();
        }

        // =====================================================================
        // Lighting (SignalRGB zones or the dock's own colors)
        // =====================================================================

        private bool _renderLoopOn;

        private void OnRenderFrame(object sender, EventArgs e)
        {
            long now = _neonClock.ElapsedMilliseconds;
            if (now - _lastLightFrame < 15) return;
            _lastLightFrame = now;
            RenderLights();
        }

        /// <summary>Hooks the light animation to the frame clock only when the dock is on screen and its lights move
        /// (Comet, Flow, Rainbow, SignalRGB, or the download pulse). Solid and Off paint once and stop.</summary>
        private void EnsureRenderLoop()
        {
            bool onScreen = IsVisible || FloatingPanels.Any(f => f.IsVisible);
            bool moving = (S.NeonMode != "Off" && S.NeonMode != "Solid")
                || (S.SignalRgbEnabled && (_srgb.IsStreaming || _lightsWereStreaming))
                || _neonClock.ElapsedMilliseconds < _pulseUntilMs
                || !_neonStaticPainted
                || IsFrosted;
            bool want = onScreen && moving;
            if (want == _renderLoopOn) return;
            _renderLoopOn = want;
            if (want) System.Windows.Media.CompositionTarget.Rendering += OnRenderFrame;
            else System.Windows.Media.CompositionTarget.Rendering -= OnRenderFrame;
        }

        private void RenderLights()
        {
            bool streaming = S.SignalRgbEnabled && _srgb.IsStreaming;
            if (streaming) _srgb.CopyFrameTo(_rgbFrame);
            Color[] frame = streaming ? _rgbFrame : null;
            RenderNeon(streaming, frame);
            RenderFrost(streaming, frame);
            if (!streaming && !_lightsWereStreaming) return; // underglow and rings already back to defaults
            _lightsWereStreaming = streaming;

            foreach (var app in VM.Apps)
            {
                if (streaming && S.ZoneUnderglow && app.Slot < SignalRgbService.UnderglowLeds)
                {
                    Color c = frame[_srgb.EdgeLeds + app.Slot];
                    if (!(app.Underglow is SolidColorBrush sb) || sb.Color != c) app.Underglow = Frozen(c);
                }
                else if (app.Underglow != Brushes.Transparent) app.Underglow = Brushes.Transparent;
            }

            if (streaming && S.ZoneRings)
            {

                for (int i = 0; i < 3; i++)
                {
                    var gauge = i == 0 ? VM.Cpu : i == 1 ? VM.Gpu : VM.Ram;
                    if (gauge.IsAlert) continue; // alerts always stay red
                    Color c = frame[_srgb.EdgeLeds + SignalRgbService.UnderglowLeds + i];
                    if (!(gauge.Brush is SolidColorBrush sb) || sb.Color != c) gauge.Brush = Frozen(c);
                }
            }
        }

        private bool _neonStaticPainted;
        private Color[] _edgeBuffer;
        private readonly Color[] _rgbFrame = new Color[SignalRgbService.MaxLeds];

        /// <summary>Paints the neon tube: SignalRGB colors when streaming, otherwise the chosen mode.</summary>
        private void RenderNeon(bool streaming, Color[] frame)
        {
            if (NeonCore.Visibility != Visibility.Visible) return;
            Color[] stops;
            if (streaming && S.ZoneEdge)
            {
                // SignalRGB sends ~30 frames a second; ease toward each new frame so motion glides at the
                // display's refresh rate instead of stepping.
                int n = _srgb.EdgeLeds;
                long nowMs = _neonClock.ElapsedMilliseconds;
                double dt = Math.Clamp((nowMs - _lastSmoothMs) / 1000.0, 0, 0.1);
                _lastSmoothMs = nowMs;
                double follow = 1 - Math.Exp(-dt / 0.035);
                if (_smooth == null || _smooth.Length != n * 3)
                {
                    _smooth = new double[n * 3];
                    follow = 1;
                }
                if (_edgeBuffer?.Length != n) _edgeBuffer = new Color[n];
                stops = _edgeBuffer;
                for (int i = 0; i < n; i++)
                {
                    Color target = frame[i];
                    _smooth[i * 3] += (target.R - _smooth[i * 3]) * follow;
                    _smooth[i * 3 + 1] += (target.G - _smooth[i * 3 + 1]) * follow;
                    _smooth[i * 3 + 2] += (target.B - _smooth[i * 3 + 2]) * follow;
                    stops[i] = Color.FromRgb((byte)Math.Round(_smooth[i * 3]), (byte)Math.Round(_smooth[i * 3 + 1]), (byte)Math.Round(_smooth[i * 3 + 2]));
                }
                _neonStaticPainted = false;
            }
            else if (S.NeonMode == "Solid" || S.NeonMode == "Off")
            {
                if (_neonStaticPainted && _neonClock.ElapsedMilliseconds > _pulseUntilMs) return; // nothing moves, so paint once
                stops = new[] { _primary };
                _neonStaticPainted = true;
            }
            else
            {
                _neonStaticPainted = false;
                // Time-based, so the speed is steady whatever the frame rate. 1x = one lap about every 8 seconds.
                double speed = Math.Clamp(S.NeonSpeed, 0.3, 3);
                _neonPhase = (_neonClock.Elapsed.TotalSeconds * 0.125 * speed) % 1.0;
                const int n = 72;
                if (_edgeBuffer?.Length != n) _edgeBuffer = new Color[n];
                stops = _edgeBuffer;
                for (int i = 0; i < n; i++)
                {
                    double pos = (i + 0.5) / n; // where this stop sits around the loop
                    if (S.NeonMode == "Comet")
                    {
                        // A bright head runs clockwise; the tail behind it fades out smoothly.
                        double behind = (_neonPhase - pos + 1.0) % 1.0;     // 0 at the head, growing along the tail
                        double tail = 0.42;
                        double k = behind < tail ? Math.Pow(1 - behind / tail, 2.2) : 0;
                        // A second, fainter comet on the opposite side keeps the loop alive.
                        double behind2 = (_neonPhase + 0.5 - pos + 2.0) % 1.0;
                        double k2 = behind2 < tail * 0.6 ? 0.45 * Math.Pow(1 - behind2 / (tail * 0.6), 2.2) : 0;
                        double glowK = Math.Max(k, k2);
                        double mix = Math.Clamp(behind / tail, 0, 1);       // head in accent, tail fades through primary
                        Color head = _accent, body = _primary;
                        double cr = head.R + (body.R - head.R) * mix, cg = head.G + (body.G - head.G) * mix, cb = head.B + (body.B - head.B) * mix;
                        // Fade into a dim version of the tube (opaque), so overlapping pieces never leave seams or beads.
                        double baseR = 8 + _primary.R * 0.16, baseG = 22 + _primary.G * 0.16, baseB = 26 + _primary.B * 0.16;
                        stops[i] = Color.FromRgb(
                            (byte)Math.Min(255, baseR + (cr - baseR) * glowK),
                            (byte)Math.Min(255, baseG + (cg - baseG) * glowK),
                            (byte)Math.Min(255, baseB + (cb - baseB) * glowK));
                    }
                    else
                    {
                        double t = (pos + _neonPhase) % 1.0;
                        if (S.NeonMode == "Rainbow")
                        {
                            WallpaperColors.HsvToRgb(t * 360, 0.85, 1.0, out double r, out double g, out double b);
                            stops[i] = Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
                        }
                        else
                        {
                            // Flow: primary -> accent -> primary, a smooth wave travelling around the tube.
                            double f = 0.5 - 0.5 * Math.Cos(t * 2 * Math.PI * 2);
                            stops[i] = Color.FromRgb(
                                (byte)(_primary.R + (_accent.R - _primary.R) * f),
                                (byte)(_primary.G + (_accent.G - _primary.G) * f),
                                (byte)(_primary.B + (_accent.B - _primary.B) * f));
                        }
                    }
                }
            }
            // Download finished: a quick accent pulse washes around the whole tube.
            long left = _pulseUntilMs - _neonClock.ElapsedMilliseconds;
            if (left > 0)
            {
                double f = Math.Sin(Math.PI * (1 - left / 1600.0)) * 0.85;
                for (int i = 0; i < stops.Length; i++)
                {
                    Color c = stops[i];
                    stops[i] = Color.FromArgb(255, (byte)(c.R + (_accent.R - c.R) * f), (byte)(c.G + (_accent.G - c.G) * f), (byte)(c.B + (_accent.B - c.B) * f));
                }
                _neonStaticPainted = false;
            }
            NeonCore.SetColors(stops);
            NeonGlow.SetColors(stops);
            foreach (var fp in FloatingPanels)
            {
                if (!fp.IsVisible) continue;
                fp.NeonCore.SetColors(stops);
                fp.NeonGlow.SetColors(stops);
            }
        }

        // =====================================================================
        // Popups & tray
        // =====================================================================

        private Popup NewPopup(FrameworkElement target) => new Popup
        {
            PlacementTarget = target,
            Placement = PopupPlacement(target),
            AllowsTransparency = true,
            StaysOpen = false,
            PopupAnimation = PopupAnimation.Fade,
            VerticalOffset = PopupPlacement(target) == PlacementMode.Top ? -6 : PopupPlacement(target) == PlacementMode.Bottom ? 6 : 0,
            HorizontalOffset = PopupPlacement(target) == PlacementMode.Right ? 6 : PopupPlacement(target) == PlacementMode.Left ? -6 : 0
        };

        private static Border PopupChrome(UIElement content)
        {
            var border = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(245, 16, 34, 38)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(6),
                Margin = new Thickness(10),
                Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 18, Opacity = 0.5 },
                Child = content
            };
            TextElement.SetForeground(border, new SolidColorBrush(Color.FromRgb(234, 255, 251)));
            TextElement.SetFontFamily(border, new FontFamily("Segoe UI Variable Text, Segoe UI"));
            return border;
        }

        private Button MenuButton(object glyph, string text, bool danger = false, double indent = 0)
        {
            var color = danger ? new SolidColorBrush(Color.FromRgb(255, 138, 128)) : new SolidColorBrush(Color.FromRgb(234, 255, 251));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(indent, 0, 0, 0) };
            if (glyph is FrameworkElement image)
            {
                image.Margin = new Thickness(0, 0, 4, 0);
                row.Children.Add(image);
            }
            else row.Children.Add(new TextBlock { Text = glyph as string, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13, Width = 22, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260 });
            var b = new Button
            {
                Content = row,
                Style = (Style)FindResource("GlassButton"),
                Foreground = color,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 6, 8, 6)
            };
            return b;
        }

        private WinForms.ToolStripMenuItem _updateMenuItem;
        private Action _balloonAction;

        /// <summary>A notification that does something when it's clicked.</summary>
        public void NotifyClick(string text, Action onClick)
        {
            try { _tray?.ShowBalloonTip(8000, "SpectraDock", text, WinForms.ToolTipIcon.Info); _balloonAction = onClick; }
            catch { }
        }

        public void Notify(string text, bool warning = false)
        {
            _balloonAction = null;
            try { _tray?.ShowBalloonTip(4000, "SpectraDock", text, warning ? WinForms.ToolTipIcon.Warning : WinForms.ToolTipIcon.None); }
            catch { }
        }

        private void SetupTray()
        {
            System.Drawing.Icon icon = null;
            try
            {
                var res = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/NexusDock.ico"));
                if (res != null) icon = new System.Drawing.Icon(res.Stream);
            }
            catch (Exception ex) { Log.Error("Tray icon", ex); }

            _tray = new WinForms.NotifyIcon { Icon = icon ?? System.Drawing.SystemIcons.Application, Text = "SpectraDock · " + Log.BuildLabel, Visible = true };
            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("Show / hide dock (Ctrl+Alt+D)", null, (s, e) => Dispatcher.Invoke(ToggleDock));
            menu.Items.Add("Settings", null, (s, e) => Dispatcher.Invoke(() => OpenSettings()));
            menu.Items.Add("Performance snapshot", null, (s, e) => Dispatcher.Invoke(() =>
            {
                using var self = System.Diagnostics.Process.GetCurrentProcess();
                string report = $"Dock process (PID {self.Id}) · excludes sensor helper\n" +
                    $"Working set   {self.WorkingSet64 / 1048576.0:F1} MiB\nPrivate bytes   {self.PrivateMemorySize64 / 1048576.0:F1} MiB\n" +
                    $"Managed memory   {GC.GetTotalMemory(false) / 1048576.0:F1} MiB\nCached icons   {AppCatalog.CachedIcons}\n" +
                    $"Lighting loop   {(_renderLoopOn ? "running" : "paused")}\nSensor helper   {SensorStatus}";
                MessageBox.Show(report, "SpectraDock performance", MessageBoxButton.OK, MessageBoxImage.Information);
            }));
            menu.Items.Add("Edit layout (move, detach, combine modules)", null, (s, e) => Dispatcher.Invoke(() => SetEditMode(true)));
            _updateMenuItem = (WinForms.ToolStripMenuItem)menu.Items.Add("Check for updates", null, (s, e) => Dispatcher.Invoke(() => _ = CheckForUpdatesAsync(true)));
            menu.Items.Add("\u2615  Buy me a coffee", null, (s, e) => UpdateService.OpenCoffee());
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("Quit SpectraDock", null, (s, e) => Dispatcher.Invoke(Quit));
            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (s, e) => Dispatcher.Invoke(ToggleDock);
            _tray.BalloonTipClicked += (s, e) => Dispatcher.Invoke(() => { var act = _balloonAction; _balloonAction = null; act?.Invoke(); });
        }

        public void Quit()
        {
            _quitting = true;
            Cleanup();
            Application.Current.Shutdown();
        }

        public void Cleanup()
        {
            _game?.Stop();
            RemoveAltTabHook();
            try { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged; } catch { }
            try { _taskbar.Restore(); } catch { }
            try { _srgb.Stop(); } catch { }
            try { _downloads.Dispose(); } catch { }
            try { _sensors.Dispose(); } catch { }
            try { if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; } } catch { }
            try { _overlay?.Close(); } catch { }
            try { foreach (var f in _floats.Values.ToList()) f.Close(); } catch { }
            try { _editBanner?.Close(); } catch { }
            try { if (_hwnd != IntPtr.Zero) { Native.UnregisterHotKey(_hwnd, 1); Native.UnregisterHotKey(_hwnd, 2); } } catch { }
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            // Alt+F4 on the dock just hides it; quit from the tray icon.
            if (_quitting) return;
            e.Cancel = true;
            Hide();
            _hiddenByUser = true;
        }

        private bool _quitting;
    }
}
