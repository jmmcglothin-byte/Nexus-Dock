using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NexusDock.Controls;
using NexusDock.Interop;
using NexusDock.Models;
using NexusDock.Services;

namespace NexusDock.Views
{
    /// <summary>
    /// Modular layout: the dock's areas are modules that can be reordered, detached into floating panels,
    /// combined with other modules anywhere on screen, or hidden.
    /// </summary>
    public partial class DockWindow
    {
        private readonly Dictionary<string, FrameworkElement> _moduleElements = new Dictionary<string, FrameworkElement>();
        private readonly Dictionary<string, ModuleFrame> _frames = new Dictionary<string, ModuleFrame>();
        private readonly Dictionary<string, FloatingPanel> _floats = new Dictionary<string, FloatingPanel>();
        private bool _editMode;
        private Window _editBanner;

        public bool EditMode => _editMode;
        internal IEnumerable<FloatingPanel> FloatingPanels => _floats.Values;

        /// <summary>Called once after InitializeComponent: lifts the modules out of the XAML so panels can host them.</summary>
        private void InitModules()
        {
            _moduleElements[ModuleIds.Gauges] = ModGauges;
            _moduleElements[ModuleIds.Tabs] = TabsList;
            _moduleElements[ModuleIds.Apps] = ModApps;
            _moduleElements[ModuleIds.Media] = ModMedia;
            _moduleElements[ModuleIds.Running] = ModRunning;
            _moduleElements[ModuleIds.Connections] = ModConnections;
            _moduleElements[ModuleIds.Downloads] = ModDownloads;
            _moduleElements[ModuleIds.Tools] = ModTools;
            _moduleElements[ModuleIds.Start] = ModStart;
            MainStack.Children.Clear();
            foreach (var kv in _moduleElements)
            {
                var frame = new ModuleFrame(kv.Key, ModuleIds.Title(kv.Key), kv.Value);
                frame.Overlay.MouseLeftButtonDown += (s, e) => BeginModuleDrag(frame, e);
                frame.Overlay.MouseMove += (s, e) => ModuleDragMove(frame, e);
                frame.Overlay.MouseLeftButtonUp += (s, e) => EndModuleDrag(frame, e);
                frame.Overlay.MouseRightButtonUp += (s, e) => { e.Handled = true; ShowModuleMenu(frame); };
                _frames[kv.Key] = frame;
            }
        }

        // =====================================================================
        // Layout
        // =====================================================================

        public void ApplyModuleLayout()
        {
            SettingsStore.NormalizeLayout(S);
            foreach (var f in _frames.Values)
                if (f.Parent is Panel p) p.Children.Remove(f);

            var main = S.Panels.First(p => p.IsMain);
            foreach (var id in main.Modules) MainStack.Children.Add(_frames[id]);

            var wanted = S.Panels.Where(p => !p.IsMain).ToList();
            foreach (var gone in _floats.Keys.Except(wanted.Select(p => p.Id)).ToList())
            {
                _floats[gone].Close();
                _floats.Remove(gone);
            }
            foreach (var layout in wanted)
            {
                if (!_floats.TryGetValue(layout.Id, out var panel))
                {
                    panel = new FloatingPanel(this, layout, VM) { Topmost = S.DockOnTop };
                    panel.DragOver += Window_DragOver;
                    panel.Drop += Window_Drop;
                    panel.ApplyStyle(IsFlat, _noBackdrop);
                    _floats[layout.Id] = panel;
                }
                panel.SetLayout(layout);
                panel.Host.Children.Clear();
                foreach (var id in layout.Modules) panel.Host.Children.Add(_frames[id]);
                panel.ApplyScale(Math.Clamp(layout.Scale <= 0 ? 1 : layout.Scale, 0.5, 2.0));
                panel.EditMode = _editMode;
                if (!_game.Active && !_hiddenByUser && !panel.IsVisible && IsLoaded) panel.Show();
                var pl = panel;
                Dispatcher.BeginInvoke(new Action(() => { if (pl.IsLoaded) pl.PlaceOnScreen(); }), DispatcherPriority.Loaded);
            }

            foreach (var f in _frames.Values) f.EditMode = _editMode;
            UpdateSeparators();
            ApplyNeonToFloats();

            // An empty main dock stays out of the way, except in edit mode where it's a drop target.
            MainStack.MinWidth = _editMode ? 140 : 0;
            MainStack.MinHeight = _editMode ? 52 : 0;
            if (!IsLoaded) return;
            bool mainEmpty = main.Modules.Count == 0;
            if (mainEmpty && IsVisible && !_editMode) Hide();
            else if (!mainEmpty && !IsVisible && !_game.Active && !_hiddenByUser) { Show(); Reposition(); }
        }

