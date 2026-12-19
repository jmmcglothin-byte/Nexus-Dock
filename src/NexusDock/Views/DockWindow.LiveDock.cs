using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NexusDock.Models;
using NexusDock.Services;

namespace NexusDock.Views
{
    public partial class DockWindow
    {
        private Popup _livePopup;
        private bool _launchingGroup;
        private readonly Dictionary<string, long> _recentStarts = new(StringComparer.OrdinalIgnoreCase);

        private void CloseLiveDock()
        {
            if (_livePopup != null) _livePopup.IsOpen = false;
        }

        private static TextBlock LiveText(string value, double size, Brush color = null) => new()
        {
            Text = value, FontSize = size, Foreground = color ?? Ui.Text,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
        };

        private static void AnimatePanel(FrameworkElement panel, PlacementMode side)
        {
            if (!SystemParameters.ClientAreaAnimation) return;
            panel.RenderTransformOrigin = side switch
            {
                PlacementMode.Right => new Point(0, .5),
                PlacementMode.Left => new Point(1, .5),
                PlacementMode.Bottom => new Point(.5, 0),
                _ => new Point(.5, 1)
            };
            var scale = new ScaleTransform();
            panel.RenderTransform = scale;
            var grow = new DoubleAnimation(.86, 1, TimeSpan.FromMilliseconds(175))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        }

        private void OpenLiveDock(FrameworkElement anchor, AppList group)
        {
            CloseLiveDock();
            CloseRecentPopup();
            var popup = NewPopup(anchor);
            _livePopup = popup;
            if (!SystemParameters.ClientAreaAnimation) popup.PopupAnimation = PopupAnimation.None;
            popup.Closed += (_, _) => { if (_livePopup == popup) _livePopup = null; };
            var side = popup.Placement;
            bool lateral = side == PlacementMode.Right || side == PlacementMode.Left;
            popup.Placement = PlacementMode.Custom;
            popup.CustomPopupPlacementCallback = (size, target, offset) =>
            {
                double x = (target.Width - size.Width) / 2, y = (target.Height - size.Height) / 2;
                double left = -size.Width - 10, right = target.Width + 10;
                double top = -size.Height - 10, bottom = target.Height + 10;
                if (lateral)
                {
                    bool toRight = side == PlacementMode.Right;
                    return new[] {
                        new CustomPopupPlacement(new Point(toRight ? right : left, y), PopupPrimaryAxis.Vertical),
                        new CustomPopupPlacement(new Point(toRight ? left : right, y), PopupPrimaryAxis.Vertical)
                    };
                }
                bool above = side == PlacementMode.Top;
                return new[] {
                    new CustomPopupPlacement(new Point(x, above ? top : bottom), PopupPrimaryAxis.Horizontal),
                    new CustomPopupPlacement(new Point(x, above ? bottom : top), PopupPrimaryAxis.Horizontal)
                };
            };

            var panel = new StackPanel { Width = 414, Margin = new Thickness(16, 14, 16, 12) };
            var header = new DockPanel();
            var identity = new ContentControl
            {
                Content = ListIcon(group, 36), FontFamily = Ui.Glyphs, FontSize = 24,
                VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0)
            };
            header.Children.Add(identity);
            var launch = Ui.Button("");
            launch.Background = Frozen(Color.FromRgb(193, 251, 237));
            launch.Foreground = Frozen(Color.FromRgb(8, 33, 38));
            launch.FontWeight = FontWeights.SemiBold;
            launch.Padding = new Thickness(14, 8, 14, 8);
            DockPanel.SetDock(launch, Dock.Right);
            header.Children.Add(launch);
            var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = LiveText(group.Name, 20);
            title.FontWeight = FontWeights.SemiBold;
            titles.Children.Add(title);
            var primary = group.Primary();
            var detail = LiveText("", 12, Ui.Dim);
            titles.Children.Add(detail);
            header.Children.Add(titles);
            panel.Children.Add(header);

            void Edit()
            {
                popup.IsOpen = false;
                OpenSettings("Apps");
                _settingsWindow.EditGroup(group.Id);
            }
            void Label()
            {
                launch.Content = primary == null ? "Add apps" : group.LaunchAll ? "Launch all" : "Launch";
                detail.Text = primary == null ? "Choose apps for this group" :
                    group.LaunchAll ? $"Launch all · {group.Apps.Count} apps" : "Launch " + EntryName(primary);
            }
            Label();
            launch.Click += async (_, _) =>
            {
                if (primary == null) { Edit(); return; }
                popup.IsOpen = false;
                await LaunchGroupAsync(group, group.LaunchAll ? group.Apps : new[] { primary });
            };

