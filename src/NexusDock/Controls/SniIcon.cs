using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using NexusDock.Models;
using NexusDock.NetworkIntelligence;

namespace NexusDock.Controls;

// Retained WPF shapes. Lighting owns brush colors, state clocks own opacity and transforms.
public sealed class SniIcon : Viewbox
{
    readonly Canvas plate = new() { Width=100, Height=100 };
    readonly Canvas lights = new() { Width=100, Height=100 };
    readonly Canvas ring = new(), radar = new();
    readonly RotateTransform rotation = new(0,50,50);
    readonly ScaleTransform spread = new(1,1,50,50);
    readonly Ellipse[] nodes = new Ellipse[6], pulses = new Ellipse[6];
    readonly TranslateTransform[] offsets = new TranslateTransform[6];
    readonly SolidColorBrush[] channels = new SolidColorBrush[32];
    readonly TextBlock counter = new() {FontSize=29,FontWeight=FontWeights.Bold,
        Foreground=Brushes.Black,TextAlignment=TextAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
    readonly Border badge;
    readonly Ellipse ripple;
    Storyboard clocks;
    SniState state;
    bool moving, configured, streaming;
    int intensity, speed, count;
    Color primary, accent;
    internal SniState State => state;
    internal bool Animated => clocks!=null;
    internal bool BadgeVisible => badge.Visibility==Visibility.Visible;
    internal double Angle => ((RotateTransform)radar.RenderTransform).Angle;
    internal string ClockStatus => $"{clocks?.GetCurrentTime(this)} {clocks?.GetCurrentState(this)} {rotation.HasAnimatedProperties}";
    internal bool Paused => clocks!=null && clocks.GetIsPaused(this);
    internal Color Channel(int i) => channels[i].Color;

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

    static void Arc(Canvas parent,double from,double to,double radius,Brush brush,double width)
    {
        var figure=new PathFigure {StartPoint=Polar(from,radius)};
        figure.Segments.Add(new ArcSegment(Polar(to,radius),new Size(radius,radius),0,false,SweepDirection.Clockwise,true));
        var geometry=new PathGeometry(new[]{figure});
        geometry.Freeze();
        parent.Children.Add(new Path {Data=geometry,Stroke=brush,StrokeThickness=width,
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round});
    }

    public SniIcon()
    {
        IsHitTestVisible=false;
        Child=plate;
        for(int i=0;i<channels.Length;i++) channels[i]=new SolidColorBrush();
        var center=new Point(50,50);
        var rim=Dot(plate,center,47,new LinearGradientBrush(
            Color.FromArgb(180,46,46,46),Color.FromArgb(215,5,5,5),90));
        rim.Stroke=new SolidColorBrush(Color.FromArgb(90,255,255,255));
        rim.StrokeThickness=1.8;
        Dot(plate,center,39,Brushes.Black).Opacity=.32;
        plate.Children.Add(lights);
        lights.Children.Add(ring);
        for(int i=0;i<12;i++) Arc(ring,i*30+5,i*30+25,45,channels[i],5);
        lights.Children.Add(radar);
        radar.RenderTransform=rotation;
        for(int i=0;i<10;i++)
        {
            var wedge=new Polygon { Fill=channels[25],Opacity=.035+i*.033,
                Points=new PointCollection {center,Polar(-80+i*8,40),Polar(-72+i*8,40)} };
            radar.Children.Add(wedge);
        }
        radar.Children.Add(new Line {X1=50,Y1=50,X2=50,Y2=10,Stroke=channels[25],StrokeThickness=3});
        for(int i=0;i<6;i++)
        {
            var point=Polar(i*60,29);
            var next=Polar((i+1)*60,29);
            lights.Children.Add(new Line {X1=50,Y1=50,X2=point.X,Y2=point.Y,
                Stroke=channels[18+i],StrokeThickness=3.7,Opacity=.8});
            lights.Children.Add(new Line {X1=point.X,Y1=point.Y,X2=next.X,Y2=next.Y,
                Stroke=channels[26+i],StrokeThickness=3.7,Opacity=.8});
        }
        for(int i=0;i<6;i++)
        {
            var point=Polar(i*60,29);
            Dot(lights,point,9,Brushes.Black).Opacity=.8;
            nodes[i]=Dot(lights,point,6.4,channels[12+i]);
            pulses[i]=Dot(lights,center,4,channels[18+i]);
            pulses[i].RenderTransform=offsets[i]=new TranslateTransform();
        }
        Dot(lights,center,13,Brushes.Black);
        Dot(lights,center,10,channels[24]);
        Dot(lights,center,5,Brushes.Black).Opacity=.65;
        ripple=Dot(lights,center,43,null);
        ripple.Stroke=channels[24];
        ripple.StrokeThickness=4;
        ripple.RenderTransform=spread;
        badge=new Border { Child=counter,Width=38,Height=38,CornerRadius=new CornerRadius(19),
            Background=channels[24],BorderBrush=Brushes.Black,BorderThickness=new Thickness(2),Visibility=Visibility.Collapsed };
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

    internal void ApplyFrame(Color[] frame,int leds)
    {
        bool live=frame!=null && leds>0 && frame.Length>0;
        if(!live && !streaming && configured && channels[0].Color==primary && channels[24].Color==accent) return;
        streaming=live;
        if(live) leds=Math.Min(leds,frame.Length);
        for(int i=0;i<channels.Length;i++)
        {
            var c=live ? frame[i*leds/channels.Length] : i is 24 or 25 ? accent : primary;
            if(channels[i].Color!=c) channels[i].Color=c;
        }
        if(count>0) UpdateContrast();
    }

    void UpdateContrast()
    {
        var c=channels[24].Color;
        counter.Foreground=(c.R*299+c.G*587+c.B*114)>128000 ? Brushes.Black : Brushes.White;
    }

    internal void Configure(Settings s,SniState next,int tips,Color theme,Color secondary,bool motion)
    {
        bool sync=s.SignalRgbEnabled && s.SniLighting;
        bool custom=!sync && s.SniCustomColor;
        primary=custom ? Views.DockWindow.ParseColor(s.SniIllumination,theme) : theme;
        accent=custom ? primary : secondary;
        if(!sync || !streaming) ApplyFrame(null,0);
        int n=s.SniBadge && next!=SniState.Disabled ? Math.Clamp(tips,0,9) : 0;
        if(n!=count)
        {
            count=n;
            counter.Text=n.ToString();
            UpdateContrast();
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
        radar.Opacity=ripple.Opacity=0;
        ring.Opacity=1;
        foreach(var node in nodes) node.Opacity=1;
        foreach(var pulse in pulses) pulse.Opacity=0;
        if(!moving)
        {
            if(state==SniState.Degraded) ring.Opacity=.45;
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
                UIElement element=transform==rotation ? radar : transform==spread ? ripple :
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
        if(state is SniState.Monitoring or SniState.Discovery or SniState.Analysis)
        {
            radar.Opacity=strength;
            Track(rotation,RotateTransform.AngleProperty,state==SniState.Analysis ? 1.25 : 4,true,0,360);
        }
        if(state is SniState.Detected or SniState.Discovery)
        {
            for(int i=0;i<6;i++)
            {
                double dim=1-.65*strength;
                double[] steps={dim,dim,dim,dim,dim,dim,dim,dim,dim};
                steps[i+1]=1;
                steps[i+2]=1;
                Track(nodes[i],OpacityProperty,2.1,state==SniState.Discovery,steps);
            }
        }
        if(state is SniState.Optimizing or SniState.Rollback)
        {
            bool forward=state==SniState.Optimizing;
            for(int i=0;i<6;i++)
            {
                var point=Polar(i*60,29);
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
        if(state==SniState.Idle) Track(lights,OpacityProperty,5,true,1,1-.48*strength,1);
        if(state==SniState.Degraded) Track(ring,OpacityProperty,1.7,true,1,1-.78*strength,1);
        if(state==SniState.Recommendation)
        {
            double low=1-.75*strength;
            Track(lights,OpacityProperty,3.4,true,1,low,1,low,1,1,1,1,1,1,1);
        }
        clocks=board;
        clocks.Begin(this,HandoffBehavior.SnapshotAndReplace,true);
        if(!IsVisible) clocks.Pause(this);
    }
}
