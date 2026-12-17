using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using SpectraDock.Interop;
using SpectraDock.Services;

namespace SpectraDock.Views
{
    /// <summary>
    /// Live thumbnails of an app's open windows, shown when you hover it in the dock (like the Windows taskbar).
    /// The pictures are drawn by Windows itself (DWM thumbnails): nothing is copied into the dock's memory, and they
    /// stay live, so a playing video keeps moving. Click a thumbnail to switch to that window, × to close it.
    /// </summary>
    public class PreviewWindow : Window
    {
        // ---------- Windows APIs ----------
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct PSIZE { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        private struct THUMBPROPS
        {
            public uint dwFlags; public RECT rcDestination; public RECT rcSource; public byte opacity;
            [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
            [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
        }
        private const uint DWM_TNP_RECTDESTINATION = 0x1, DWM_TNP_OPACITY = 0x4, DWM_TNP_VISIBLE = 0x8, DWM_TNP_SOURCECLIENTAREAONLY = 0x10;
        [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
        [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref THUMBPROPS props);
        [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out PSIZE size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder s, int max);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int index, int value);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
        [StructLayout(LayoutKind.Sequential)] private struct WRECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out WRECT r);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private const uint WM_CLOSE = 0x0010;
        private const int WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80;

        public class Target { public IntPtr Hwnd; public string Title; }

        /// <summary>The app's visible, normal windows (the same ones the taskbar would show).</summary>
        public static List<Target> WindowsOf(string exePath)
        {
            var list = new List<Target>();
            if (string.IsNullOrEmpty(exePath) || Targets.IsSpecial(exePath)) return list;
            var paths = new Dictionary<uint, string>();
            Native.EnumWindows((h, l) =>
            {
                if (!Native.IsWindowVisible(h) || Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero) return true;
                int len = Native.GetWindowTextLength(h);
                if (len == 0) return true;
                if ((Native.GetWindowLong(h, Native.GWL_EXSTYLE) & Native.WS_EX_TOOLWINDOW) != 0) return true;
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (!paths.TryGetValue(pid, out string p)) paths[pid] = p = Native.GetProcessPath(pid);
                if (p == null || !p.Equals(exePath, StringComparison.OrdinalIgnoreCase)) return true;
                var sb = new StringBuilder(len + 1);
                GetWindowText(h, sb, sb.Capacity);
                list.Add(new Target { Hwnd = h, Title = sb.ToString() });
                return true;
            }, IntPtr.Zero);
            return list;
        }

        // ---------- the window ----------

        private const double MaxThumbW = 230, MaxThumbH = 140;
        private readonly List<(IntPtr thumb, Border box, Target target)> _thumbs = new List<(IntPtr, Border, Target)>();
        private readonly List<(Border box, Target target)> _pending = new List<(Border, Target)>();
        private bool _logged;
        private readonly StackPanel _cards;
        private readonly FrameworkElement _anchor;
        private readonly string _edge;
        private IntPtr _hwnd;
        private readonly ImageSource _icon;

        /// <summary>Raised when the preview has nothing left to show (its last window was closed).</summary>
        public event Action Emptied;

        public PreviewWindow(FrameworkElement anchor, string edge, string appName, ImageSource icon, List<Target> windows,
                             List<string> recentFiles, Brush accent)
        {
            _anchor = anchor; _edge = edge; _icon = icon;
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; SizeToContent = SizeToContent.Manual;
            ShowInTaskbar = false; Topmost = true; ShowActivated = false;
            Background = new SolidColorBrush(Color.FromArgb(200, 16, 26, 30));
            FontFamily = Ui.Font; Foreground = Ui.Text;
            SourceInitialized += (s, e) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                // Never take focus away from what you're doing, and stay out of Alt+Tab.
                SetWindowLong(_hwnd, Native.GWL_EXSTYLE, Native.GetWindowLong(_hwnd, Native.GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
                Ui.Glass(this, false);
                // Live pictures need this window's handle, so they're hooked up now (the cards were laid out already).
                foreach (var c in _pending)
                {
                    if (DwmRegisterThumbnail(_hwnd, c.target.Hwnd, out IntPtr thumb) == 0) _thumbs.Add((thumb, c.box, c.target));
                }
                Place();
            };

            var root = new StackPanel { Margin = new Thickness(10) };
            root.Children.Add(new TextBlock { Text = appName, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 0, 4, 8) });
            _cards = new StackPanel { Orientation = edge == "Left" || edge == "Right" ? Orientation.Vertical : Orientation.Horizontal };
            root.Children.Add(_cards);
            if (windows.Count > 8)
                root.Children.Add(new TextBlock { Text = $"+{windows.Count - 8} more windows", Foreground = Ui.Dim, Margin = new Thickness(4, 6, 4, 0) });

            if (recentFiles != null && recentFiles.Count > 0)
            {
                root.Children.Add(new TextBlock { Text = "Recent", Foreground = Ui.Dim, FontSize = 12, Margin = new Thickness(4, 10, 4, 4) });
                foreach (var f in recentFiles.Take(5))
                {
                    string file = f;
                    var b = new Button
                    {
                        Content = new TextBlock { Text = Path.GetFileName(file), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 420 },
                        HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(6, 3, 6, 3), ToolTip = file,
                        Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Ui.Text, Cursor = Cursors.Hand
                    };
                    b.Click += (s, e) => { AppCatalog.Launch(file); Close(); };
                    root.Children.Add(b);
                }
            }
            foreach (var w in windows.Take(8)) AddCard(w, accent);
            Content = root;

            // Work out the exact size up front instead of letting the window size itself as pictures arrive; that
            // could leave it shorter than its content.
            root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Width = Math.Ceiling(root.DesiredSize.Width);
            Height = Math.Ceiling(root.DesiredSize.Height);

            Loaded += (s, e) => { Place(); UpdateThumbs(); };
            SizeChanged += (s, e) => UpdateThumbs();
            DpiChanged += (s, e) => Dispatcher.BeginInvoke(new Action(() => { Place(); UpdateThumbs(); }));
            ContentRendered += (s, e) => UpdateThumbs();
            Closed += (s, e) => { foreach (var t in _thumbs) DwmUnregisterThumbnail(t.thumb); _thumbs.Clear(); };
        }

        private void AddCard(Target w, Brush accent)
        {
            var card = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(6), Margin = new Thickness(3), Cursor = Cursors.Hand,
                BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent, Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)) };
            var stack = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var close = new Button { Content = "", FontFamily = Ui.Glyphs, FontSize = 10, Width = 22, Height = 22, Padding = new Thickness(0),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Ui.Dim, ToolTip = "Close window", Cursor = Cursors.Hand };
            DockPanel.SetDock(close, Dock.Right);
            head.Children.Add(close);
            head.Children.Add(new TextBlock { Text = w.Title, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = MaxThumbW - 26, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            stack.Children.Add(head);

            var box = new Border { Width = MaxThumbW, Height = MaxThumbH * 0.6, HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(box);
            card.Child = stack;
            _cards.Children.Add(card);

            bool minimized = Native.IsIconic(w.Hwnd);
            if (!minimized && GetWindowRect(w.Hwnd, out var src) && src.Right - src.Left > 0 && src.Bottom - src.Top > 0)
            {
                // Fit the window's shape into the card.
                double sw = src.Right - src.Left, sh = src.Bottom - src.Top;
                double scale = Math.Min(MaxThumbW / sw, MaxThumbH / sh);
                box.Width = Math.Max(60, Math.Round(sw * scale));
                box.Height = Math.Max(40, Math.Round(sh * scale));
                _pending.Add((box, w));
            }
            else
            {
                // Windows has no live picture of a minimized window, so show the app's icon instead.
                box.Height = MaxThumbH * 0.6;
                box.Child = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        new Image { Source = _icon, Width = 40, Height = 40, Opacity = 0.85 },
                        new TextBlock { Text = "Minimized", Foreground = Ui.Dim, FontSize = 11, Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center }
                    }
                };
            }

            card.MouseEnter += (s, e) => card.BorderBrush = accent;
            card.MouseLeave += (s, e) => card.BorderBrush = Brushes.Transparent;
            card.MouseLeftButtonUp += (s, e) =>
            {
                if (Native.IsIconic(w.Hwnd)) Native.ShowWindow(w.Hwnd, Native.SW_RESTORE);
                Native.SetForegroundWindow(w.Hwnd);
                Close();
            };
            close.Click += (s, e) =>
            {
                PostMessage(w.Hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                int i = _thumbs.FindIndex(t => t.target == w);
                if (i >= 0) { DwmUnregisterThumbnail(_thumbs[i].thumb); _thumbs.RemoveAt(i); }
                _cards.Children.Remove(card);
                if (_cards.Children.Count == 0) { Emptied?.Invoke(); Close(); return; }
                // Shrink to what's left.
                var root = (FrameworkElement)Content;
                root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Width = Math.Ceiling(root.DesiredSize.Width);
                Height = Math.Ceiling(root.DesiredSize.Height);
                Place();
            };
        }

        /// <summary>Points each live thumbnail at its card (in screen pixels, relative to this window).</summary>
        private void UpdateThumbs()
        {
            if (_hwnd == IntPtr.Zero) return;
            double k = VisualTreeHelper.GetDpi(this).DpiScaleX;
            foreach (var (thumb, box, target) in _thumbs)
            {
                if (!IsWindow(target.Hwnd)) continue;
                if (box.ActualWidth <= 0 || !box.IsVisible) continue;
                var p = box.TransformToAncestor(this).Transform(new Point(0, 0));
                // Keep the picture inside its slot and inside this window, whatever the scaling.
                double right = Math.Min(p.X + box.ActualWidth, ActualWidth), bottom = Math.Min(p.Y + box.ActualHeight, ActualHeight);
                var props = new THUMBPROPS
                {
                    dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_VISIBLE | DWM_TNP_OPACITY | DWM_TNP_SOURCECLIENTAREAONLY,
                    rcDestination = new RECT { Left = (int)Math.Round(p.X * k), Top = (int)Math.Round(p.Y * k), Right = (int)Math.Floor(right * k), Bottom = (int)Math.Floor(bottom * k) },
                    opacity = 255, fVisible = true, fSourceClientAreaOnly = false
                };
                DwmUpdateThumbnailProperties(thumb, ref props);
            }
        }

        /// <summary>Sits next to the hovered icon on the dock's open side, kept inside that monitor.</summary>
        private void Place()
        {
            if (_hwnd == IntPtr.Zero || !_anchor.IsVisible) return;
            var a = _anchor.PointToScreen(new Point(0, 0));
            var a2 = _anchor.PointToScreen(new Point(_anchor.ActualWidth, _anchor.ActualHeight));
            // Open outside the whole panel (not just the icon), so the dock or a floating panel never covers it.
            var host = Window.GetWindow(_anchor);
            if (host != null && GetWindowRect(new WindowInteropHelper(host).Handle, out var hr))
            {
                if (_edge == "Top" || _edge == "Bottom") { a.Y = hr.Top; a2.Y = hr.Bottom; }
                else { a.X = hr.Left; a2.X = hr.Right; }
            }
            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)((a.X + a2.X) / 2), (int)((a.Y + a2.Y) / 2)));
            var wa = screen.WorkingArea;
            double k = Monitors.Scale(screen);
            int w = (int)Math.Ceiling(Width * k), h = (int)Math.Ceiling(Height * k);
            int gap = (int)(10 * k);
            double x, y;
            switch (_edge)
            {
                case "Top": x = (a.X + a2.X - w) / 2; y = a2.Y + gap; break;
                case "Left": x = a2.X + gap; y = (a.Y + a2.Y - h) / 2; break;
                case "Right": x = a.X - w - gap; y = (a.Y + a2.Y - h) / 2; break;
                default: x = (a.X + a2.X - w) / 2; y = a.Y - h - gap; break;
            }
            x = Math.Clamp(x, wa.Left + 4, Math.Max(wa.Left + 4, wa.Right - w - 4));
            y = Math.Clamp(y, wa.Top + 4, Math.Max(wa.Top + 4, wa.Bottom - h - 4));
            // Above everything, including the dock and floating panels (which are "always on top" windows too).
            SetWindowPos(_hwnd, HWND_TOPMOST, (int)x, (int)y, w, h, 0x0010 /*NOACTIVATE*/);
            if (!_logged)
            {
                _logged = true;
                Log.Info($"Preview: {w}x{h} px at {(int)x},{(int)y}; panel {(int)a.X},{(int)a.Y}-{(int)a2.X},{(int)a2.Y}; edge {_edge}; " +
                         $"work area {wa.Left},{wa.Top}-{wa.Right},{wa.Bottom}; scale {k:0.##}");
            }
        }
    }
}
