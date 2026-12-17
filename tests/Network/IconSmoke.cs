using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SpectraDock.Controls;
using SpectraDock.Models;
using SpectraDock.NetworkIntelligence;
using SpectraDock.Services;

namespace SpectraDock.Views;

internal sealed class FixtureApplication : App
{
    // Pump WPF clocks without starting the production dock or touching user settings.
    protected override void OnStartup(StartupEventArgs e) { }
    protected override void OnExit(ExitEventArgs e) { }
}

internal static class IconSmoke
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool QueryProcessCycleTime(IntPtr process,out ulong cycles);
    static readonly string FileName=Path.Combine(AppContext.BaseDirectory,"icon.txt");
    static void Log(string text)=>File.AppendAllText(FileName,text+Environment.NewLine);
    static void Assert(bool ok,string label) { if(!ok) throw new Exception(label); }

    internal static void Pump(int ms)
    {
        var frame=new DispatcherFrame();
        var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(ms)};
        timer.Tick+=(_,_)=>{timer.Stop(); frame.Continue=false;};
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    static void Measure(string mode, SniIcon icon)
    {
        Pump(350);
        using var process=Process.GetCurrentProcess();
        PerformanceCounter[] gpu=Array.Empty<PerformanceCounter>();
        try
        {
            gpu=new PerformanceCounterCategory("GPU Engine").GetInstanceNames()
                .Where(n=>n.StartsWith($"pid_{process.Id}_") && n.Contains("engtype_3D"))
                .Select(n=>new PerformanceCounter("GPU Engine","Utilization Percentage",n,true)).ToArray();
            foreach(var engine in gpu) engine.NextValue();
        }
        catch(Exception e) {Log(e.Message);}
        GC.Collect();
        GC.WaitForPendingFinalizers();
        long heap=GC.GetTotalMemory(true);
        QueryProcessCycleTime(process.Handle,out ulong cyclesBefore);
        var start=process.TotalProcessorTime;
        var clock=Stopwatch.StartNew();
        double angle=icon.Phase;
        Pump(3200);
        var elapsed=clock.Elapsed.TotalMilliseconds;
        process.Refresh();
        double cpu=(process.TotalProcessorTime-start).TotalMilliseconds/elapsed*100;
        QueryProcessCycleTime(process.Handle,out ulong cyclesAfter);
        long privateKb=process.PrivateMemorySize64/1024;
        string utilization="unavailable";
        try {if(gpu.Length>0) utilization=gpu.Sum(engine=>engine.NextValue()).ToString("0.000")+"%"; }
        catch(Exception e) { Log(e.Message); }
        foreach(var engine in gpu) engine.Dispose();
        Log($"{mode} CPU single-core {cpu:F2}% {(cyclesAfter-cyclesBefore)/elapsed/1000:F2}M cycles/s GPU 3D {utilization} private KiB {privateKb} managed KiB {heap/1024} phase ms {angle:F1} -> {icon.Phase:F1}");
    }

    internal static void Run()
    {
        File.WriteAllText(FileName,"");
        Log($"WPF tier {RenderCapability.Tier>>16}, game running {NetworkProbe.IsApplicationRunning("PredecessorClient-Win64-Shipping")}");
        var s=new Settings { SniAnimate=true,SignalRgbEnabled=true,SniBadge=true };
        var icon=new SniIcon {Width=42,Height=42};
        var host=new Window { Left=SystemParameters.VirtualScreenLeft-200, Top=0, ShowActivated=false,
            ShowInTaskbar=false,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,Width=48,Height=48,Content=icon };
        host.Show();
        Pump(100);
        void State(SniState state,bool motion=true)=>icon.Configure(s,state,3,Colors.Coral,Colors.Gold,Colors.White,Colors.Black,motion);
        foreach(var state in Enum.GetValues<SniState>())
        {
            State(state);
            Pump(80);
            Assert(icon.State==state && icon.Animated==(state!=SniState.Disabled),"animation "+state);
        }
        s.SniIntelligent=false;
        State(SniState.Optimizing);
        Assert(icon.State==SniState.Idle,"state animation opt-out");
        s.SniIntelligent=true;
        s.SniColors=false;
        State(SniState.Degraded);
        Assert(icon.State==SniState.Monitoring,"health feedback opt-out");
        s.SniColors=true;
        State(SniState.Monitoring,false);
        Assert(!icon.Animated && icon.BadgeVisible,"reduced motion or badge");
        s.SniBadge=false;
        State(SniState.Monitoring);
        Assert(!icon.BadgeVisible,"badge off");
        var frame=Enumerable.Range(0,48).Select(i=>Color.FromRgb((byte)i,(byte)(100+i),180)).ToArray();
        icon.ApplyFrame(frame,48);
        Assert(icon.LightColor==frame[0],"inherited edge light");
        var stroke=icon.StrokeColor;
        Array.Reverse(frame);
        icon.ApplyFrame(frame,48);
        Assert(icon.LightColor==frame[0] && icon.StrokeColor!=stroke,"dynamic edge");
        icon.ApplyFrame(null,0);
        Assert(icon.LightColor==Colors.Coral,"theme fallback");
        icon.ApplyFrame(frame,26);
        Assert(icon.LightColor==frame[0],"reconnect");
        s.ZoneEdge=false;
        State(SniState.Monitoring);
        icon.ApplyFrame(frame,48);
        Assert(icon.LightColor==Colors.Coral,"global lighting preference");
        s.ZoneEdge=true;
        s.SignalRgbEnabled=false;
        icon.Configure(s,SniState.Monitoring,0,Colors.Olive,Colors.Silver,Colors.White,Colors.Black,true);
        Assert(icon.LightColor==Colors.Olive,"theme change");
        Pump(620);
        Assert(icon.NodeOpacity(0)>icon.NodeOpacity(4),$"sequential pulse {icon.Phase} {icon.NodeOpacity(0)}/{icon.NodeOpacity(4)}");
        host.Hide();
        // Pause is asynchronous. Start the drift measurement only after WPF acknowledges it.
        for(int i=0;i<40 && !icon.Paused;i++) Pump(50);
        Assert(icon.Paused,"pause not acknowledged");
        // Hiding the only HWND throttles composition. Wait for a stable clock
        // across two samples, then verify it stays frozen for a further 600 ms.
        double frozen=icon.Phase;
        for(int i=0;i<6;i++)
        {
            Pump(300);
            double current=icon.Phase;
            if(Math.Abs(current-frozen)<1) break;
            frozen=current;
        }
        var opacity=icon.NodeOpacity(1);
        Pump(600);
        // Pausing is dispatched at a composition tick. Bound drift to a single 24 Hz frame.
        Assert(icon.Paused && !icon.IsVisible && Math.Abs(frozen-icon.Phase)<1000d/24 &&
            Math.Abs(opacity-icon.NodeOpacity(1))<.03,$"hidden pause {icon.IsVisible}, {icon.Paused}, {frozen} -> {icon.Phase}");
        host.Show();
        Pump(650);
        Log($"resume visible {icon.IsVisible} paused {icon.Paused} phase {frozen} -> {icon.Phase}");
        Assert(!icon.Paused && Math.Abs(frozen-icon.Phase)>1,$"resume {icon.IsVisible} {icon.Paused} {frozen} -> {icon.Phase}");
        var live=Environment.GetEnvironmentVariable("SNI_LIVE_RGB");
        if(!string.IsNullOrEmpty(live))
        {
            s.SignalRgbEnabled=true;
            State(SniState.Monitoring);
            using var receiver=new SignalRgbService();
            var colors=new Color[SignalRgbService.MaxLeds];
            var packet=Convert.FromHexString(live.Replace(":",""));
            for(int pass=0;pass<2;pass++)
            {
                receiver.AcceptFrame(packet);
                receiver.CopyFrameTo(colors);
                icon.ApplyFrame(colors,receiver.EdgeLeds);
                Assert(receiver.IsStreaming && icon.LightColor==colors[0],"live RGB");
                receiver.AcceptFrame(new byte[]{78,88,68,1,0});
                Assert(!receiver.IsStreaming,"stop frame");
                icon.ApplyFrame(null,0);
                Assert(icon.LightColor==Colors.Coral,"stop fallback");
            }
            Log($"PASS live SignalRGB frame replay, protocol {receiver.Protocol}, edge channels {receiver.EdgeLeds}, stop and reconnect");
            s.SignalRgbEnabled=false;
        }
        icon.Configure(s,SniState.Monitoring,0,DockWindow.ParseColor(s.PrimaryColor,Colors.White),DockWindow.ParseColor(s.AccentColor,Colors.White),Colors.White,Colors.Black,true);
        icon.Width=icon.Height=48;
        Pump(200);
        var image=new RenderTargetBitmap(240,240,480,480,PixelFormats.Pbgra32);
        image.Render(icon);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using(var file=File.Create(Path.Combine(AppContext.BaseDirectory,"icon.png"))) png.Save(file);
        icon.Width=icon.Height=42;
        Log("PASS all states, badge, themes, global lighting preferences, reduced motion, legacy and current frames, reconnect, hide and resume");
        State(SniState.Monitoring,false);
        Measure("Static",icon);
        State(SniState.Monitoring);
        Measure("Node sequence",icon);
        State(SniState.Optimizing);
        Measure("Pulses",icon);
        s.SignalRgbEnabled=true;
        State(SniState.Monitoring);
        var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(33)};
        timer.Tick+=(_,_)=>{Array.Reverse(frame); icon.ApplyFrame(frame,48);};
        timer.Start();
        Measure("RGB sequence",icon);
        timer.Stop();
        host.Close();
    }
}
