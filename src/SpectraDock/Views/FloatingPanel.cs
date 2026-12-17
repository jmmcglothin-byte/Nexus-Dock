using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shell;
using SpectraDock.Controls;
using SpectraDock.Interop;
using SpectraDock.Models;

namespace SpectraDock.Views
{
    /// <summary>A free-standing glass panel holding one or more detached modules.</summary>
    public class FloatingPanel : Window
    {
        public PanelLayout Layout { get; private set; }
        public StackPanel Host { get; }
        public NeonBorder NeonCore { get; }
        public NeonBorder NeonGlow { get; }
        public BlurEffect NeonBlur { get; }
        public IntPtr Handle { get; private set; }
        private readonly Border _tint;
        private readonly Border _finish = new Border { CornerRadius = new CornerRadius(8), IsHitTestVisible = false };
        private readonly StackPanel _grip;
        private readonly StackPanel _outer;
        private readonly DockWindow _dock;

        public FloatingPanel(DockWindow dock, PanelLayout layout, object dataContext)
        {
            _dock = dock;
            Layout = layout;
            DataContext = dataContext;
            Title = "SpectraDock panel";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            Background = Brushes.Transparent;
            AllowDrop = true;
            UseLayoutRounding = true;
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI");
            Foreground = new SolidColorBrush(Color.FromRgb(0xEA, 0xFF, 0xFB));
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                GlassFrameThickness = new Thickness(-1), CaptionHeight = 0, ResizeBorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false
            });

