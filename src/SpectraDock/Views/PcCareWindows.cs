using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using SpectraDock.Services;

namespace SpectraDock.Views
{
    /// <summary>Shared look for the PC care windows.</summary>
    public abstract class CareWindow : Window
    {
        protected readonly StackPanel Body = new StackPanel { Margin = new Thickness(20, 14, 20, 20) };

        protected CareWindow(string title, double width = 460, double height = 560)
        {
            Title = title;
            Width = width;
            Height = height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Ui.Panel;
            Foreground = Ui.Text;
            FontFamily = Ui.Font;
            FontSize = 13;
            Content = new ScrollViewer { Content = Body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            SourceInitialized += (s, e) => Ui.Glass(this, false);
        }

        protected TextBlock Heading(string text)
        {
            var t = new TextBlock { Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4), TextWrapping = TextWrapping.Wrap };
            Body.Children.Add(t);
            return t;
        }

        protected TextBlock Note(string text)
        {
            var t = new TextBlock { Text = text, Foreground = Ui.Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 10) };
            Body.Children.Add(t);
            return t;
        }

        protected static Border Card(UIElement content) => new Border
        {
            BorderBrush = Ui.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 4, 0, 4),
            Background = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)), Child = content
        };

        protected static Grid Row(UIElement left, UIElement right)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(left);
            Grid.SetColumn(right, 1);
            g.Children.Add(right);
            return g;
        }
    }

    // =====================================================================

    public class JunkWindow : CareWindow
    {
        private List<JunkCategory> _cats = new List<JunkCategory>();
        private readonly StackPanel _list = new StackPanel();
        private readonly TextBlock _summary;
        private readonly Button _clean;

        public JunkWindow() : base("Clean junk files")
        {
            Heading("Clean junk files");
            Note("Only files that are safe to delete are listed. Nothing in the registry is touched, and files apps are using right now are skipped.");
            Body.Children.Add(_list);
            _summary = Note("Scanning…");
            _clean = Ui.Button("Clean selected", new SolidColorBrush(Color.FromRgb(46, 230, 201)), new SolidColorBrush(Color.FromRgb(46, 230, 201)));
            _clean.HorizontalAlignment = HorizontalAlignment.Left;
            _clean.IsEnabled = false;
            _clean.Click += async (s, e) => await CleanAsync();
            var disk = Ui.Button("Open Windows Disk Cleanup");
            disk.HorizontalAlignment = HorizontalAlignment.Left;
            disk.Click += (s, e) => WindowsRepair.OpenDiskCleanup();
            var buttons = new WrapPanel();
            buttons.Children.Add(_clean);
            buttons.Children.Add(disk);
            Body.Children.Add(buttons);
            Loaded += async (s, e) => await ScanAsync();
        }

        private async Task ScanAsync()
        {
            _summary.Text = "Scanning…";
            _clean.IsEnabled = false;
            _cats = await Task.Run(() => JunkCleaner.Scan());
            _list.Children.Clear();
            foreach (var c in _cats)
            {
                var cat = c;
                cat.Selected = cat.Bytes > 0;
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = cat.Name, FontWeight = FontWeights.SemiBold });
                text.Children.Add(new TextBlock { Text = cat.Description, Foreground = Ui.Dim, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 10, 0) });
                var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                right.Children.Add(new TextBlock { Text = WindowsRepair.FormatBytes(cat.Bytes), Foreground = Ui.Dim, Width = 70, TextAlignment = TextAlignment.Right, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
                right.Children.Add(Ui.Switch(cat.Selected, v => { cat.Selected = v; UpdateSummary(); }));
                _list.Children.Add(Card(Row(text, right)));
            }
            UpdateSummary();
        }

        private void UpdateSummary()
        {
            long total = _cats.Where(c => c.Selected).Sum(c => c.Bytes);
            _summary.Text = total > 0 ? $"{WindowsRepair.FormatBytes(total)} can be freed." : "Nothing selected to clean.";
            _clean.IsEnabled = total > 0;
        }

        private async Task CleanAsync()
        {
            _clean.IsEnabled = false;
            _summary.Text = "Cleaning…";
            long freed = await Task.Run(() => JunkCleaner.Clean(_cats));
            await ScanAsync();
            _summary.Text = $"Freed {WindowsRepair.FormatBytes(freed)}. " + _summary.Text;
        }
    }

    // =====================================================================

    public class StartupAppsWindow : CareWindow
    {
        private readonly StackPanel _list = new StackPanel();

        public StartupAppsWindow() : base("Startup apps", 480, 600)
        {
            Heading("Startup apps");
            Note("Apps that launch when you sign in. Turning one off doesn't uninstall it; you can switch it back on anytime. " +
                 "This is the same switch Task Manager uses. Apps for all users ask for admin approval.");
            Body.Children.Add(_list);
            Loaded += async (s, e) => await LoadAsync();
        }

        private async Task LoadAsync()
        {
            _list.Children.Clear();
            _list.Children.Add(new TextBlock { Text = "Loading…", Foreground = Ui.Dim });
            var items = await Task.Run(() => StartupManager.List());
            _list.Children.Clear();
            if (items.Count == 0) { _list.Children.Add(new TextBlock { Text = "No startup apps found.", Foreground = Ui.Dim }); return; }
            foreach (var it in items)
            {
                var item = it;
                var left = new StackPanel { Orientation = Orientation.Horizontal };
                left.Children.Add(new Image { Width = 24, Height = 24, Margin = new Thickness(0, 0, 10, 0), Source = SafeIcon(item.ExePath), VerticalAlignment = VerticalAlignment.Center });
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 290 });
                text.Children.Add(new TextBlock { Text = item.Source, Foreground = Ui.Dim, FontSize = 11.5 });
                left.Children.Add(text);
                left.ToolTip = item.Command;
                FrameworkElement sw = null;
                sw = Ui.Switch(item.Enabled, v =>
                {
                    bool ok = StartupManager.SetEnabled(item, v);
                    if (!ok)
                    {
                        MessageBox.Show(this, "Windows didn't allow that change (admin approval was needed or declined).", "SpectraDock");
                        _ = LoadAsync();
                    }
                });
                _list.Children.Add(Card(Row(left, sw)));
            }
        }

        private static ImageSource SafeIcon(string path)
        {
            try { return string.IsNullOrEmpty(path) || !System.IO.File.Exists(path) ? null : AppCatalog.GetIcon(path); }
            catch { return null; }
        }
    }

    // =====================================================================

    public class LeftoversWindow : CareWindow
    {
        public LeftoversWindow(string appName, List<Leftover> leftovers) : base("Leftover files", 520, 460)
        {
            Heading($"{appName} left some folders behind");
            Note("These folders match the app's name. Untick anything you want to keep. Folders you remove go to the Recycle Bin, so you can restore them.");
            foreach (var l in leftovers)
            {
                var item = l;
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = System.IO.Path.GetFileName(item.Path), FontWeight = FontWeights.SemiBold });
                text.Children.Add(new TextBlock { Text = item.Path, Foreground = Ui.Dim, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 340, ToolTip = item.Path });
                var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                right.Children.Add(new TextBlock { Text = WindowsRepair.FormatBytes(item.Bytes), Foreground = Ui.Dim, Width = 70, TextAlignment = TextAlignment.Right, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
                right.Children.Add(Ui.Switch(true, v => item.Selected = v));
                Body.Children.Add(Card(Row(text, right)));
            }

            var status = Note("");
            var remove = Ui.Button("Move selected to Recycle Bin", Ui.Danger, Ui.Danger);
            var keep = Ui.Button("Keep everything");
            keep.Click += (s, e) => Close();
            remove.Click += async (s, e) =>
            {
                var chosen = leftovers.Where(x => x.Selected).Select(x => x.Path).ToList();
                if (chosen.Count == 0) { Close(); return; }
                remove.IsEnabled = false;
                status.Text = "Removing…";
                var needAdmin = await Task.Run(() => LeftoverFinder.Recycle(chosen));
                if (needAdmin.Count > 0 && !LeftoverFinder.RecycleElevated(needAdmin))
                {
                    status.Text = $"{needAdmin.Count} folder(s) need admin approval and weren't removed.";
                    remove.IsEnabled = true;
                    return;
                }
                Close();
            };
            var buttons = new WrapPanel();
            buttons.Children.Add(remove);
            buttons.Children.Add(keep);
            Body.Children.Add(buttons);
        }
    }
}
