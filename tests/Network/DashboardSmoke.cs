using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SpectraDock.NetworkIntelligence;
using SpectraDock.Models;
using SpectraDock.Controls;
using SpectraDock.Services;

namespace SpectraDock.Views;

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
            !labels.Contains("Automatic endpoint intelligence") ||
            labels.Contains("Optional administrator helper") != (NetworkSession.Trial!=null) ||
            _root.Children.OfType<Button>().Any(b => b.Content?.ToString()=="Enable automatic endpoint discovery") != (!advancedNetwork && NetworkSession.Trial!=null) ||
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

public partial class DockWindow
{
    internal DockWindow()
    {
        S = new Settings();
        InitializeComponent();
        InitModules();
    }
    internal void CaptureSni()
    {
        DataContext=VM;
        ShowActivated=false;
        ShowInTaskbar=false;
        Left=SystemParameters.VirtualScreenLeft-1600;
        Top=0;
        S.Tint=.85;
        S.NeonMode="Solid";
        foreach(var id in new[]{ModuleIds.Downloads,ModuleIds.Sni,ModuleIds.Tools,ModuleIds.Start})
            MainStack.Children.Add(_frames[id]);
        UpdateSeparators();
        ApplyTint();
        Show();
        ApplyColors();
        RefreshIndicator();
        IconSmoke.Pump(250);
        var initial=SniMark.StrokeColor;
        var original=S.PrimaryColor;
        S.PrimaryColor=S.AccentColor;
        ApplyColors();
        if(SniMark.StrokeColor==initial) throw new Exception("Live dock theme change failed");
        S.PrimaryColor=original;
        ApplyColors();
        VM.LanBrush=VM.PrimaryBrush;
        IconSmoke.Pump(200);
        Root.UpdateLayout();
        if(SniMark.StrokeColor!=initial || ModSni.ActualWidth!=ExplorerButton.ActualWidth ||
            ModSni.ActualHeight!=ExplorerButton.ActualHeight) throw new Exception("Module style or alignment mismatch");
        var shot=new RenderTargetBitmap((int)Math.Ceiling(Root.ActualWidth*3),(int)Math.Ceiling(Root.ActualHeight*3),288,288,PixelFormats.Pbgra32);
        shot.Render(Root);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(shot));
        using(var file=File.Create(Path.Combine(AppContext.BaseDirectory,"dock.png"))) png.Save(file);
        Close();
    }

    internal void CheckModule()
    {
        var frame = _frames[ModuleIds.Sni];
        foreach (var orientation in new[]{Orientation.Horizontal, Orientation.Vertical})
        foreach (var scale in new[]{.7,1.0,1.5})
        foreach (var display in new[]{"Icon","Metric","Expanded"})
        {
            DockLayout.SetOrientation(frame,orientation);
            frame.LayoutTransform = new ScaleTransform(scale,scale);
            S.SniDisplay=display;
            S.SniIndicators=511;
            RefreshIndicator();
            frame.Measure(new Size(1000,1000));
            frame.Arrange(new Rect(frame.DesiredSize));
            if(frame.DesiredSize.Width<10 || frame.DesiredSize.Height<10 ||
                (SniValues.Visibility==Visibility.Visible)!=(display!="Icon"))
                throw new Exception("Module measure failed");
        }
        foreach(var size in new[]{32,64})
        foreach(bool hover in new[]{true,false})
        {
            S.IconSize=size;
            S.AnimateIcons=hover;
            RefreshIndicator();
            if(SniMark.Width!=18 || ModSni.MinWidth!=DownloadsButton.Width) throw new Exception("SNI size");
            ZoomSni(true);
            IconSmoke.Pump(210);
            if(Math.Abs(SniZoom.ScaleX-(hover && SystemParameters.ClientAreaAnimation ? 1.13 : 1))>.01)
                throw new Exception("SNI hover");
            ZoomSni(false);
            IconSmoke.Pump(200);
            if(Math.Abs(SniZoom.ScaleY-1)>.01) throw new Exception("SNI hover reset");
        }
        S.Panels.Add(new PanelLayout{IsMain=true,Modules=new(){"tools"}});
        S.HiddenModules.Add(ModuleIds.Sni);
        SettingsStore.NormalizeLayout(S);
        if(S.Panels.Any(p=>p.Modules.Contains(ModuleIds.Sni))) throw new Exception("Hidden module restored");
        S.HiddenModules.Remove(ModuleIds.Sni);
        S.Panels.Add(new PanelLayout{Modules=new(){ModuleIds.Sni},Vertical=true,Scale=1.5});
        SettingsStore.NormalizeLayout(S);
        if(S.Panels.Last().Modules.Single()!=ModuleIds.Sni) throw new Exception("Floating placement lost");
    }
}

internal static class DashboardSmoke
{
    [STAThread]
    public static int Main()
    {
        var app = new FixtureApplication();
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
            var dock = new DockWindow();
            dock.CheckModule();
            var preview=new DockWindow();
            preview.CaptureSni();
            IconSmoke.Run();
            var standalone=new SettingsWindow(dock,true,true);
            standalone.ShowNetwork(false);
            standalone.ShowNetwork(true);
            standalone.Close();
            var opts = new Options(Monitoring.Auto);
            bool? opened = null;
            var flyout = DockWindow.CreateSniPanel(()=>report,()=>opts,o=>opts=o,b=>opened=b,out var refresh);
            var buttons=flyout.Children.OfType<WrapPanel>().SelectMany(x=>x.Children.OfType<Button>()).ToArray();
            void Click(string name)=>buttons.Single(b=>b.Content.ToString()==name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click("Always On"); Click("Overlay off"); Click("Auto-Tune on"); Click("SNI settings");
            if (opts.Mode!=Monitoring.AlwaysOn || !opts.Overlay || opts.Tune || opened!=true) throw new Exception("Flyout sync");
            Click("Off");
            if(buttons.Single(b=>b.Content.ToString()=="Overlay on").IsEnabled) throw new Exception("Off dependency");
            Click("Auto"); Click("Auto-Tune off"); Click("Full dashboard");
            if(opened!=false || opts.Mode!=Monitoring.Auto) throw new Exception("Full SNI navigation");
            var card = new Border {Background=new SolidColorBrush(Color.FromRgb(16,34,38)),Child=flyout};
            card.Measure(new Size(400,1000)); card.Arrange(new Rect(card.DesiredSize)); card.UpdateLayout();
            var image = new RenderTargetBitmap((int)Math.Ceiling(card.ActualWidth),(int)Math.Ceiling(card.ActualHeight),96,96,PixelFormats.Pbgra32);
            image.Render(card);
            var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(image));
            using(var file=File.Create(Path.Combine(AppContext.BaseDirectory,"flyout.png"))) png.Save(file);
            report = report with { Dashboard = snapshot with {ApprovalKey="request",Trend=new double[]{1,1,1}} };
            live.Verify(480,"approval");
            var advanced = new SettingsWindow(true, () => report);
            advanced.Verify(510,"advanced");
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"dashboard.txt"),"PASS off, live, approval, advanced, 18 SNI layouts, hide, float, flyout sync, navigation, standalone SNI settings");
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"dashboard.txt"),ex.ToString());
            return 1;
        }
    }
}