        /// <summary>Saves and re-applies the layout (used by floating panels).</summary>
        public void LayoutChanged()
        {
            SaveSettings();
            ApplyModuleLayout();
            ApplySettings(); // a hidden module also stops its background work (running-app scans, network checks…)
        }

        public void DissolvePanel(string panelId)
        {
            var panel = S.Panels.FirstOrDefault(p => p.Id == panelId && !p.IsMain);
            if (panel == null) return;
            S.Panels.First(p => p.IsMain).Modules.AddRange(panel.Modules);
            S.Panels.Remove(panel);
            LayoutChanged();
        }

        public void ResetLayout()
        {
            S.Panels.Clear();
            S.HiddenModules.Clear();
            LayoutChanged();
        }

        public void DetachModule(string id)
        {
            var host = Window.GetWindow(_frames[id]);
            Point at = new Point(SystemParameters.WorkArea.Left + 80, SystemParameters.WorkArea.Top + 80);
            try
            {
                var pt = _frames[id].PointToScreen(new Point(0, -90));
                at = PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice.Transform(pt);
            }
            catch { }
            MoveModule(id, null, 0, at);
        }

        public void ReturnModule(string id)
        {
            var main = S.Panels.First(p => p.IsMain);
            MoveModule(id, main, main.Modules.Count, default);
        }

        public void HideModule(string id)
        {
            foreach (var p in S.Panels) p.Modules.Remove(id);
            if (!S.HiddenModules.Contains(id)) S.HiddenModules.Add(id);
            LayoutChanged();
        }

        public void ShowModule(string id)
        {
            S.HiddenModules.Remove(id);
            S.Panels.First(p => p.IsMain).Modules.Add(id);
            LayoutChanged();
        }

        private void UpdateSeparators()
        {
            foreach (var host in AllHosts())
            {
                var o = DockLayout.GetOrientation(host);
                bool first = true;
                foreach (var f in host.Children.OfType<ModuleFrame>())
                {
                    f.SetSeparatorSize(o);
                    bool visible = f.Visibility == Visibility.Visible;
                    f.ShowSeparator = visible && !first;
                    if (visible) first = false;
                }
            }
        }

        private IEnumerable<Panel> AllHosts()
        {
            yield return MainStack;
            foreach (var p in _floats.Values) yield return p.Host;
        }

        private void ApplyNeonToFloats()
        {
            foreach (var p in _floats.Values)
            {
                p.NeonCore.Visibility = NeonCore.Visibility;
                p.NeonGlow.Visibility = NeonGlow.Visibility;
                p.NeonGlow.Opacity = NeonGlow.Opacity;
                p.NeonBlur.Radius = NeonBlur.Radius;
            }
        }

        private void SetFloatsVisible(bool visible)
        {
            foreach (var p in _floats.Values)
            {
                if (visible && !p.IsVisible) { p.Show(); p.PlaceOnScreen(); }
                else if (!visible && p.IsVisible) p.Hide();
            }
            EnsureRenderLoop();
        }

        // =====================================================================
        // Edit mode
        // =====================================================================

        public void SetEditMode(bool on)
        {
            _editMode = on;
            foreach (var f in _frames.Values) f.EditMode = on;
            foreach (var p in _floats.Values) p.EditMode = on;
            MainStack.MinWidth = on ? 140 : 0;
            MainStack.MinHeight = on ? 52 : 0;
            if (on)
            {
                if (!IsVisible) { Show(); Reposition(); } // the main dock must be visible as a drop target
                SetFloatsVisible(true);
                ShowEditBanner();
            }
            else
            {
                _editBanner?.Close();
                _editBanner = null;
                SaveSettings();
                ApplyModuleLayout();
            }
            UpdateSeparators();
        }

