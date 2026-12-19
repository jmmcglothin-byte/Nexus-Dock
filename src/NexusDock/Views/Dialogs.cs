using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using NexusDock.Interop;

namespace NexusDock.Views
{
    internal static class Ui
    {
        public static readonly Brush Text = Make(234, 255, 251);
        public static readonly Brush Dim = Make(150, 180, 178);
        public static readonly Brush Danger = Make(255, 138, 128);
        public static readonly Brush Panel = new SolidColorBrush(Color.FromArgb(250, 14, 30, 34));
        public static readonly Brush Line = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255));
        public static readonly FontFamily Glyphs = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        public static readonly FontFamily Font = new FontFamily("Segoe UI Variable Text, Segoe UI");

        private static Brush Make(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }

        public static Button Button(string text, Brush border = null, Brush fg = null)
        {
            var b = new Button
            {
                Content = text,
                Padding = new Thickness(14, 6, 14, 6),
                Margin = new Thickness(4),
                Foreground = fg ?? Text,
                BorderBrush = border ?? Line,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            var style = Application.Current.TryFindResource("DialogButton") as Style;
            if (style != null) b.Style = style;
            return b;
        }

        /// <summary>An on/off switch in the dock's style.</summary>
        public static FrameworkElement Switch(bool value, Action<bool> onChange)
        {
            bool state = value;
            var knob = new System.Windows.Shapes.Ellipse { Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Left };
            var track = new Border
            {
                Width = 40, Height = 22, CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1),
                Child = knob, Cursor = System.Windows.Input.Cursors.Hand, VerticalAlignment = VerticalAlignment.Center
            };
            void Paint()
            {
                var teal = new SolidColorBrush(Color.FromRgb(46, 230, 201));
                track.Background = state ? teal : new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
                track.BorderBrush = state ? teal : new SolidColorBrush(Color.FromArgb(70, 255, 255, 255));
                knob.Margin = new Thickness(state ? 20 : 2, 0, 0, 0);
                knob.Fill = state ? new SolidColorBrush(Color.FromRgb(10, 26, 31)) : Brushes.White;
            }
            Paint();
            track.MouseLeftButtonUp += (s, e) => { state = !state; Paint(); onChange(state); };
            return track;
        }

        /// <summary>Dark title bar + acrylic for any window (Windows 11 22H2+, harmless elsewhere).</summary>
        public static void Glass(Window w, bool acrylic = true)
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            int dark = 1, backdrop = 3, corner = Native.DWMWCP_ROUND;
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            if (acrylic) Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
        }
    }

    /// <summary>"Uninstall X?" confirmation.</summary>
    public class ConfirmDialog : Window
    {
        public ConfirmDialog(string name, string publisher, string size, string note)
        {
            Title = "Uninstall " + name;
            Width = 380;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Ui.Panel;
            Foreground = Ui.Text;
            FontFamily = Ui.Font;
            ShowInTaskbar = false;
            Topmost = true;
            SourceInitialized += (s, e) => Ui.Glass(this, false);

            var root = new StackPanel { Margin = new Thickness(20) };
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            head.Children.Add(new TextBlock { Text = "", FontFamily = Ui.Glyphs, FontSize = 22, Foreground = new SolidColorBrush(Color.FromRgb(255, 214, 10)), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(new TextBlock { Text = "Uninstall " + name + "?", FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxWidth = 290, VerticalAlignment = VerticalAlignment.Center });
            root.Children.Add(head);
            root.Children.Add(Row("Publisher", publisher));
            root.Children.Add(Row("Size on disk", size));
            root.Children.Add(new TextBlock { Text = note, Foreground = Ui.Dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 16), FontSize = 12 });

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = Ui.Button("Cancel");
            cancel.IsCancel = true;
            cancel.Click += (s, e) => { DialogResult = false; };
            var ok = Ui.Button("Uninstall", Ui.Danger, Ui.Danger);
            ok.Click += (s, e) => { DialogResult = true; };
            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);
            root.Children.Add(buttons);
            Content = root;
        }

        private static Grid Row(string k, string v)
        {
            var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var a = new TextBlock { Text = k, Foreground = Ui.Dim };
            var b = new TextBlock { Text = v ?? "Unknown" };
            Grid.SetColumn(b, 1);
            g.Children.Add(a);
            g.Children.Add(b);
            return g;
        }
    }

    /// <summary>Small click-through temperature readout shown while a full-screen game is running.</summary>
    public class MiniOverlay : Window
    {
        private readonly TextBlock _text;
        public IntPtr Handle { get; private set; }

        public MiniOverlay()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            _text = new TextBlock { Text = "CPU --   GPU --   RAM --", Foreground = Ui.Text, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12 };
            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(170, 8, 22, 26)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(90, 46, 230, 201)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 4, 10, 4),
                Child = _text
            };
            SourceInitialized += (s, e) =>
            {
                Handle = new WindowInteropHelper(this).Handle;
                int ex = Native.GetWindowLong(Handle, Native.GWL_EXSTYLE);
                Native.SetWindowLong(Handle, Native.GWL_EXSTYLE,
                    ex | Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            };
        }

        public void SetText(string text) => _text.Text = text;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

        /// <summary>Some games push their own window to the very top; put the overlay back above it (without focus).</summary>
        public void KeepOnTop()
        {
            if (Handle != IntPtr.Zero && IsVisible)
                SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 /*NOSIZE|NOMOVE|NOACTIVATE*/);
        }

        public void ShowAt(string corner)
        {
            Show();
            UpdateLayout();
            double w = SystemParameters.PrimaryScreenWidth, h = SystemParameters.PrimaryScreenHeight, m = 12;
            Left = corner.EndsWith("Left") ? m : w - ActualWidth - m;
            Top = corner.StartsWith("Bottom") ? h - ActualHeight - m : m;
        }
    }

    /// <summary>Pick one or more installed apps (desktop and Microsoft Store), with search.</summary>
    public class AppPickerWindow : Window
    {
        public System.Collections.Generic.List<NexusDock.Services.InstalledApp> Picked { get; } = new System.Collections.Generic.List<NexusDock.Services.InstalledApp>();

        public AppPickerWindow(string listName)
        {
            Title = "Add apps to " + listName;
            Width = 420; Height = 560;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Ui.Panel; Foreground = Ui.Text; FontFamily = Ui.Font;
            ShowInTaskbar = false; Topmost = true;
            SourceInitialized += (s, e) => Ui.Glass(this, false);

            var root = new DockPanel { Margin = new Thickness(16) };
            var search = new TextBox { Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(8, 5, 8, 5), Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), Foreground = Ui.Text, BorderBrush = Ui.Line, CaretBrush = Ui.Text };
            var hint = new TextBlock { Text = "Loading your apps…", Foreground = Ui.Dim, Margin = new Thickness(2, 0, 0, 8) };
            var list = new ListBox { SelectionMode = SelectionMode.Multiple, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Ui.Text };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            var cancel = Ui.Button("Cancel"); cancel.IsCancel = true;
            var add = Ui.Button("Add"); add.IsDefault = true; add.IsEnabled = false;
            buttons.Children.Add(cancel); buttons.Children.Add(add);

            DockPanel.SetDock(search, Dock.Top); DockPanel.SetDock(hint, Dock.Top); DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(search); root.Children.Add(hint); root.Children.Add(buttons); root.Children.Add(list);
            Content = root;

            System.Collections.Generic.List<NexusDock.Services.InstalledApp> all = new System.Collections.Generic.List<NexusDock.Services.InstalledApp>();
            void RefreshCount()
            {
                add.IsEnabled = Picked.Count > 0;
                add.Content = Picked.Count == 0 ? "Add" : $"Add ({Picked.Count})";
            }

            bool updating = false;
            void Fill()
            {
                updating = true;
                string q = search.Text.Trim();
                list.Items.Clear();
                foreach (var a in all)
                {
                    if (q.Length > 0 && a.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 3, 2, 3) };
                    row.Children.Add(new Image { Source = a.Icon, Width = 24, Height = 24, Margin = new Thickness(0, 0, 10, 0) });
                    row.Children.Add(new TextBlock { Text = a.Name + (a.IsStoreApp ? "   (Store app)" : ""), VerticalAlignment = VerticalAlignment.Center });
                    var item = new ListBoxItem { Content = row, Tag = a, Foreground = Ui.Text };
                    list.Items.Add(item);
                    item.IsSelected = Picked.Contains(a);
                }
                updating = false;
            }
            search.TextChanged += (s, e) => Fill();
            list.SelectionChanged += (_, e) =>
            {
                if (updating) return;
                foreach (ListBoxItem item in e.RemovedItems)
                    Picked.Remove((NexusDock.Services.InstalledApp)item.Tag);
                foreach (ListBoxItem item in e.AddedItems)
                {
                    var app = (NexusDock.Services.InstalledApp)item.Tag;
                    if (!Picked.Contains(app)) Picked.Add(app);
                }
                RefreshCount();
            };
            void Done()
            {
                if (Picked.Count > 0) DialogResult = true;
            }
            add.Click += (s, e) => Done();
            list.PreviewMouseDoubleClick += (s, e) =>
            {
                if (ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) is ListBoxItem item)
                {
                    e.Handled = true;
                    item.IsSelected = true;
                    Done();
                }
            };
            cancel.Click += (s, e) => DialogResult = false;

            Loaded += async (s, e) =>
            {
                search.Focus();
                try { all = await System.Threading.Tasks.Task.Run(() => NexusDock.Services.AllAppsService.LoadAsync()); }
                catch (Exception ex) { NexusDock.Services.Log.Error("App picker", ex); }
                hint.Text = all.Count + " apps · Click to select · search keeps your picks";
                Fill();
            };
        }
    }

    /// <summary>Asks for a website address (and an optional name) to pin.</summary>
    public class WebsiteDialog : Window
    {
        public string Url { get; private set; }
        public string SiteName { get; private set; }

        public WebsiteDialog()
        {
            Title = "Add a website";
            Width = 380; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Ui.Panel; Foreground = Ui.Text; FontFamily = Ui.Font;
            ShowInTaskbar = false; Topmost = true;
            SourceInitialized += (s, e) => Ui.Glass(this, false);

            TextBox Box() => new TextBox { Margin = new Thickness(0, 4, 0, 12), Padding = new Thickness(8, 5, 8, 5), Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), Foreground = Ui.Text, BorderBrush = Ui.Line, CaretBrush = Ui.Text };
            var root = new StackPanel { Margin = new Thickness(20) };
            root.Children.Add(new TextBlock { Text = "Address", Foreground = Ui.Dim });
            var url = Box(); root.Children.Add(url);
            root.Children.Add(new TextBlock { Text = "Name (optional)", Foreground = Ui.Dim });
            var name = Box(); root.Children.Add(name);
            var error = new TextBlock { Foreground = Ui.Danger, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8) };
            root.Children.Add(error);
            root.Children.Add(new TextBlock { Text = "Opens in your default browser. Tip: you can also drag a link or the address bar onto the dock.", Foreground = Ui.Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = Ui.Button("Cancel"); cancel.IsCancel = true; cancel.Click += (s, e) => DialogResult = false;
            var ok = Ui.Button("Add"); ok.IsDefault = true;
            ok.Click += (s, e) =>
            {
                Url = NexusDock.Services.Targets.NormalizeUrl(url.Text);
                if (Url == null) { error.Text = "That doesn't look like a web address. Try something like claude.ai"; error.Visibility = Visibility.Visible; return; }
                SiteName = string.IsNullOrWhiteSpace(name.Text) ? NexusDock.Services.Targets.WebName(Url) : name.Text.Trim();
                DialogResult = true;
            };
            buttons.Children.Add(cancel); buttons.Children.Add(ok);
            root.Children.Add(buttons);
            Content = root;
            Loaded += (s, e) => url.Focus();
        }
    }

    /// <summary>"A new build is ready" with what's new, then a progress bar while it downloads.</summary>
    public class UpdateWindow : Window
    {
        public event Action Skipped;
        public event Action<string> Downloaded;
        private readonly System.Threading.CancellationTokenSource _cancel = new System.Threading.CancellationTokenSource();

        public UpdateWindow(NexusDock.Services.UpdateInfo info, int current)
        {
            Title = "SpectraDock update";
            Width = 440; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Ui.Panel; Foreground = Ui.Text; FontFamily = Ui.Font;
            ShowInTaskbar = true; Topmost = false;   // opened by you, so it doesn't need to sit over everything
            SourceInitialized += (s, e) => Ui.Glass(this, false);
            Closing += (s, e) => _cancel.Cancel();

            var root = new StackPanel { Margin = new Thickness(20) };
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            head.Children.Add(new TextBlock { Text = "\uE895", FontFamily = Ui.Glyphs, FontSize = 22, Foreground = new SolidColorBrush(Color.FromRgb(46, 230, 201)), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(new TextBlock { Text = (char.IsDigit((info.Version ?? "x")[0]) ? "Version " : "") + info.Version + " is ready", FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            root.Children.Add(head);
            root.Children.Add(new TextBlock { Text = $"You have {NexusDock.Services.Log.BuildLabel.ToLowerInvariant()}. It downloads about {info.ExeSize / 1048576.0:0} MB, swaps itself in and restarts the dock. Your settings stay as they are.", Foreground = Ui.Dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });

            string notes = System.Text.RegularExpressions.Regex.Replace(info.Notes ?? "", "<!--.*?-->", "").Split(new[] { "\n\nDownload" }, StringSplitOptions.None)[0]
                .Replace("## What's new", "").Replace("\r", "").Trim();
            if (notes.Length > 0)
            {
                root.Children.Add(new TextBlock { Text = "What's new", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
                var notesBox = new TextBlock { Text = notes.Replace("- ", "• "), TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
                root.Children.Add(new ScrollViewer { Content = notesBox, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 0, 12) });
            }

            var bar = new ProgressBar { Height = 6, Minimum = 0, Maximum = 1, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 6),
                Foreground = new SolidColorBrush(Color.FromRgb(255, 214, 10)), Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), BorderThickness = new Thickness(0) };
            var status = new TextBlock { Foreground = Ui.Dim, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap };
            root.Children.Add(bar); root.Children.Add(status);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var skip = Ui.Button("Skip this build");
            var later = Ui.Button("Later"); later.IsCancel = true;
            var go = Ui.Button("Update and restart", new SolidColorBrush(Color.FromRgb(46, 230, 201))); go.IsDefault = true;
            skip.Click += (s, e) => { Skipped?.Invoke(); Close(); };
            later.Click += (s, e) => Close();
            go.Click += async (s, e) =>
            {
                go.IsEnabled = skip.IsEnabled = false;
                later.Content = "Cancel";
                bar.Visibility = status.Visibility = Visibility.Visible;
                status.Text = "Downloading…";
                var progress = new Progress<double>(p => { bar.Value = p; status.Text = $"Downloading… {p:P0}"; });
                try
                {
                    string exe = await NexusDock.Services.UpdateService.DownloadAsync(info, progress, _cancel.Token);
                    status.Text = "Installing and restarting…";
                    later.IsEnabled = false;
                    await System.Threading.Tasks.Task.Delay(400);
                    Downloaded?.Invoke(exe);
                    Close();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    NexusDock.Services.Log.Error("Update download", ex);
                    status.Text = "The download failed: " + ex.Message;
                    status.Foreground = Ui.Danger;
                    go.IsEnabled = skip.IsEnabled = true;
                    go.Content = "Try again";
                    later.Content = "Later";
                }
            };
            buttons.Children.Add(skip); buttons.Children.Add(later); buttons.Children.Add(go);
            root.Children.Add(buttons);
            Content = root;
        }
    }
}