            var root = new Grid();
            _tint = new Border { BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8) };
            _tint.SetBinding(Border.BackgroundProperty, new Binding("TintBrush"));
            root.Children.Add(_tint);
            root.Children.Add(_finish);
            NeonBlur = new BlurEffect { Radius = 4, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance };
            NeonGlow = new NeonBorder { IsHitTestVisible = false, Thickness = 3, Inset = 1.5, Radius = 8, Opacity = 0.5, Effect = NeonBlur };
            NeonCore = new NeonBorder { IsHitTestVisible = false, Thickness = 1.6, Inset = 1, Radius = 8 };
            root.Children.Add(NeonGlow);
            root.Children.Add(NeonCore);

            _outer = new StackPanel { Margin = new Thickness(8, 6, 8, 6) };
            _outer.SetBinding(StackPanel.OrientationProperty, new Binding { Path = new PropertyPath(DockLayout.OrientationProperty), RelativeSource = RelativeSource.Self });
            _grip = BuildGrip();
            _outer.Children.Add(_grip);
            Host = new StackPanel();
            Host.SetBinding(StackPanel.OrientationProperty, new Binding { Path = new PropertyPath(DockLayout.OrientationProperty), RelativeSource = RelativeSource.Self });
            _outer.Children.Add(Host);
            root.Children.Add(_outer);
            _corner = BuildCorner();
            root.Children.Add(_corner);
            Content = root;
            ApplyOrientation();

            SourceInitialized += (s, e) =>
            {
                Handle = new WindowInteropHelper(this).Handle;
                HwndSource.FromHwnd(Handle).CompositionTarget.BackgroundColor = Colors.Transparent;
                int ex = Native.GetWindowLong(Handle, Native.GWL_EXSTYLE);
                Native.SetWindowLong(Handle, Native.GWL_EXSTYLE, (ex | Native.WS_EX_TOOLWINDOW) & ~Native.WS_EX_APPWINDOW);
                int dark = 1, corner = Native.DWMWCP_ROUND, backdrop = _flat ? 1 : Native.DWMSBT_TRANSIENTWINDOW;
                Native.DwmSetWindowAttribute(Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
                Native.DwmSetWindowAttribute(Handle, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
                Native.DwmSetWindowAttribute(Handle, Native.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
                HwndSource.FromHwnd(Handle).AddHook(KeepEdgeOnResize);
            };
            Loaded += (s, e) => PlaceOnScreen();
            LocationChanged += (s, e) => { if (IsLoaded && _moving) { Layout.X = Left; Layout.Y = Top; } };
        }

        /// <summary>Flat style: no frosted blur and no edge line. Otherwise the normal acrylic glass.</summary>
        public void ApplyStyle(bool flat, bool noBackdrop)
        {
            _flat = flat; _noBackdrop = noBackdrop;
            _finish.Background = flat ? null : DockWindow.FinishBrush;
            _tint.BorderBrush = flat ? Brushes.Transparent : new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255));
            if (Handle == IntPtr.Zero || noBackdrop) return;
            int backdrop = flat ? 1 : Native.DWMSBT_TRANSIENTWINDOW;
            Native.DwmSetWindowAttribute(Handle, Native.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
        }
        private bool _flat, _noBackdrop;

        public void SetLayout(PanelLayout layout)
        {
            Layout = layout;
            ApplyOrientation();
        }

        public void ApplyOrientation()
        {
            DockLayout.SetOrientation(this, Layout.Vertical ? Orientation.Vertical : Orientation.Horizontal);
        }

        public void ApplyScale(double scale)
        {
            _outer.LayoutTransform = Math.Abs(scale - 1) < 0.001 ? Transform.Identity : new ScaleTransform(scale, scale);
        }

        public void PlaceOnScreen()
        {
            if (Layout.HasPx && Handle != IntPtr.Zero)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (Handle == IntPtr.Zero) return;
                    SpectraDock.Services.Monitors.PlaceAnchored(Handle, Layout);
                    Layout.X = Left; Layout.Y = Top;
                }), System.Windows.Threading.DispatcherPriority.Loaded);
                return;
            }
            // First placement of a new panel (or one saved by an older version): start from the saved point,
            // then record it in screen pixels with its anchored corner.
            double w = SystemParameters.VirtualScreenWidth, h = SystemParameters.VirtualScreenHeight;
            double x0 = SystemParameters.VirtualScreenLeft, y0 = SystemParameters.VirtualScreenTop;
            Left = Math.Clamp(Layout.X, x0, Math.Max(x0, x0 + w - Math.Max(ActualWidth, 40)));
            Top = Math.Clamp(Layout.Y, y0, Math.Max(y0, y0 + h - Math.Max(ActualHeight, 40)));
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (Handle == IntPtr.Zero) return;
                SpectraDock.Services.Monitors.RecordPanel(Handle, Layout, snap: false);
                Layout.X = Left; Layout.Y = Top;
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // ---------- growing and shrinking from the right side ----------

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct WINDOWPOS { public IntPtr hwnd, after; public int x, y, cx, cy; public uint flags; }

        /// <summary>A panel on the right side of its screen grows and shrinks to the left (its right edge stays put);
        /// on the left side it grows to the right. Same for bottom and top. Done as Windows resizes the window, so
        /// the edge never moves, not even for a frame: the edit grip appearing or disappearing, modules added,
        /// running apps opening and closing.</summary>
        private IntPtr KeepEdgeOnResize(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_WINDOWPOSCHANGING = 0x0046;
            const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2;
            if (msg != WM_WINDOWPOSCHANGING || _moving || _resizing || lParam == IntPtr.Zero) return IntPtr.Zero;
            try
            {
                var wp = System.Runtime.InteropServices.Marshal.PtrToStructure<WINDOWPOS>(lParam);
                if ((wp.flags & SWP_NOSIZE) != 0 || !Native.GetWindowRect(hwnd, out var r)) return IntPtr.Zero;
                int curW = r.Right - r.Left, curH = r.Bottom - r.Top;
                if (wp.cx == curW && wp.cy == curH) return IntPtr.Zero;
                // A real move (somewhere new) is left alone; only a resize in place is re-anchored.
                if ((wp.flags & SWP_NOMOVE) == 0 && (wp.x != r.Left || wp.y != r.Top)) return IntPtr.Zero;
                bool right, bottom;
                if (Layout.HasPx) { right = Layout.AnchorRight; bottom = Layout.AnchorBottom; }
                else
                {
                    var b = System.Windows.Forms.Screen.FromHandle(hwnd).Bounds;
                    right = (r.Left + r.Right) / 2 > b.Left + b.Width / 2;
                    bottom = (r.Top + r.Bottom) / 2 > b.Top + b.Height / 2;
                }
                int x = right ? r.Right - wp.cx : r.Left;
                int y = bottom ? r.Bottom - wp.cy : r.Top;
                if (x == r.Left && y == r.Top) return IntPtr.Zero;
                wp.x = x; wp.y = y; wp.flags &= ~SWP_NOMOVE;
                System.Runtime.InteropServices.Marshal.StructureToPtr(wp, lParam, false);
                SpectraDock.Services.Log.Info($"Panel {string.Join("+", Layout.Modules)}: {curW}x{curH} -> {wp.cx}x{wp.cy}, kept the {(right ? "right" : "left")}/{(bottom ? "bottom" : "top")} edge");
            }
            catch (Exception ex) { SpectraDock.Services.Log.Error("Panel resize anchor", ex); }
            return IntPtr.Zero;
        }

        // ---------- edit mode: grip to move, rotate and dissolve ----------

        private bool _moving, _resizing;

        private StackPanel BuildGrip()
        {
            var grip = new StackPanel { Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            grip.SetBinding(StackPanel.OrientationProperty, new Binding { Path = new PropertyPath(DockLayout.OrientationProperty), RelativeSource = RelativeSource.Self });
            Button Btn(string glyph, string tip)
            {
                var b = new Button { Content = glyph, ToolTip = tip, Width = 26, Height = 26, Margin = new Thickness(1), FontSize = 13,
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Foreground = new SolidColorBrush(Color.FromRgb(255, 214, 10)) };
                if (_dock.TryFindResource("GlassButton") is Style st) b.Style = st;
                return b;
            }
            var move = Btn("", "Drag to move this panel");
            move.Cursor = Cursors.SizeAll;
            move.PreviewMouseLeftButtonDown += (s, e) =>
            {
                _moving = true;
                try { DragMove(); } catch { }
                _moving = false;
                SpectraDock.Services.Monitors.RecordPanel(Handle, Layout, snap: true);
                Layout.X = Left; Layout.Y = Top;
                SpectraDock.Services.Log.Info($"Panel {string.Join("+", Layout.Modules)} placed at {Layout.PxLeft},{Layout.PxTop}-{Layout.PxRight},{Layout.PxBottom}, holds the {(Layout.AnchorRight ? "right" : "left")}/{(Layout.AnchorBottom ? "bottom" : "top")} edge");
                _dock.SaveSettings();
                e.Handled = true;
            };
            var rotate = Btn("", "Switch this panel between horizontal and vertical");
            rotate.Click += (s, e) => { Layout.Vertical = !Layout.Vertical; ApplyOrientation(); _dock.LayoutChanged(); };
            var dissolve = Btn("", "Send these modules back to the main dock");
            dissolve.Click += (s, e) => _dock.DissolvePanel(Layout.Id);
            var smaller = Btn("\uE738", "Make this panel smaller");
            smaller.Click += (s, e) => Resize(-0.1);
            var bigger = Btn("\uE710", "Make this panel bigger");
            bigger.Click += (s, e) => Resize(+0.1);
            grip.Children.Add(move);
            grip.Children.Add(smaller);
            grip.Children.Add(bigger);
            grip.Children.Add(rotate);
            grip.Children.Add(dissolve);
            return grip;
        }

        public bool EditMode
        {
            set
            {
                _grip.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
                _corner.Visibility = _grip.Visibility;
            }
        }

        private void Resize(double delta)
        {
            Layout.Scale = Math.Clamp(Math.Round(((Layout.Scale <= 0 ? 1 : Layout.Scale) + delta) * 20) / 20, 0.5, 2.0);
            ApplyScale(Layout.Scale);
            _dock.SaveSettings();
        }

        // Drag the bottom-right corner to scale the panel smoothly.
        private System.Windows.Controls.Primitives.Thumb _corner;
        private System.Windows.Controls.Primitives.Thumb BuildCorner()
        {
            var t = new System.Windows.Controls.Primitives.Thumb
            {
                Width = 14, Height = 14, Cursor = Cursors.SizeNWSE, Visibility = Visibility.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 2, 2),
                ToolTip = "Drag to resize this panel"
            };
            var tpl = new ControlTemplate(typeof(System.Windows.Controls.Primitives.Thumb));
            var f = new FrameworkElementFactory(typeof(Border));
            f.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(255, 214, 10)));
            f.SetValue(Border.CornerRadiusProperty, new CornerRadius(3, 0, 6, 0));
            tpl.VisualTree = f;
            t.Template = tpl;
            // Uses the real cursor movement (the handle itself moves as the panel grows).
            double start = 1, baseSize = 200;
            Native.POINT origin = default;
            t.DragStarted += (s, e) =>
            {
                _resizing = true;   // the handle follows the cursor, so the top-left stays put while dragging
                start = Layout.Scale <= 0 ? 1 : Layout.Scale;
                baseSize = Math.Max(120, Math.Max(ActualWidth, ActualHeight) / start);
                Native.GetCursorPos(out origin);
            };
            t.DragDelta += (s, e) =>
            {
                Native.GetCursorPos(out var now);
                double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
                double moved = ((now.X - origin.X) + (now.Y - origin.Y)) / dpi;
                double next = Math.Clamp(start + moved / baseSize, 0.5, 2.0);
                Layout.Scale = next;
                ApplyScale(next);
            };
            t.DragCompleted += (s, e) =>
            {
                _resizing = false;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    SpectraDock.Services.Monitors.RecordPanel(Handle, Layout, snap: true);
                    Layout.X = Left; Layout.Y = Top;
                    _dock.SaveSettings();
                }), System.Windows.Threading.DispatcherPriority.Render);
            };
            return t;
        }
    }
}
