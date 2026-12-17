using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using SpectraDock.Models;
using SpectraDock.NetworkIntelligence;

namespace SpectraDock.Controls;

// A gauge like CPU, GPU and RAM: the ping to the game server while playing, a signal mark otherwise.
// Lighting owns brush colors, state clocks own opacity and transforms.
public sealed class SniIcon : Viewbox
{
    const double Ring=46.6, Weight=6.8, Full=200; // a full ring is 200 ms
    readonly Canvas plate = new() { Width=100, Height=100 };
    readonly Canvas mark = new() { Width=100, Height=100 };
    readonly Path level;
    readonly UIElement[][] waves = new UIElement[3][];
    readonly Ellipse ripple;
    readonly ScaleTransform spread = new(1,1,50,50);
    readonly SolidColorBrush ink=new(), ring=new(), accent=new(), face=new(), dark=new();
    readonly TextBlock number = new() { Width=100, FontSize=28, FontWeight=FontWeights.SemiBold, Foreground=Brushes.White,
        FontFamily=new FontFamily("Segoe UI Variable Display, Segoe UI"), TextAlignment=TextAlignment.Center,
        LineHeight=36, LineStackingStrategy=LineStackingStrategy.BlockLineHeight, Visibility=Visibility.Collapsed };
    readonly TextBlock counter = new() {FontSize=22,FontWeight=FontWeights.Bold,
        TextAlignment=TextAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
    readonly Border badge;
    Storyboard clocks;
    SniState state;
    bool moving, configured, sync, rated;
    int intensity, speed, count, shown=-1;
    Color primary, foreground, secondary, background;
    Color? signal;
    internal SniState State => state;
    internal bool Animated => clocks!=null;
    internal bool BadgeVisible => badge.Visibility==Visibility.Visible;
    internal double Phase => clocks?.GetCurrentTime(this)?.TotalMilliseconds ?? 0;
    internal double NodeOpacity(int index) => waves[Math.Clamp(index/2,0,2)][0].Opacity;
    internal bool Paused => clocks!=null && clocks.GetIsPaused(this);
    internal Color LightColor => signal??primary;
    internal Color StrokeColor => ink.Color;

    static Point Around(double degrees,double radius)
    {
        double a=degrees*Math.PI/180;
        return new(50+Math.Cos(a)*radius,50+Math.Sin(a)*radius);
    }

    static Geometry Arc(double radius,double from,double sweep)
    {
        var figure=new PathFigure { StartPoint=Around(from,radius), IsFilled=false };
        figure.Segments.Add(new ArcSegment(Around(from+sweep,radius),new Size(radius,radius),0,sweep>180,SweepDirection.Clockwise,true));
        var shape=new PathGeometry();
        shape.Figures.Add(figure);
        shape.Freeze();
        return shape;
    }

    static Path Line(Panel parent,Geometry shape,Brush brush,double width)
    {
        var path=new Path { Data=shape,Stroke=brush,StrokeThickness=width,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round };
        parent.Children.Add(path);
        return path;
    }

    static Ellipse Disc(Panel parent,double radius,Brush fill)
    {
        var disc=new Ellipse { Width=radius*2,Height=radius*2,Fill=fill };
        Canvas.SetLeft(disc,50-radius);
        Canvas.SetTop(disc,50-radius);
        parent.Children.Add(disc);
        return disc;
    }

    public SniIcon()
    {
        IsHitTestVisible=false;
        Child=plate;
        Disc(plate,Ring-Weight/2,new SolidColorBrush(Color.FromArgb(120,10,24,28)));
        Line(plate,Arc(Ring,120,300),new SolidColorBrush(Color.FromArgb(40,255,255,255)),Weight);
        level=Line(plate,null,ring,Weight);
        level.Visibility=Visibility.Collapsed;
        plate.Children.Add(mark);
        waves[0]=new UIElement[] { Disc(mark,7.5,ink) };
        waves[1]=new UIElement[] { Line(mark,Arc(17,-48,96),ink,6), Line(mark,Arc(17,132,96),ink,6) };
        waves[2]=new UIElement[] { Line(mark,Arc(28,-48,96),ink,6), Line(mark,Arc(28,132,96),ink,6) };
        Canvas.SetTop(number,32);
        plate.Children.Add(number);
        ripple=Disc(plate,40,Brushes.Transparent);
        ripple.Stroke=ink;
        ripple.StrokeThickness=3;
        ripple.Opacity=0;
        spread.CenterX=spread.CenterY=40;
        ripple.RenderTransform=spread;
        badge=new Border { Child=counter,Width=32,Height=32,CornerRadius=new CornerRadius(16),
            Background=accent,BorderBrush=dark,BorderThickness=new Thickness(2),Visibility=Visibility.Collapsed };
        Canvas.SetLeft(badge,68);
        Canvas.SetTop(badge,0);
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

    static double Luma(Color c) => (299*c.R+587*c.G+114*c.B)/1000;

    void Paint()
    {
        ink.Color=LightColor;
        ring.Color=!rated || shown<100 ? LightColor : shown<160 ? Color.FromRgb(255,184,77) : Color.FromRgb(255,77,77);
        accent.Color=signal??secondary;
        face.Color=foreground;
        dark.Color=background;
        counter.Foreground=Luma(accent.Color)>Luma(foreground)*.55 ? dark : face;
    }

    internal void ShowPing(double? ms,bool colors)
    {
        int next=ms is double value ? (int)Math.Clamp(Math.Round(value),1,999) : -1;
        if(next==shown && rated==colors) return;
        shown=next;
        rated=colors;
        bool known=next>0;
        mark.Visibility=known ? Visibility.Collapsed : Visibility.Visible;
        number.Visibility=level.Visibility=known ? Visibility.Visible : Visibility.Collapsed;
        if(known)
        {
            number.Text=next.ToString();
            level.Data=Arc(Ring,120,300*Math.Clamp(next/Full,.03,1));
        }
        Paint();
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
        plate.Opacity=state==SniState.Disabled ? .45 : 1;
        mark.Opacity=level.Opacity=1;
        ripple.Opacity=0;
        foreach(var wave in waves) foreach(var part in wave) part.Opacity=1;
        if(!moving)
        {
            if(state==SniState.Degraded) level.Opacity=mark.Opacity=.6;
            return;
        }

        double strength=intensity/100d;
        var board=new Storyboard {SpeedRatio=speed/100d};
        Timeline.SetDesiredFrameRate(board,24);
        void Track(DependencyObject target,object property,double seconds,bool loop,params double[] values)
        {
            var animation=new DoubleAnimationUsingKeyFrames {Duration=TimeSpan.FromSeconds(seconds),
                RepeatBehavior=loop ? RepeatBehavior.Forever : new RepeatBehavior(1), FillBehavior=FillBehavior.Stop};
            for(int i=0;i<values.Length;i++)
                animation.KeyFrames.Add(new LinearDoubleKeyFrame(values[i],KeyTime.FromPercent(i/(values.Length-1d))));
            Storyboard.SetTarget(animation,target);
            Storyboard.SetTargetProperty(animation,property is PropertyPath path ? path : new PropertyPath(property));
            board.Children.Add(animation);
        }
        // Waves light up from the center outward. Rollback runs the other way.
        if(state is SniState.Monitoring or SniState.Analysis or SniState.Detected or SniState.Discovery or SniState.Optimizing or SniState.Rollback)
        {
            double seconds=state switch { SniState.Analysis=>1.8, SniState.Discovery=>2.5, SniState.Detected=>1.65,
                SniState.Optimizing or SniState.Rollback=>1.3, _=>4.2 };
            for(int i=0;i<3;i++)
            {
                int turn=state==SniState.Rollback ? 2-i : i;
                var steps=new double[9];
                Array.Fill(steps,1-.6*strength);
                steps[turn*2+1]=steps[turn*2+2]=1;
                foreach(var part in waves[i]) Track(part,OpacityProperty,seconds,state!=SniState.Detected,steps);
            }
        }
        if(state==SniState.Success)
        {
            foreach(var axis in new[]{ScaleTransform.ScaleXProperty,ScaleTransform.ScaleYProperty})
                Track(ripple,new PropertyPath("(0).(1)",RenderTransformProperty,axis),1.15,false,.3,1);
            Track(ripple,OpacityProperty,1.15,false,0,strength,.6*strength,0);
        }
        if(state==SniState.Idle) Track(mark,OpacityProperty,5,true,1,1-.24*strength,1);
        if(state==SniState.Degraded)
            foreach(var part in new UIElement[]{mark,level}) Track(part,OpacityProperty,1.7,true,1,1-.5*strength,1);
        if(state==SniState.Recommendation)
        {
            double low=1-.35*strength;
            foreach(var part in new UIElement[]{mark,level}) Track(part,OpacityProperty,3.4,true,1,low,1,low,1,1,1,1,1,1,1);
        }
        clocks=board;
        clocks.Begin(this,HandoffBehavior.SnapshotAndReplace,true);
        if(!IsVisible) clocks.Pause(this);
    }
}
