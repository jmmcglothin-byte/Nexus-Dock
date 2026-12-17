using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using SpectraDock.Controls;
using SpectraDock.Models;
using SpectraDock.NetworkIntelligence;

namespace SpectraDock.Views;

internal static class SniDisplay
{
    internal static readonly string[] Labels = { "Probe health", "Probe latency", "Probe jitter", "Probe loss",
        "Default adapter", "Application profile", "Optimizer", "Adapter suggestions", "Connection state" };

    internal static string[] Indicators(Report r, int mask, string engine)
    {
        var d = r.Dashboard;
        var s = r.Sample;
        var values = new[] {
            d?.Health is int score ? $"ICMP {score}/100" : "ICMP --",
            r.Game is {Received:>0, MeanRttMs: double server} ? $"Game {server:0} ms" : s?.MeanRttMs is double latency ? $"Ping {latency:0} ms" : "Ping --",
            s?.MeanRttVariationMs is double jitter ? $"ICMP J {jitter:0.#} ms" : "ICMP J --",
            s == null ? "ICMP loss --" : $"ICMP loss {s.ProbeLossPercent:0}%",
            d?.Adapter?.Link ?? "Adapter --", r.App=="" ? "No app" : $"{r.App} {d?.Traffic.Profile}",
            engine, $"{d?.Adapter?.Items.Length ?? 0} tips",
            s == null ? "Unknown" : s.Received == 0 ? "No replies" : "Reachable"
        };
        return values.Where((_,i)=>(mask & (1<<i))!=0).ToArray();
    }

    internal static Color StatusColor(Report r, bool busy)
    {
        if (r.Status=="Off") return Colors.Gray;
        if (r.Dashboard?.Health < 45) return Colors.IndianRed;
        if (busy || r.Status.StartsWith("Detecting")) return Colors.DeepSkyBlue;
        if (r.Dashboard?.Adapter?.Items.Length > 0 || r.Dashboard?.Health < 80) return Colors.Orange;
        return r.Dashboard?.Health == null ? Colors.Gray : Colors.MediumSpringGreen;
    }
}

public partial class DockWindow
{
    Popup _sniPopup;
    SettingsWindow _sniWindow;
    Action _refreshSni;
    Color? _iconTint;
    double? _ping;
    long _pingAt;

    void UpdateSni()
    {
        _refreshSni?.Invoke();
        if (!ModSni.IsVisible) return;
        RefreshIndicator();
    }

    void RefreshIndicator()
    {
        var report=NetworkSession.Latest;
        var trial=NetworkSession.Trial;
        string engine = trial?.RecoveryPending==true ? "Recovery pending" :
            trial?.Busy==true ? trial.Status : NetworkSession.Current.Mode==Monitoring.Off ? "Off" :
            NetworkSession.Current.Tune ? NetworkSession.Current.OptimizationMode.ToString() : "Monitoring";
        var labels=SniDisplay.Indicators(report,S.SniIndicators,engine);
        bool vertical=DockLayout.GetOrientation(ModSni)==Orientation.Vertical;
        SniValues.Text = S.SniDisplay=="Metric" ? labels.FirstOrDefault() ?? "" :
            string.Join(vertical ? "\n" : "   ",labels);
        SniValues.MaxWidth=vertical ? 110 : 340;
        SniValues.Visibility=S.SniDisplay=="Icon" || labels.Length==0 ? Visibility.Collapsed : Visibility.Visible;
        ModSni.ToolTip="Network Intelligence\n"+string.Join("\n",labels);
        SniValues.Foreground=VM.PrimaryBrush;
        var state=NetworkSession.Current.Mode==Monitoring.Off ? SniState.Disabled :
            trial?.RollingBack==true ? SniState.Rollback :
            report.Dashboard?.State is SniState.Success or SniState.Rollback ? report.Dashboard.State :
            trial?.Busy==true ? SniState.Optimizing : report.Dashboard?.State ?? SniState.Idle;
        if(VM.TintBrush is SolidColorBrush tint) _iconTint=tint.Color;
        SniMark.Configure(S,state,report.Dashboard?.Recommendations??0,_primary,_accent,
            (ModSni.Foreground as SolidColorBrush)?.Color ?? _accent,_iconTint ?? _primary,SystemParameters.ClientAreaAnimation);
        // Keep the last reading through a missed reply, but not after the match.
        if (report.Game is {Received:>0, MeanRttMs: double ms}) { _ping=ms; _pingAt=Environment.TickCount64; }
        else if (Environment.TickCount64-_pingAt>20000 || state==SniState.Disabled) _ping=null;
        SniMark.ShowPing(_ping,S.SniColors);
        SniLabel.Text=_ping.HasValue ? "PING" : "NET";
        if (!S.SignalRgbEnabled || !S.ZoneEdge || !_srgb.IsStreaming) SniMark.ApplyFrame(null,0);
    }

    void ZoomSni(bool over)
    {
        bool animate=S.AnimateIcons && SystemParameters.ClientAreaAnimation;
        var zoom = new DoubleAnimation(over && animate ? 1.13 : 1,TimeSpan.FromMilliseconds(animate ? 140 : 0));
        SniZoom.BeginAnimation(ScaleTransform.ScaleXProperty,zoom);
        SniZoom.BeginAnimation(ScaleTransform.ScaleYProperty,zoom);
    }