        private void ShowEditBanner()
        {
            if (_editBanner != null) return;
            var text = new TextBlock
            {
                Text = "Editing layout: drag a module to reorder it, drop it on the desktop to detach it, or onto another panel to combine. Right-click a module to hide it.",
                Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, MaxWidth = 520, VerticalAlignment = VerticalAlignment.Center, FontSize = 13
            };
            var done = new Button { Content = "Done", Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(14, 0, 0, 0), Foreground = Brushes.Black,
                Background = new SolidColorBrush(Color.FromRgb(255, 214, 10)), BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
            done.Click += (s, e) => SetEditMode(false);
            var reset = new Button { Content = "Reset layout", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(8, 0, 0, 0),
                Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
            reset.Click += (s, e) =>
            {
                if (MessageBox.Show("Put every module back in the main dock in its original order?", "SpectraDock", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                    ResetLayout();
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(text);
            row.Children.Add(reset);
            row.Children.Add(done);
            _editBanner = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true,
                ShowInTaskbar = false, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
                Content = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(240, 16, 34, 38)), BorderBrush = new SolidColorBrush(Color.FromRgb(255, 214, 10)),
                    BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 10, 12, 10), Child = row
                }
            };
            _editBanner.Loaded += (s, e) =>
            {
                // Centre it at the top of the monitor the dock is on.
                var wa = DockScreen().WorkingArea;
                double k = Monitors.Scale(DockScreen());
                Monitors.MoveTo(new System.Windows.Interop.WindowInteropHelper(_editBanner).Handle,
                    (int)(wa.Left + (wa.Width - _editBanner.ActualWidth * k) / 2), (int)(wa.Top + 16 * k));
            };
            _editBanner.Show();
        }

        private void ShowModuleMenu(ModuleFrame frame)
        {
            var popup = NewPopup(frame);
            var stack = new StackPanel { MinWidth = 190 };
            stack.Children.Add(new TextBlock { Text = ModuleIds.Title(frame.ModuleId), Opacity = 0.65, FontSize = 12, Margin = new Thickness(8, 2, 8, 6) });
            var hide = MenuButton("", "Hide this module");
            hide.Click += (s, e) =>
            {
                popup.IsOpen = false;
                foreach (var p in S.Panels) p.Modules.Remove(frame.ModuleId);
                if (!S.HiddenModules.Contains(frame.ModuleId)) S.HiddenModules.Add(frame.ModuleId);
                LayoutChanged();
                Notify(ModuleIds.Title(frame.ModuleId) + " hidden. Bring it back from Settings → Layout.");
            };
            stack.Children.Add(hide);
            var detach = MenuButton("", "Detach into its own panel");
            detach.Click += (s, e) =>
            {
                popup.IsOpen = false;
                var pt = frame.PointToScreen(new Point(0, -80));
                var dip = PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice.Transform(pt);
                MoveModule(frame.ModuleId, null, 0, dip);
            };
            stack.Children.Add(detach);
            popup.Child = PopupChrome(stack);
            popup.IsOpen = true;
        }

        // =====================================================================
        // Dragging modules
        // =====================================================================

        private Point _dragStartScreen;
        private bool _dragging;
        private Window _ghost;

        private void BeginModuleDrag(ModuleFrame frame, MouseButtonEventArgs e)
        {
            if (!_editMode) return;
            _dragStartScreen = frame.PointToScreen(e.GetPosition(frame));
            _dragging = false;
            frame.Overlay.CaptureMouse();
            e.Handled = true;
        }

        private void ModuleDragMove(ModuleFrame frame, MouseEventArgs e)
        {
            if (!frame.Overlay.IsMouseCaptured) return;
            var now = frame.PointToScreen(e.GetPosition(frame));
            if (!_dragging && (Math.Abs(now.X - _dragStartScreen.X) > 6 || Math.Abs(now.Y - _dragStartScreen.Y) > 6))
            {
                _dragging = true;
                ShowGhost(ModuleIds.Title(frame.ModuleId));
            }
            if (_dragging && _ghost != null)
            {
                var dip = PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice.Transform(now);
                _ghost.Left = dip.X + 14;
                _ghost.Top = dip.Y + 10;
            }
        }

        private void EndModuleDrag(ModuleFrame frame, MouseButtonEventArgs e)
        {
            if (!frame.Overlay.IsMouseCaptured) return;
            frame.Overlay.ReleaseMouseCapture();
            _ghost?.Close();
            _ghost = null;
            if (!_dragging) return;
            _dragging = false;

            Native.GetCursorPos(out var cp);
            var screenPx = new Point(cp.X, cp.Y);
            var dip = PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice.Transform(screenPx);

            // Which panel is under the cursor?
            var targets = new List<(PanelLayout layout, Panel host, IntPtr hwnd)>
            {
                (S.Panels.First(p => p.IsMain), MainStack, IsVisible ? _hwnd : IntPtr.Zero)
            };
            foreach (var p in _floats.Values) targets.Add((p.Layout, p.Host, p.IsVisible ? p.Handle : IntPtr.Zero));
            foreach (var t in targets)
            {
                if (t.hwnd == IntPtr.Zero || !Native.GetWindowRect(t.hwnd, out var r)) continue;
                if (cp.X < r.Left || cp.X > r.Right || cp.Y < r.Top || cp.Y > r.Bottom) continue;
                var o = DockLayout.GetOrientation(t.host);
                int index = 0;
                foreach (var f in t.host.Children.OfType<ModuleFrame>())
                {
                    if (f == frame || f.Visibility != Visibility.Visible) continue;
                    var c = f.PointToScreen(new Point(f.ActualWidth / 2, f.ActualHeight / 2));
                    double along = o == Orientation.Horizontal ? cp.X - c.X : cp.Y - c.Y;
                    if (along > 0) index = t.layout.Modules.Where(m => m != frame.ModuleId).ToList().IndexOf(f.ModuleId) + 1;
                }
                MoveModule(frame.ModuleId, t.layout, index, dip);
                return;
            }
            // Dropped on the desktop: start a new floating panel there.
            MoveModule(frame.ModuleId, null, 0, dip);
        }

        private void MoveModule(string id, PanelLayout target, int index, Point dropDip)
        {
            foreach (var p in S.Panels) p.Modules.Remove(id);
            S.HiddenModules.Remove(id);
            if (target == null)
            {
                target = new PanelLayout { X = dropDip.X - 20, Y = dropDip.Y - 20, Vertical = false };
                S.Panels.Add(target);
            }
            index = Math.Clamp(index, 0, target.Modules.Count);
            target.Modules.Insert(index, id);
            LayoutChanged();
        }

        private void ShowGhost(string title)
        {
            _ghost = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true,
                ShowInTaskbar = false, ShowActivated = false, IsHitTestVisible = false, SizeToContent = SizeToContent.WidthAndHeight,
                Content = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(230, 16, 34, 38)), BorderBrush = new SolidColorBrush(Color.FromRgb(255, 214, 10)),
                    BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 10, 5),
                    Child = new TextBlock { Text = title, Foreground = Brushes.White, FontSize = 12 }
                }
            };
            _ghost.SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(_ghost).Handle;
                int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
                Native.SetWindowLong(h, Native.GWL_EXSTYLE, ex | Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            };
            _ghost.Show();
        }

        // =====================================================================
        // Popups anchored to whichever panel a control lives in
        // =====================================================================

        private PlacementMode PopupPlacement(FrameworkElement target)
        {
            var host = target == null ? null : Window.GetWindow(target);
            if (host == null || host == this) return PopupPlacement();
            try
            {
                // Open towards the middle of whichever monitor the panel is on.
                var c = target.PointToScreen(new Point(target.ActualWidth / 2, target.ActualHeight / 2));
                var b = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)c.X, (int)c.Y)).Bounds;
                bool vertical = host is FloatingPanel fp && fp.Layout.Vertical;
                if (vertical) return c.X < b.Left + b.Width / 2 ? PlacementMode.Right : PlacementMode.Left;
                return c.Y > b.Top + b.Height / 2 ? PlacementMode.Top : PlacementMode.Bottom;
            }
            catch { return PlacementMode.Top; }
        }
    }
}
