using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using SpectraDock.Interop;
using SpectraDock.Services;

namespace SpectraDock.Views
{
    /// <summary>
    /// The sound mixer: one card per playback device, the apps playing on it inside, live levels, volumes and mutes.
    /// Drag an app onto another card to play it there.
    /// </summary>
    public class AudioMixerWindow : Window
    {
        private static readonly Color Teal = Color.FromRgb(46, 230, 201), Yellow = Color.FromRgb(255, 214, 10);
        private static readonly Brush TextBrush = new SolidColorBrush(Color.FromRgb(234, 255, 251));
        private static readonly Brush DimBrush = new SolidColorBrush(Color.FromArgb(170, 234, 255, 251));
        private static readonly FontFamily Glyphs = new("Segoe Fluent Icons, Segoe MDL2 Assets");
        private const string DragFormat = "SpectraDock.AudioApp";

        private readonly DockWindow _dock;
        private readonly FrameworkElement _anchor;
        private readonly AppAudioMixer _mixer = new();
        private readonly StackPanel _cards = new() { Orientation = Orientation.Horizontal };
        private readonly TextBlock _subtitle = new();
        private readonly DispatcherTimer _meters, _structure;
        private readonly List<(MixerDevice dev, VolumeBar bar, Button mute)> _deviceBars = new();
        private readonly List<(MixerApp app, VolumeBar bar, Button mute)> _appBars = new();
        private bool _dragging, _placed;
        private int _volumeTick;

        public AudioMixerWindow(DockWindow dock, FrameworkElement anchor)
        {
            _dock = dock;
            _anchor = anchor;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            Foreground = TextBrush;
            Title = "Sound";

            var root = new Border
            {
                Margin = new Thickness(18),
                Padding = new Thickness(18, 16, 18, 16),
                CornerRadius = new CornerRadius(18),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
                Background = new LinearGradientBrush(Color.FromArgb(250, 18, 36, 41), Color.FromArgb(250, 9, 18, 21), 90),
                Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 28, Opacity = 0.6 },
            };
            var stack = new StackPanel();
            root.Child = stack;
            Content = root;

