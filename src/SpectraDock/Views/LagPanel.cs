using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SpectraDock.NetworkIntelligence;

namespace SpectraDock.Views;

// "Where your lag comes from": one bar split into home, provider and the trip to the server.
internal sealed class LagPanel : StackPanel
{
    static readonly Color[] Colors = { Color.FromRgb(0x2E,0xE6,0xC9), Color.FromRgb(0xFF,0xB8,0x4D), Color.FromRgb(0x6C,0xA8,0xFF) };
    static readonly string[] Names = { "Home", "Provider", "To the server" };
    readonly TextBlock total = Line(20, true), headline = Line(14, true), advice = Line(12, false);
    readonly Grid bar = new() { Height = 12, Margin = new Thickness(2, 4, 2, 4) };
    readonly StackPanel legend = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 2, 4) };
    readonly ColumnDefinition[] widths = new ColumnDefinition[3];
    readonly TextBlock[] labels = new TextBlock[3];

    static TextBlock Line(double size, bool strong) => new()
    {
        FontSize = size, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, Foreground = Ui.Text,
        Opacity = strong ? 1 : .8, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 2, 2, 3)
    };

    public LagPanel()
    {
        Margin = new Thickness(0, 4, 0, 8);
        for (int i = 0; i < 3; i++)
        {
            var brush = new SolidColorBrush(Colors[i]);
            brush.Freeze();
            bar.ColumnDefinitions.Add(widths[i] = new ColumnDefinition());
            var part = new Border { Background = brush, CornerRadius = new CornerRadius(3), Margin = new Thickness(i == 0 ? 0 : 1, 0, 0, 0) };
            Grid.SetColumn(part, i);
            bar.Children.Add(part);
            legend.Children.Add(new Border { Background = brush, Width = 8, Height = 8, CornerRadius = new CornerRadius(4),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(i == 0 ? 0 : 12, 0, 5, 0) });
            labels[i] = new TextBlock { FontSize = 12, Foreground = Ui.Text, VerticalAlignment = VerticalAlignment.Center };
            legend.Children.Add(labels[i]);
        }
        foreach (UIElement part in new UIElement[] { total, bar, legend, headline, advice }) Children.Add(part);
        Show(null);
    }

    public void Show(LagReport lag)
    {
        var known = lag == null ? Visibility.Collapsed : Visibility.Visible;
        total.Visibility = bar.Visibility = legend.Visibility = known;
        headline.Text = lag?.Headline ?? "Play a match to see where your lag comes from.";
        advice.Text = lag?.Advice ?? "SpectraDock finds the game server by itself and measures the way there.";
        advice.Visibility = advice.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (lag == null) return;
        total.Text = $"{lag.Total:0} ms to the game server";
        var parts = new[] { lag.Home, lag.Provider, lag.Onward };
        for (int i = 0; i < 3; i++)
        {
            widths[i].Width = new GridLength(parts[i], GridUnitType.Star);
            labels[i].Text = $"{Names[i]}  {parts[i]:0} ms";
        }
    }
}
