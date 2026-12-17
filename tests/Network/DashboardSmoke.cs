using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NexusDock.NetworkIntelligence;

namespace NexusDock.Views;

internal static partial class NetworkSession
{
    internal static void Fixture()
    {
        Current = new Options(Monitoring.Auto, Learn:true);
        Trial = new PolicyTrial(AppContext.BaseDirectory);
    }
}

public partial class SettingsWindow
{
    Options selectedOptions;
    internal SettingsWindow(bool advanced, Func<Report> read)
    {
        advancedNetwork = advanced;
        PageNetwork(read,new RunningApplication[] { new("Example.exe",1,1,1),new("Browser.exe",5,10,2),
            new("Music.exe",1,1,0), new("Editor.exe",1,0,0) }, next => selectedOptions = next);
    }

    internal void Verify(int width, string name)
    {
        _refreshNetwork();
        var list = _root.Children.OfType<ListBox>().Single();
        var choose = _root.Children.OfType<WrapPanel>().SelectMany(x => x.Children.OfType<Button>())
            .Single(x => x.Content?.ToString()=="Set priority application");
        if (list.Items.Count!=4 || choose.IsEnabled) throw new Exception("Application picker initial state");
        list.SelectedIndex=0;
        if (!choose.IsEnabled || (string)list.SelectedValue!="Example.exe") throw new Exception("Application selection failed");
        choose.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (selectedOptions?.Application!="Example.exe" || selectedOptions.Mode==Monitoring.Off ||
            selectedOptions.AuthorizedApp!="") throw new Exception("Priority button failed");
        list.SelectedIndex=-1;
        var border = new Border { Child = _root, Background = new SolidColorBrush(Color.FromRgb(12,21,30)) };
        System.Windows.Documents.TextElement.SetForeground(border, Ui.Text);
        System.Windows.Documents.TextElement.SetFontFamily(border, Ui.Font);
        System.Windows.Documents.TextElement.SetFontSize(border, 13);
        border.Measure(new Size(width, double.PositiveInfinity));
        var size = new Size(width, Math.Ceiling(border.DesiredSize.Height));
        border.Arrange(new Rect(size));
        border.UpdateLayout();
        var labels = _root.Children.OfType<TextBlock>().Select(b => b.Text).ToArray();
        if (!_root.Children.OfType<Button>().Any(b => b.Content?.ToString()=="Auto-Tune Network") ||
            labels.Contains("Optional administrator helper") != advancedNetwork ||
            _root.Children.OfType<Button>().Any(b => b.Content?.ToString()=="Enable for this session") != advancedNetwork ||
            !labels.Contains("Network health") || labels.Contains("Optimization") != advancedNetwork ||
            labels.Contains("Dual-WAN comparison") != advancedNetwork ||
            _root.Children.OfType<Button>().Any(b => b.Content?.ToString()=="Stop monitoring and roll back" &&
                b.Visibility==Visibility.Visible) != (name!="off") ||
            _root.Children.OfType<Button>().Any(b => b.Content?.ToString()?.StartsWith("Approve ")==true &&
                b.Visibility==Visibility.Visible) != (name is "approval" or "advanced"))
            throw new Exception("Dashboard controls missing");
        var bitmap = new RenderTargetBitmap(width,(int)size.Height,96,96,PixelFormats.Pbgra32);
        bitmap.Render(border);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(AppContext.BaseDirectory, name + ".png"));
        png.Save(stream);
        border.Child = null;
    }
}

internal static class DashboardSmoke
{
    [STAThread]
    public static int Main()
    {
        var app = new App();
        try
        {
            app.InitializeComponent();
            var empty = new SettingsWindow(false, () => new Report("", "Off"));
            empty.Verify(480,"off");
            NetworkSession.Fixture();
            var traffic = new Activity("Example.exe",100,"Mixed TCP / UDP","TCP 1 established   UDP 1 bound\nApp UDP   34 sent   27 received   11720 B", "", "connection",42,1,1);
            var snapshot = new Dashboard(traffic,"Adapter audit complete","12:00   Application detected","Completed previous session",
                "Collecting TCP baseline 2/3",null,89,new double[]{31,49,30,43,39,31,27,28,32,35,41,35},"");
            var report = new Report(traffic.App,"Monitoring",new NetworkProbe.Sample(DateTimeOffset.Now,"1.1.1.1",5,5,35,4),"No loss observed.",snapshot);
            var live = new SettingsWindow(false, () => report);
            live.Verify(640,"live");
            report = report with { Dashboard = snapshot with {ApprovalKey="request",Trend=new double[]{1,1,1}} };
            live.Verify(480,"approval");
            var advanced = new SettingsWindow(true, () => report);
            advanced.Verify(510,"advanced");
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"dashboard.txt"),"PASS off, live, approval, advanced");
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"dashboard.txt"),ex.ToString());
            return 1;
        }
    }
}
