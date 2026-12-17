using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SpectraDock.Controls
{
    /// <summary>
    /// Orientation that flows down to every module inside a panel, so the same module lays itself out
    /// horizontally in one panel and vertically in another.
    /// </summary>
    public static class DockLayout
    {
        public static readonly DependencyProperty OrientationProperty = DependencyProperty.RegisterAttached(
            "Orientation", typeof(Orientation), typeof(DockLayout),
            new FrameworkPropertyMetadata(Orientation.Horizontal, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure));

        public static Orientation GetOrientation(DependencyObject d) => (Orientation)d.GetValue(OrientationProperty);
        public static void SetOrientation(DependencyObject d, Orientation v) => d.SetValue(OrientationProperty, v);
    }

    /// <summary>Visible only when the inherited orientation is horizontal (e.g. the song title).</summary>
    public class HorizontalVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is Orientation o && o == Orientation.Horizontal ? Visibility.Visible : Visibility.Collapsed;
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    /// <summary>Wraps one module in a panel: a separator before it, and the edit-mode outline and grip.</summary>
    public class ModuleFrame : Grid
    {
        public string ModuleId { get; }
        public FrameworkElement Module { get; }
        public Border Overlay { get; }
        private readonly Rectangle _sep;
        private readonly StackPanel _row;

        public ModuleFrame(string id, string title, FrameworkElement module)
        {
            ModuleId = id;
            Module = module;
            _row = new StackPanel();
            _row.SetBinding(StackPanel.OrientationProperty, new Binding { Path = new PropertyPath(DockLayout.OrientationProperty), RelativeSource = RelativeSource.Self });
            _sep = new Rectangle { Fill = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)), Margin = new Thickness(8) };
            _row.Children.Add(_sep);
            _row.Children.Add(module);
            Children.Add(_row);

            var label = new TextBlock
            {
                Text = title, FontSize = 10, Foreground = Brushes.Black, Padding = new Thickness(5, 1, 5, 1),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
            };
            Overlay = new Border
            {
                BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(8), Margin = new Thickness(2),
                Background = new SolidColorBrush(Color.FromArgb(0x30, 255, 214, 10)), Cursor = System.Windows.Input.Cursors.SizeAll,
                Visibility = Visibility.Collapsed,
                Child = new Border { Background = new SolidColorBrush(Color.FromRgb(255, 214, 10)), CornerRadius = new CornerRadius(6, 0, 6, 0),
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Child = label },
                ToolTip = "Drag to move · drop on the desktop to detach · right-click to hide"
            };
            Overlay.BorderBrush = new SolidColorBrush(Color.FromRgb(255, 214, 10));
            Children.Add(Overlay);

            // The frame disappears with its module (e.g. Media when nothing is playing).
            SetBinding(VisibilityProperty, new Binding(nameof(Visibility)) { Source = module });
        }

        public bool ShowSeparator
        {
            set => _sep.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }

        public void SetSeparatorSize(Orientation o)
        {
            _sep.Width = o == Orientation.Horizontal ? 1 : 28;
            _sep.Height = o == Orientation.Horizontal ? 28 : 1;
        }

        public bool EditMode
        {
            set
            {
                Overlay.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
                Module.IsHitTestVisible = !value;
                // While editing, show every module (even an empty Media) so it can be grabbed.
                if (value) Visibility = Visibility.Visible;
                else SetBinding(VisibilityProperty, new Binding(nameof(Visibility)) { Source = Module });
                MinWidth = value ? 44 : 0;
                MinHeight = value ? 36 : 0;
            }
        }
    }
}