            var tiles = new WrapPanel { Width = 392 };
            foreach (var app in group.Apps)
            {
                var logo = new Image { Width = 32, Height = 32, Margin = new Thickness(0, 0, 0, 6) };
                var tile = new StackPanel { Width = 80 };
                tile.Children.Add(logo);
                var caption = LiveText(EntryName(app), 12);
                caption.TextAlignment = TextAlignment.Center;
                tile.Children.Add(caption);
                var button = Ui.Button("", app == primary ? VM.PrimaryBrush : Ui.Line);
                button.Content = tile;
                button.Width = 90;
                button.Padding = new Thickness(3, 10, 3, 9);
                button.Background = Frozen(Color.FromArgb(128, 5, 13, 29));
                button.ToolTip = EntryName(app) + (app == primary ? " · Primary" : "");
                System.Windows.Automation.AutomationProperties.SetName(button, EntryName(app));
                button.Click += async (_, _) =>
                {
                    popup.IsOpen = false;
                    await LaunchGroupAsync(group, new[] { app });
                };
                if (S.AnimateIcons && SystemParameters.ClientAreaAnimation)
                {
                    var lift = new TranslateTransform();
                    logo.RenderTransform = lift;
                    void Hover(double y) => lift.BeginAnimation(TranslateTransform.YProperty,
                        new DoubleAnimation(y, TimeSpan.FromMilliseconds(100)));
                    button.MouseEnter += (_, _) => Hover(-3);
                    button.MouseLeave += (_, _) => Hover(0);
                }
                button.Loaded += async (_, _) =>
                {
                    try { logo.Source = await Task.Run(() => AppCatalog.GetIcon(app.Path)); }
                    catch (Exception ex) { Log.Error("LiveDock icon", ex); }
                };
                tiles.Children.Add(button);
            }
            if (primary != null)
            {
                panel.Children.Add(new ScrollViewer
                {
                    Content = tiles, MaxHeight = 176, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(0, 10, 0, 8)
                });
                var tools = new DockPanel();
                var toggle = Ui.Switch(group.LaunchAll, enabled => { group.LaunchAll = enabled; SaveSettings(); Label(); });
                tools.Children.Add(toggle);
                var label = LiveText("Launch all", 13);
                label.Margin = new Thickness(8, 0, 0, 0);
                tools.Children.Add(label);
                var edit = Ui.Button("Edit group");
                edit.Click += (_, _) => Edit();
                DockPanel.SetDock(edit, Dock.Right);
                tools.Children.Add(edit);
                var capture = Ui.Button("Screenshot");
                capture.Click += async (_, _) =>
                {
                    popup.IsOpen = false;
                    await Task.Delay(180);
                    AppCatalog.Launch("ms-screenclip:");
                };
                DockPanel.SetDock(capture, Dock.Right);
                tools.Children.Add(capture);
                panel.Children.Add(tools);
            }

            var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            foreach (var gauge in new[] { VM.Cpu, VM.Gpu, VM.Ram })
            {
                var value = LiveText("", 13);
                value.MinWidth = 83;
                value.SetBinding(TextBlock.TextProperty, new Binding("Text") { Source = gauge, StringFormat = gauge.Label + "  {0}" });
                footer.Children.Add(value);
            }
            var lighting = LiveText(S.SignalRgbEnabled && !string.IsNullOrWhiteSpace(group.Effect)
                ? "SignalRGB · " + group.Effect : "Dock lighting", 12);
            lighting.TextAlignment = TextAlignment.Right;
            lighting.ToolTip = lighting.Text;
            footer.Children.Add(lighting);
            panel.Children.Add(footer);

            var outline = new LinearGradientBrush(_primary, _accent, 25);
            var glass = new Border
            {
                BorderBrush = outline, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(13),
                Child = new Border { Background = Frozen(Color.FromArgb(85, 3, 10, 25)), CornerRadius = new CornerRadius(12), Child = panel }
            };
            // Share the dock's live glass bitmap, including the SignalRGB glass zone.
            if (IsFrosted || IsFlat)
                glass.SetBinding(Border.BackgroundProperty, new Binding("TintBrush") { Source = VM });
            else
                glass.Background = new LinearGradientBrush(_primary, _accent, 32) { Opacity = .34 };
            var shell = new Border { Background = Frozen(Color.FromRgb(9, 19, 35)), CornerRadius = new CornerRadius(13), Child = glass };
            shell.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) popup.IsOpen = false; };
            System.Windows.Documents.TextElement.SetFontFamily(shell, Ui.Font);
            System.Windows.Documents.TextElement.SetFontSize(shell, 13);
            popup.Child = shell;
            popup.IsOpen = true;
            AnimatePanel(shell, side);
        }

        private static string EntryName(AppEntry app) =>
            string.IsNullOrWhiteSpace(app.Name) ? System.IO.Path.GetFileNameWithoutExtension(app.Path) : app.Name;

        private async Task LaunchGroupAsync(AppList group, IEnumerable<AppEntry> requested)
        {
            if (_launchingGroup) return;
            _launchingGroup = true;
            try
            {
                var primary = group?.Primary();
                var entries = requested.OrderBy(a => a == primary).ToList();
                var running = await Task.Run(AppCatalog.RunningExePaths);
                if (_quitting) return;
                foreach (var path in _recentStarts.Where(p => p.Value < Environment.TickCount64).Select(p => p.Key).ToArray())
                    _recentStarts.Remove(path);
                foreach (var app in entries)
                {
                    string path = AppCatalog.ResolveTarget(app.Path);
                    if (string.IsNullOrWhiteSpace(path)) continue;
                    bool active = running.Contains(path) || ((Targets.IsStore(path) || path.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
                        && running.Any(exe => AppMatch.Matches(app.Path, exe)));
                    if (active)
                    {
                        if (app == primary || entries.Count == 1) AppCatalog.FocusExisting(path);
                    }
                    else if (!_recentStarts.ContainsKey(path))
                    {
                        if (!AppCatalog.TryLaunch(app.Path, app.Args)) continue;
                        _recentStarts[path] = Environment.TickCount64 + 3000;
                        CountLaunch(app.Path);
                    }
                    if (app == primary) StartGroupScene(group);
                }
            }
            finally { _launchingGroup = false; }
        }
    }
}