    void OpenSni(bool advanced)
    {
        if (_sniPopup!=null) _sniPopup.IsOpen=false;
        if (_sniWindow==null)
        {
            _sniWindow=new SettingsWindow(this,true,advanced);
            _sniWindow.Closed+=(_,_)=>_sniWindow=null;
            _sniWindow.Show();
        }
        else { _sniWindow.ShowNetwork(advanced); _sniWindow.Activate(); }
    }

    void Sni_Click(object sender, RoutedEventArgs e)
    {
        if (_sniPopup?.IsOpen==true) { _sniPopup.IsOpen=false; return; }
        var popup=_sniPopup=NewPopup(ModSni);
        var panel=CreateSniPanel(()=>NetworkSession.Latest,()=>NetworkSession.Current,
            next=>{NetworkSession.Apply(next); UpdateSni();}, OpenSni, out _refreshSni);
        popup.Child=PopupChrome(new ScrollViewer { MaxHeight=Math.Min(620,SystemParameters.WorkArea.Height*.8),
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto, Content=panel });
        popup.Closed+=(_,_)=>{if (_sniPopup==popup) { _sniPopup=null; _refreshSni=null; }};
        popup.IsOpen=true;
    }

    internal static StackPanel CreateSniPanel(Func<Report> read, Func<Options> options, Action<Options> apply,
        Action<bool> open, out Action refresh)
    {
        var panel=new StackPanel { Width=360, Margin=new Thickness(12) };
        TextBlock Text(string value="",double size=12)
        {
            var t=new TextBlock {Text=value,FontSize=size,TextWrapping=TextWrapping.Wrap,
                Foreground=Ui.Text, Margin=new Thickness(2,3,2,4)};
            panel.Children.Add(t); return t;
        }
        Text("Network Intelligence",18).FontWeight=FontWeights.SemiBold;
        var lag=new LagPanel();
        panel.Children.Add(lag);
        var profile=Text();
        var metrics=Text("",14);
        var graph=new System.Windows.Shapes.Polyline { Stroke=Brushes.Turquoise,StrokeThickness=2,
            Height=42, Stretch=Stretch.Fill,Margin=new Thickness(4,6,4,6) };
        panel.Children.Add(graph);
        var detail=Text();
        var modes=new WrapPanel(); panel.Children.Add(modes);
        var toggles=new WrapPanel(); panel.Children.Add(toggles);
        var error=Text(); error.Visibility=Visibility.Collapsed;
        var log=Text();
        var last=Text();
        var nav=new WrapPanel(); panel.Children.Add(nav);
        Action sync=null;
        Button Add(WrapPanel target,string label,Action click)
        {
            var button=Ui.Button(label);
            button.Click+=(_,_)=>{
                try { error.Visibility=Visibility.Collapsed; click(); sync?.Invoke(); }
                catch(Exception ex) { error.Text=ex.Message; error.Visibility=Visibility.Visible; }
            };
            target.Children.Add(button); return button;
        }
        foreach(var mode in Enum.GetValues<Monitoring>())
            Add(modes,mode==Monitoring.AlwaysOn ? "Always On" : mode.ToString(),()=>apply(options() with { Mode=mode })).Tag=mode;
        var auto=Add(toggles,"Auto-Tune",()=>apply(options() with { Tune=!options().Tune }));
        var overlay=Add(toggles,"Overlay",()=>apply(options() with { Overlay=!options().Overlay }));
        Add(nav,"Full dashboard",()=>open(false));
        Add(nav,"SNI settings",()=>open(true));
        refresh=sync=()=>{
            var o=options(); var r=read(); var d=r.Dashboard;
            var review=d?.Adapter;
            lag.Show(r.Lag);
            profile.Text=$"{r.Status}   {r.App}   {d?.Traffic.Profile}\n{review?.Link ?? "Adapter unavailable"}";
            metrics.Text=$"ICMP {d?.Health?.ToString() ?? "--"}/100   {NetworkSession.Format(r.Sample)}";
            metrics.Foreground=new SolidColorBrush(SniDisplay.StatusColor(r,NetworkSession.Trial?.Busy==true));
            graph.Visibility=d?.Trend.Length>1 ? Visibility.Visible : Visibility.Collapsed;
            if(graph.IsVisible || graph.Visibility==Visibility.Visible)
                graph.Points=new PointCollection(d.Trend.Select((x,i)=>new Point(i*10,-x)));
            detail.Text=string.Join("\n",new[]{d?.Decision,review?.Summary,NetworkSession.Trial?.Status}
                .Where(x=>!string.IsNullOrWhiteSpace(x) && x!="No active trial"));
            detail.Visibility=detail.Text.Length==0 ? Visibility.Collapsed : Visibility.Visible;
            foreach(Button b in modes.Children) b.BorderBrush=(Monitoring)b.Tag==o.Mode ? Brushes.Turquoise : Ui.Line;
            auto.Content=o.Tune ? "Auto-Tune on" : "Auto-Tune off";
            overlay.Content=o.Overlay ? "Overlay on" : "Overlay off";
            auto.IsEnabled=overlay.IsEnabled=o.Mode!=Monitoring.Off;
            auto.ToolTip=overlay.ToolTip=o.Mode==Monitoring.Off ? "Select Auto or Always On first." : null;
            ToolTipService.SetShowOnDisabled(auto,true); ToolTipService.SetShowOnDisabled(overlay,true);
            log.Text="Recent activity\n"+string.Join("\n",(d?.Events ?? "No activity").Split('\n').Take(3));
            last.Text="Last session\n"+(d?.LastReport ?? NetworkSession.LastReport ?? "No completed sessions");
        };
        refresh();
        return panel;
    }
}