            // Header
            var header = new Grid { Margin = new Thickness(2, 0, 0, 14) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var logo = new Border
            {
                Width = 38, Height = 38, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 12, 0),
                Background = new LinearGradientBrush(Color.FromArgb(70, 46, 230, 201), Color.FromArgb(30, 255, 214, 10), 45),
                Child = new TextBlock { Text = "", FontFamily = Glyphs, FontSize = 18, Foreground = new SolidColorBrush(Teal), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            header.Children.Add(logo);
            var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(new TextBlock { Text = "Sound", FontSize = 19, FontWeight = FontWeights.SemiBold });
            _subtitle.FontSize = 12;
            _subtitle.Foreground = DimBrush;
            _subtitle.Text = AppAudioRouting.Available
                ? "Drag an app onto a device to play it there."
                : "Per-app outputs need Windows 10 21H2 or later. Volumes still work.";
            titles.Children.Add(_subtitle);
            Grid.SetColumn(titles, 1);
            header.Children.Add(titles);
            var close = IconButton("", "Close");
            close.Click += (s, e) => Close();
            Grid.SetColumn(close, 2);
            header.Children.Add(close);
            stack.Children.Add(header);

            stack.Children.Add(new ScrollViewer
            {
                Content = _cards,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxWidth = SystemParameters.WorkArea.Width - 120,
            });
            stack.Children.Add(new TextBlock
            {
                Text = "Most apps switch right away; some games switch the next time they start playing sound. Windows remembers each app's choice.",
                FontSize = 11, Foreground = DimBrush, Margin = new Thickness(2, 12, 2, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 520,
                HorizontalAlignment = HorizontalAlignment.Left
            });

            _meters = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(45) };
            _meters.Tick += (s, e) => TickMeters();
            _structure = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            _structure.Tick += (s, e) => { if (!_dragging) Reload(false); };

            Loaded += (s, e) => { Reload(true); _meters.Start(); _structure.Start(); };
            SizeChanged += (s, e) => Place();
            Deactivated += (s, e) => { if (!_dragging && IsLoaded) Close(); };
            KeyDown += (s, e) => { if (e.Key == Key.Escape) Close(); };
            Closed += (s, e) => { _meters.Stop(); _structure.Stop(); _mixer.Dispose(); };
        }

        // ---------- placement: next to the Audio button ----------

        private void Place()
        {
            if (_placed && !IsVisible) return;
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero || _anchor == null || !_anchor.IsVisible) return;
                var a = _anchor.PointToScreen(new Point(0, 0));
                var b = _anchor.PointToScreen(new Point(_anchor.ActualWidth, _anchor.ActualHeight));
                if (!Monitors.Rects(hwnd, out var win, out _)) return;
                var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)a.X, (int)a.Y));
                var wa = screen.WorkingArea;
                int w = win.Width, h = win.Height, gap = 4;
                int x = (int)((a.X + b.X) / 2 - w / 2.0);
                int y = a.Y - h - gap >= wa.Top ? (int)a.Y - h - gap : (int)b.Y + gap;   // above the dock, or below it
                if (b.X + w + gap <= wa.Right && (a.Y - h - gap < wa.Top && b.Y + h + gap > wa.Bottom))
                { x = (int)b.X + gap; y = (int)((a.Y + b.Y) / 2 - h / 2.0); }         // a vertical dock: beside it
                x = Math.Clamp(x, wa.Left, Math.Max(wa.Left, wa.Right - w));
                y = Math.Clamp(y, wa.Top, Math.Max(wa.Top, wa.Bottom - h));
                Monitors.MoveTo(hwnd, x, y);
                _placed = true;
            }
            catch (Exception ex) { Log.Error("Place sound mixer", ex); }
        }

        // ---------- building ----------

        private void Reload(bool force)
        {
            string before = _mixer.Signature;
            var oldApps = _mixer.Apps.ToDictionary(a => a.Key);
            _mixer.Refresh();
            if (!force && _mixer.Signature == before)
            {
                // Same layout: just hand the tiles the fresh audio objects.
                var fresh = _mixer.Apps.ToDictionary(a => a.Key);
                for (int i = 0; i < _appBars.Count; i++)
                    if (fresh.TryGetValue(_appBars[i].app.Key, out var n)) _appBars[i] = (n, _appBars[i].bar, _appBars[i].mute);
                var devs = _mixer.Devices.ToDictionary(d => d.Id);
                for (int i = 0; i < _deviceBars.Count; i++)
                    if (devs.TryGetValue(_deviceBars[i].dev.Id, out var n)) _deviceBars[i] = (n, _deviceBars[i].bar, _deviceBars[i].mute);
                return;
            }
            Build();
        }

        private void Build()
        {
            _cards.Children.Clear();
            _deviceBars.Clear();
            _appBars.Clear();
            if (_mixer.Devices.Count == 0)
            {
                _cards.Children.Add(new TextBlock { Text = "No playback devices found.", Foreground = DimBrush, Margin = new Thickness(4, 10, 4, 10) });
                return;
            }
            foreach (var d in _mixer.Devices) _cards.Children.Add(DeviceCard(d));
        }

        private FrameworkElement DeviceCard(MixerDevice d)
        {
            var normalBorder = new SolidColorBrush(d.IsDefault ? Color.FromArgb(90, 255, 214, 10) : Color.FromArgb(40, 255, 255, 255));
            var normalBg = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
            var card = new Border
            {
                Width = 262, MinHeight = 320, Margin = new Thickness(0, 0, 12, 0), Padding = new Thickness(14),
                CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1.2),
                BorderBrush = normalBorder, Background = normalBg, AllowDrop = AppAudioRouting.Available,
            };
            var col = new StackPanel();
            card.Child = col;

            // Title row: icon tile, names, default badge.
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition());
            var tile = new Border
            {
                Width = 42, Height = 42, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 11, 0),
                Background = new LinearGradientBrush(Color.FromArgb(d.IsDefault ? (byte)90 : (byte)50, 46, 230, 201), Color.FromArgb(d.IsDefault ? (byte)70 : (byte)25, 255, 214, 10), 45),
                Child = new TextBlock { Text = DeviceGlyph(d), FontFamily = Glyphs, FontSize = 20, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            top.Children.Add(tile);
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            names.Children.Add(new TextBlock { Text = d.Name, FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = d.Name });
            names.Children.Add(new TextBlock { Text = d.Adapter, FontSize = 11, Foreground = DimBrush, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = d.Adapter });
            Grid.SetColumn(names, 1);
            top.Children.Add(names);
            col.Children.Add(top);

            var badgeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0), Height = 24 };
            if (d.IsDefault)
                badgeRow.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(7), Padding = new Thickness(8, 2, 8, 2), VerticalAlignment = VerticalAlignment.Center,
                    Background = new SolidColorBrush(Color.FromArgb(40, 255, 214, 10)),
                    Child = new TextBlock { Text = "DEFAULT", FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Yellow) },
                    ToolTip = "Apps that aren't set to a device play here"
                });
            else
            {
                var make = new Button
                {
                    Content = "Make default", FontSize = 11.5, Padding = new Thickness(9, 2, 9, 3), Cursor = Cursors.Hand,
                    Foreground = DimBrush, Background = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(50, 255, 255, 255)),
                    Style = Application.Current.TryFindResource("DialogButton") as Style, Margin = new Thickness(0)
                };
                make.Click += (s, e) => { AudioService.SetDefault(d.Id); Reload(true); };
                badgeRow.Children.Add(make);
            }
            col.Children.Add(badgeRow);

            // Device volume.
            var (volRow, bar, mute) = VolumeRow(AppAudioMixer.DeviceVolume(d), AppAudioMixer.DeviceMuted(d), 15,
                v => AppAudioMixer.SetDeviceVolume(d, v), m => AppAudioMixer.SetDeviceMute(d, m));
            volRow.Margin = new Thickness(0, 12, 0, 4);
            col.Children.Add(volRow);
            _deviceBars.Add((d, bar, mute));

            col.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)), Margin = new Thickness(0, 10, 0, 10) });

            // Apps playing here.
            var apps = _mixer.Apps.Where(a => a.DeviceId == d.Id).ToList();
            var list = new StackPanel();
            foreach (var a in apps) list.Children.Add(AppTile(a));
            if (apps.Count == 0)
                list.Children.Add(new Border
                {
                    Height = 74, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1.2),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)),
                    Background = new SolidColorBrush(Color.FromArgb(8, 255, 255, 255)),
                    Child = new TextBlock
                    {
                        Text = AppAudioRouting.Available ? "Drop an app here" : "No apps playing here",
                        Foreground = DimBrush, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                    }
                });
            col.Children.Add(list);

            // Drop target.
            void Hot(bool on)
            {
                card.BorderBrush = on ? new SolidColorBrush(Teal) : normalBorder;
                card.Background = on ? new SolidColorBrush(Color.FromArgb(30, 46, 230, 201)) : normalBg;
                card.Effect = on ? new DropShadowEffect { Color = Teal, ShadowDepth = 0, BlurRadius = 22, Opacity = 0.55 } : null;
            }
            card.DragEnter += (s, e) => { e.Effects = Accepts(e, d) ? DragDropEffects.Move : DragDropEffects.None; Hot(e.Effects != DragDropEffects.None); e.Handled = true; };
            card.DragOver += (s, e) => { e.Effects = Accepts(e, d) ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
            card.DragLeave += (s, e) => Hot(false);
            card.Drop += (s, e) =>
            {
                Hot(false);
                if (!Accepts(e, d)) return;
                var key = (string)e.Data.GetData(DragFormat);
                var app = _mixer.Apps.FirstOrDefault(a => a.Key == key);
                if (app == null) return;
                if (app.DeviceId == d.Id) return;   // already playing here
                // Dropped on the default device: an app that was set to another device goes back to following the
                // default (so it moves when the default changes); one that picked its own device is set to this one.
                string target = d.IsDefault && app.Pinned ? null : d.Id;
                bool ok = AppAudioMixer.Route(app, target);
                if (!ok) _dock.Notify($"Couldn't move {app.Name} to {d.Name}.");
                Dispatcher.BeginInvoke(new Action(() => Reload(true)), DispatcherPriority.Background);
            };
            return card;
        }

        private static bool Accepts(DragEventArgs e, MixerDevice d) => e.Data.GetDataPresent(DragFormat);

        private FrameworkElement AppTile(MixerApp a)
        {
            var tile = new Border
            {
                CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 7),
                Background = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)), BorderThickness = new Thickness(1),
                Cursor = a.IsSystem || !AppAudioRouting.Available ? Cursors.Arrow : Cursors.SizeAll,
                ToolTip = a.IsSystem ? "Windows sounds always play on the default device" : (AppAudioRouting.Available ? "Drag onto another device to play it there" : null)
            };
            var col = new StackPanel();
            tile.Child = col;
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            FrameworkElement icon;
            var img = a.IsSystem ? null : AppCatalog.GetIcon(a.ExePath);
            if (img != null) icon = new Image { Source = img, Width = 26, Height = 26 };
            else icon = new TextBlock { Text = "", FontFamily = Glyphs, FontSize = 18, Width = 26, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            icon.Margin = new Thickness(0, 0, 10, 0);
            row.Children.Add(icon);
            var name = new TextBlock { Text = a.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = a.Name };
            Grid.SetColumn(name, 1);
            row.Children.Add(name);
            if (a.Pinned)
            {
                var reset = IconButton("", "Set to this device on purpose. Click to follow the default device again.", 11);
                reset.Foreground = new SolidColorBrush(Teal);
                reset.Click += (s, e) => { AppAudioMixer.Route(a, null); Reload(true); };
                Grid.SetColumn(reset, 2);
                row.Children.Add(reset);
            }
            col.Children.Add(row);

            var (volRow, bar, mute) = VolumeRow(AppAudioMixer.AppVolume(a), AppAudioMixer.AppMuted(a), 13,
                v => AppAudioMixer.SetAppVolume(a, v), m => AppAudioMixer.SetAppMute(a, m));
            volRow.Margin = new Thickness(0, 7, 0, 0);
            col.Children.Add(volRow);
            _appBars.Add((a, bar, mute));

            // Dragging the tile (not its volume bar or buttons).
            if (!a.IsSystem && AppAudioRouting.Available)
            {
                Point? start = null;
                tile.PreviewMouseLeftButtonDown += (s, e) =>
                {
                    start = IsInside<VolumeBar>(e.OriginalSource) || IsInside<Button>(e.OriginalSource) ? null : e.GetPosition(this);
                };
                tile.PreviewMouseMove += (s, e) =>
                {
                    if (start == null || e.LeftButton != MouseButtonState.Pressed) return;
                    var p = e.GetPosition(this);
                    if (Math.Abs(p.X - start.Value.X) < 6 && Math.Abs(p.Y - start.Value.Y) < 6) return;
                    start = null;
                    StartDrag(tile, a);
                };
                tile.PreviewMouseLeftButtonUp += (s, e) => start = null;
                tile.MouseEnter += (s, e) => tile.Background = new SolidColorBrush(Color.FromArgb(36, 255, 255, 255));
                tile.MouseLeave += (s, e) => tile.Background = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255));
            }
            return tile;
        }

        private static bool IsInside<T>(object source) where T : DependencyObject
        {
            var d = source as DependencyObject;
            while (d != null) { if (d is T) return true; d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d); }
            return false;
        }

        // ---------- drag with a floating copy of the tile ----------

        private void StartDrag(Border tile, MixerApp a)
        {
            _dragging = true;
            Window ghost = null;
            try
            {
                ghost = new Window
                {
                    WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
                    Topmost = true, ShowActivated = false, IsHitTestVisible = false,
                    Width = tile.ActualWidth, Height = tile.ActualHeight,
                    Content = new Border
                    {
                        Background = new VisualBrush(tile) { Stretch = Stretch.None }, Opacity = 0.9, CornerRadius = new CornerRadius(11),
                        Effect = new DropShadowEffect { Color = Teal, ShadowDepth = 0, BlurRadius = 18, Opacity = 0.6 }
                    }
                };
                ghost.SourceInitialized += (s, e) =>
                {
                    var h = new WindowInteropHelper(ghost).Handle;
                    Native.SetWindowLong(h, -20, Native.GetWindowLong(h, -20) | Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
                };
                void Follow()
                {
                    if (!Native.GetCursorPos(out var pt)) return;
                    var dpi = VisualTreeHelper.GetDpi(this);
                    ghost.Left = pt.X / dpi.DpiScaleX - ghost.Width * 0.3;
                    ghost.Top = pt.Y / dpi.DpiScaleY - ghost.Height * 0.5;
                }
                Follow();
                ghost.Show();
                tile.Opacity = 0.35;
                GiveFeedbackEventHandler fb = (s, e) => { Follow(); e.UseDefaultCursors = true; };
                tile.GiveFeedback += fb;
                DragDrop.DoDragDrop(tile, new DataObject(DragFormat, a.Key), DragDropEffects.Move);
                tile.GiveFeedback -= fb;
            }
            catch (Exception ex) { Log.Error("Sound mixer drag", ex); }
            finally
            {
                try { ghost?.Close(); } catch { }
                tile.Opacity = 1;
                _dragging = false;
                Activate();
            }
        }

        // ---------- live meters and volumes ----------

        private void TickMeters()
        {
            bool syncVolumes = ++_volumeTick % 12 == 0;   // pick up changes made elsewhere about twice a second
            foreach (var (dev, bar, mute) in _deviceBars)
            {
                bar.Level = AppAudioMixer.DeviceLevel(dev);
                if (syncVolumes && !bar.IsDragging) { bar.Value = AppAudioMixer.DeviceVolume(dev); SetMuteLook(mute, bar, AppAudioMixer.DeviceMuted(dev)); }
            }
            foreach (var (app, bar, mute) in _appBars)
            {
                bar.Level = AppAudioMixer.AppLevel(app);
                if (syncVolumes && !bar.IsDragging) { bar.Value = AppAudioMixer.AppVolume(app); SetMuteLook(mute, bar, AppAudioMixer.AppMuted(app)); }
            }
        }

        private (Grid row, VolumeBar bar, Button mute) VolumeRow(float value, bool muted, double glyphSize, Action<float> set, Action<bool> setMute)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
            var bar = new VolumeBar { Value = value, Margin = new Thickness(6, 0, 6, 0) };
            var pct = new TextBlock { FontSize = 11.5, Foreground = DimBrush, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            var mute = IconButton("", "Mute", glyphSize);
            mute.Click += (s, e) => { bool state = !(bool)(mute.Tag ?? false); setMute(state); SetMuteLook(mute, bar, state); };
            SetMuteLook(mute, bar, muted);
            bar.ValueChanged += v => { set(v); pct.Text = $"{v * 100:0}%"; };
            pct.Text = $"{value * 100:0}%";
            bar.Repainted += () => pct.Text = $"{bar.Value * 100:0}%";
            row.Children.Add(mute);
            Grid.SetColumn(bar, 1);
            row.Children.Add(bar);
            Grid.SetColumn(pct, 2);
            row.Children.Add(pct);
            return (row, bar, mute);
        }

        private static void SetMuteLook(Button mute, VolumeBar bar, bool muted)
        {
            mute.Tag = muted;
            ((TextBlock)mute.Content).Text = muted ? "" : "";
            mute.Foreground = muted ? new SolidColorBrush(Color.FromRgb(255, 138, 128)) : TextBrush;
            mute.ToolTip = muted ? "Unmute" : "Mute";
            bar.Muted = muted;
        }

        private static Button IconButton(string glyph, string tip, double size = 13)
        {
            var b = new Button
            {
                Content = new TextBlock { Text = glyph, FontFamily = Glyphs, FontSize = size },
                ToolTip = tip, Width = 28, Height = 28, Padding = new Thickness(0), Cursor = Cursors.Hand,
                Background = Brushes.Transparent, BorderBrush = Brushes.Transparent, Foreground = TextBrush,
                Style = Application.Current.TryFindResource("DialogButton") as Style, Margin = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center
            };
            return b;
        }

        private static string DeviceGlyph(MixerDevice d) => d.FormFactor switch
        {
            3 => "",   // headphones
            5 => "",   // headset
            9 => "",   // a monitor or TV (HDMI / DisplayPort)
            7 or 8 => "", // digital out
            _ => d.Name.Contains("head", StringComparison.OrdinalIgnoreCase) ? "" : "", // speakers
        };
    }

    /// <summary>A volume slider with the live level drawn inside it: drag or click to set, scroll to nudge.</summary>
    public class VolumeBar : Grid
    {
        private static readonly Color Teal = Color.FromRgb(46, 230, 201), Yellow = Color.FromRgb(255, 214, 10);
        private readonly Border _track, _fill, _level;
        private readonly Ellipse _thumb;
        private float _value, _shown;
        private bool _muted;

        public event Action<float> ValueChanged;
        public event Action Repainted;
        public bool IsDragging { get; private set; }

        public VolumeBar()
        {
            Height = 22;
            Cursor = Cursors.Hand;
            Background = Brushes.Transparent;   // the whole height is clickable
            _track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), VerticalAlignment = VerticalAlignment.Center };
            _fill = new Border { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            _level = new Border { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            _thumb = new Ellipse
            {
                Width = 14, Height = 14, Fill = Brushes.White, Stroke = new SolidColorBrush(Teal), StrokeThickness = 2,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 6, Opacity = 0.5 }
            };
            Children.Add(_track);
            Children.Add(_fill);
            Children.Add(_level);
            Children.Add(_thumb);
            Paint();
            SizeChanged += (s, e) => Layout();

            MouseLeftButtonDown += (s, e) => { IsDragging = true; CaptureMouse(); FromMouse(e.GetPosition(this).X); e.Handled = true; };
            MouseMove += (s, e) => { if (IsDragging) FromMouse(e.GetPosition(this).X); };
            MouseLeftButtonUp += (s, e) => { IsDragging = false; ReleaseMouseCapture(); };
            LostMouseCapture += (s, e) => IsDragging = false;
            MouseWheel += (s, e) => { Set(_value + (e.Delta > 0 ? 0.02f : -0.02f)); e.Handled = true; };
        }

        public float Value { get => _value; set { _value = Math.Clamp(value, 0, 1); Layout(); Repainted?.Invoke(); } }
        public bool Muted { get => _muted; set { _muted = value; Paint(); } }

        /// <summary>The live level (0–1); falls back smoothly so it reads like a meter, not a flicker.</summary>
        public float Level
        {
            set
            {
                float target = Math.Clamp(value, 0, 1);
                _shown = target > _shown ? target : Math.Max(target, _shown - 0.04f);
                Layout();
            }
        }

        private void FromMouse(double x)
        {
            double w = Math.Max(1, ActualWidth - _thumb.Width);
            Set((float)((x - _thumb.Width / 2) / w));
        }

        private void Set(float v)
        {
            _value = Math.Clamp(v, 0, 1);
            Layout();
            ValueChanged?.Invoke(_value);
        }

        private void Paint()
        {
            _fill.Background = _muted
                ? new SolidColorBrush(Color.FromArgb(70, 255, 255, 255))
                : new LinearGradientBrush(Color.FromArgb(120, 46, 230, 201), Color.FromArgb(150, 46, 230, 201), 0);
            _level.Background = _muted
                ? Brushes.Transparent
                : new LinearGradientBrush(new GradientStopCollection { new GradientStop(Teal, 0), new GradientStop(Teal, 0.6), new GradientStop(Yellow, 1) }, 0);
            _thumb.Stroke = new SolidColorBrush(_muted ? Color.FromArgb(160, 255, 255, 255) : Teal);
        }

        private void Layout()
        {
            double w = Math.Max(0, ActualWidth);
            double usable = Math.Max(0, w - _thumb.Width);
            double vx = usable * _value;
            _fill.Width = vx + _thumb.Width / 2;
            _level.Width = Math.Max(0, (vx + _thumb.Width / 2) * _shown);
            _thumb.Margin = new Thickness(vx, 0, 0, 0);
        }
    }
}
