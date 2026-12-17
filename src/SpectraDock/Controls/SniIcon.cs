using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using SpectraDock.Models;
using SpectraDock.NetworkIntelligence;

namespace SpectraDock.Controls;

// Retained WPF shapes. Lighting owns brush colors, state clocks own opacity and transforms.
public sealed class SniIcon : Viewbox
{
    readonly Canvas plate = new() { Width=100, Height=100 };
    readonly Canvas lights = new() { Width=100, Height=100 };
    readonly Polygon outline;
    readonly ScaleTransform spread = new(1,1,50,50);
    readonly Ellipse[] nodes = new Ellipse[6], pulses = new Ellipse[6];
    readonly TranslateTransform[] offsets = new TranslateTransform[6];
    readonly SolidColorBrush dark=new(), ink=new(), face=new(), core=new(), accent=new();
    readonly TextBlock counter = new() {FontSize=29,FontWeight=FontWeights.Bold,
        TextAlignment=TextAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
    readonly Border badge;
    readonly Polygon ripple;
    Storyboard clocks;
    SniState state;
    bool moving, configured, sync;
    int intensity, speed, count;
    Color primary, background, foreground, secondary;
    Color? signal;
    internal SniState State => state;
    internal bool Animated => clocks!=null;
    internal bool BadgeVisible => badge.Visibility==Visibility.Visible;
    internal double Phase => clocks?.GetCurrentTime(this)?.TotalMilliseconds ?? 0;
    internal double NodeOpacity(int index) => nodes[index].Opacity;
    internal bool Paused => clocks!=null && clocks.GetIsPaused(this);
    internal Color LightColor => signal??primary;
    internal Color StrokeColor => ink.Color;
    internal Color CenterColor => core.Color;

    static Point Polar(double angle,double distance)
    {
        double radians=angle*Math.PI/180;
        return new(50+Math.Sin(radians)*distance,50-Math.Cos(radians)*distance);
    }

    static Ellipse Dot(Canvas parent,Point center,double radius,Brush fill)
    {
        var dot=new Ellipse { Width=radius*2,Height=radius*2,Fill=fill };
        Canvas.SetLeft(dot,center.X-radius);
        Canvas.SetTop(dot,center.Y-radius);
        parent.Children.Add(dot);
        return dot;
    }

    static Polygon Hex(double radius,Brush stroke,double width,Brush fill=null)
    {
        var shape=new Polygon { Stroke=stroke,StrokeThickness=width,Fill=fill,StrokeLineJoin=PenLineJoin.Miter };
        for(int i=0;i<6;i++) shape.Points.Add(Polar(i*60,radius));
        return shape;
    }

    public SniIcon()
    {
        IsHitTestVisible=false;
        Child=plate;
        var center=new Point(50,50);
        plate.Children.Add(lights);
        outline=Hex(47.7,ink,3.8,face);
        lights.Children.Add(outline);
        lights.Children.Add(Hex(44.8,core,.9));
        for(int i=0;i<6;i++)
        {
            var end=Polar(i*60,32.7);
            lights.Children.Add(new Line { X1=50,Y1=50,X2=end.X,Y2=end.Y,
                Stroke=ink,StrokeThickness=4.1 });
        }
        for(int i=0;i<6;i++)
        {
            var point=Polar(i*60,32.7);
            nodes[i]=Dot(lights,point,7.6,ink);
            Dot(lights,point,3.2,face);
            pulses[i]=Dot(lights,center,2.5,core);
            pulses[i].RenderTransform=offsets[i]=new TranslateTransform();
        }
        Dot(lights,center,13.1,ink);
        Dot(lights,center,9.1,core);
        ripple=Hex(41,ink,2.3);
        lights.Children.Add(ripple);
        ripple.RenderTransform=spread;
        badge=new Border { Child=counter,Width=38,Height=38,CornerRadius=new CornerRadius(19),
            Background=accent,BorderBrush=face,BorderThickness=new Thickness(2),Visibility=Visibility.Collapsed };
        Canvas.SetLeft(badge,61);
        Canvas.SetTop(badge,60);
        plate.Children.Add(badge);
        IsVisibleChanged+=(_,_)=>SetVisible(IsVisible);
        Unloaded+=(_,_)=>SetVisible(false);
        Loaded+=(_,_)=>SetVisible(IsVisible);
    }

    void SetVisible(bool show)
    {
        if(clocks==null) return;
        if(show) clocks.Resume(this); else clocks.Pause(this);
    }

    // A single inherited light drives the whole mark. Keep the line work legible
    // against the dock foreground even when the selected light is very bright.
    static double Luma(Color c) => (299*c.R+587*c.G+114*c.B)/1000;
    static Color Blend(Color a, Color b, double mix) => Color.FromRgb(
        (byte)Math.Round(a.R+(b.R-a.R)*mix),(byte)Math.Round(a.G+(b.G-a.G)*mix),
        (byte)Math.Round(a.B+(b.B-a.B)*mix));

    void Paint()
    {
        var light=signal??primary;
        double span=Luma(light)-Luma(background);
        double shade=span<=0 ? 0 : Math.Clamp((Luma(light)-Luma(foreground)*.44)/span,0,.85);
        ink.Color=Blend(light,background,shade);
        face.Color=foreground;
        core.Color=Blend(light,foreground,.63);
        accent.Color=signal??secondary;
        dark.Color=background;
        counter.Foreground=Luma(accent.Color)>Luma(foreground)*.55 ? dark : face;
    }

    internal void ApplyFrame(Color[] frame,int leds)
    {
        Color? next=sync && frame!=null && leds>0 && frame.Length>0 ? frame[0] : null;
        if(signal==next) return;
        signal=next;
        Paint();
    }

    internal void Configure(Settings s,SniState next,int tips,Color theme,Color secondaryColor,
        Color dockForeground,Color dockBackground,bool motion)
    {
        sync=s.SignalRgbEnabled && s.ZoneEdge;
        if(!sync) signal=null;
        primary=theme;
        secondary=secondaryColor;
        foreground=dockForeground;
        background=dockBackground;
        background.A=byte.MaxValue;
        Paint();
        int n=s.SniBadge && next!=SniState.Disabled ? Math.Clamp(tips,0,9) : 0;
        if(n!=count)
        {
            count=n;
            counter.Text=n.ToString();
            badge.Visibility=n>0 ? Visibility.Visible : Visibility.Collapsed;
        }
        if(!s.SniColors && next==SniState.Degraded) next=SniState.Monitoring;
        if(!s.SniIntelligent && next!=SniState.Disabled) next=SniState.Idle;
        bool animate=motion && s.AnimateIcons && s.SniAnimate && next!=SniState.Disabled;
        int power=Math.Clamp(s.SniIntensity,10,100), tempo=Math.Clamp(s.SniSpeed,50,200);
        if(configured && state==next && moving==animate && speed==tempo && intensity==power) return;
        configured=true;
        state=next;
        moving=animate;
        intensity=power;
        speed=tempo;
        Animate();
    }

    void Animate()
    {
        clocks?.Remove(this);
        clocks=null;
        lights.Opacity=state==SniState.Disabled ? .35 : 1;
        ripple.Opacity=0;
        outline.Opacity=1;
        foreach(var node in nodes) node.Opacity=1;
        foreach(var pulse in pulses) pulse.Opacity=0;
        if(!moving)
        {
            if(state==SniState.Degraded) outline.Opacity=.45;
            return;
        }

        double strength=intensity/100d;
        var board=new Storyboard {SpeedRatio=speed/100d};
        Timeline.SetDesiredFrameRate(board,24);
        void Track(DependencyObject target,DependencyProperty property,double seconds,bool loop,params double[] values)
        {
            var animation=new DoubleAnimationUsingKeyFrames {Duration=TimeSpan.FromSeconds(seconds),
                RepeatBehavior=loop ? RepeatBehavior.Forever : new RepeatBehavior(1), FillBehavior=FillBehavior.Stop};
            for(int i=0;i<values.Length;i++)
                animation.KeyFrames.Add(new LinearDoubleKeyFrame(values[i],KeyTime.FromPercent(i/(values.Length-1d))));
            if(target is Transform transform)
            {
                UIElement element=transform==spread ? ripple :
                    pulses[Array.IndexOf(offsets,(TranslateTransform)transform)];
                Storyboard.SetTarget(animation,element);
                Storyboard.SetTargetProperty(animation,new PropertyPath("(0).(1)",RenderTransformProperty,property));
            }
            else
            {
                Storyboard.SetTarget(animation,target);
                Storyboard.SetTargetProperty(animation,new PropertyPath(property));
            }
            board.Children.Add(animation);
        }
        if(state is SniState.Monitoring or SniState.Analysis or SniState.Detected or SniState.Discovery)
        {
            double seconds=state switch { SniState.Analysis=>1.8, SniState.Discovery=>2.5,
                SniState.Detected=>1.65, _=>4.2 };
            for(int i=0;i<6;i++)
            {
                double resting=1-.42*strength;
                var steps=new double[9];
                Array.Fill(steps,resting);
                steps[i+1]=1;
                steps[i+2]=1;
                Track(nodes[i],OpacityProperty,seconds,state!=SniState.Detected,steps);
            }
            if(state==SniState.Discovery) Track(outline,OpacityProperty,seconds,true,1,1-.22*strength,1);
        }
        if(state is SniState.Optimizing or SniState.Rollback)
        {
            bool forward=state==SniState.Optimizing;
            for(int i=0;i<6;i++)
            {
                var point=Polar(i*60,32.7);
                void Travel(DependencyProperty p,double distance) =>
                    Track(offsets[i],p,1.3,forward,forward?0:distance,forward?distance:0);
                Travel(TranslateTransform.XProperty,point.X-50);
                Travel(TranslateTransform.YProperty,point.Y-50);
                Track(pulses[i],OpacityProperty,1.3,forward,0,strength,strength,0);
            }
        }
        if(state==SniState.Success)
        {
            Track(spread,ScaleTransform.ScaleXProperty,1.15,false,.22,1);
            Track(spread,ScaleTransform.ScaleYProperty,1.15,false,.22,1);
            Track(ripple,OpacityProperty,1.15,false,0,strength,.6*strength,0);
        }
        if(state==SniState.Idle) Track(lights,OpacityProperty,5,true,1,1-.24*strength,1);
        if(state==SniState.Degraded) Track(outline,OpacityProperty,1.7,true,1,1-.50*strength,1);
        if(state==SniState.Recommendation)
        {
            double low=1-.35*strength;
            Track(lights,OpacityProperty,3.4,true,1,low,1,low,1,1,1,1,1,1,1);
        }
        clocks=board;
        clocks.Begin(this,HandoffBehavior.SnapshotAndReplace,true);
        if(!IsVisible) clocks.Pause(this);
    }
}
