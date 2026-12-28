using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using LinearGradientBrush=System.Windows.Media.LinearGradientBrush;
using Brush=System.Windows.Media.Brush;
using Color=System.Windows.Media.Color;
using Pen=System.Windows.Media.Pen;
using Point=System.Windows.Point;
using Brushes=System.Windows.Media.Brushes;

sealed class Droplet : Window
{
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd,int index,int value);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr insert,int x,int y,int w,int h,uint flags);
    readonly LinearGradientBrush glass=new(Color.FromArgb(192,204,255,251),Color.FromArgb(60,31,171,233),55);
    readonly RadialGradientBrush halo=new(Color.FromArgb(115,35,215,244),Color.FromArgb(0,35,215,244));
    readonly Pen edge=new(new SolidColorBrush(Color.FromArgb(220,5,32,49)),3.8);
    readonly Pen shine=new(new LinearGradientBrush(Colors.White,Color.FromRgb(75,231,246),55),2.1);
    readonly Brush tail=new SolidColorBrush(Color.FromArgb(135,92,230,255));
    Vector2 center,goal,drift;
    long last;
    IntPtr hwnd;
    float scale=1;
    bool settled;
    public bool Flow=true;
    public Droplet(){
        WindowStyle=WindowStyle.None;
        ResizeMode=ResizeMode.NoResize;
        AllowsTransparency=true;
        Background=Brushes.Transparent;
        ShowActivated=false;Topmost=true;ShowInTaskbar=false;Focusable=false;IsHitTestVisible=false;
        Width=Height=96;
        SourceInitialized+=(_,_)=>{
            hwnd=new WindowInteropHelper(this).Handle;
            SetWindowLong(hwnd,-20,GetWindowLong(hwnd,-20)|0x08000020|0x80);
        };
    }
    public void Aim(Vector2 target){
        if(goal!=target)settled=false;
        goal=target;
        if(IsVisible)return;
        settled=false;center=goal;drift=default;last=Environment.TickCount64;
        Left=-10000;Top=-10000;
        Show();
        CompositionTarget.Rendering+=Animate;
        Animate(null,EventArgs.Empty);
    }
    public void Pause(){
        if(!IsVisible)return;
        CompositionTarget.Rendering-=Animate;
        Hide();
    }
    void Animate(object? sender,EventArgs args){
        long now=Environment.TickCount64;
        float dt=Math.Clamp(now-last,1,60)*.001f;
        last=now;
        scale=(float)VisualTreeHelper.GetDpi(this).DpiScaleX;
        float length=Vector2.Distance(center,goal)/scale;
        float tau=length>75?.031f:length>15?.057f:.104f;
        var move=(goal-center)*(1-MathF.Exp(-dt/tau));
        center+=move;
        var velocity=move/(dt*scale);
        float speed=velocity.Length();
        var offset=speed>1?velocity/speed*Math.Min(18,speed*.016f):Vector2.Zero;
        drift=Vector2.Lerp(drift,offset,1-MathF.Exp(-dt/.054f));
        if(settled)return;
        settled=length<.05f && drift.LengthSquared()<.01f;
        if(length<.05f)center=goal;
        SetWindowPos(hwnd,IntPtr.Zero,(int)MathF.Round(center.X-48*scale),(int)MathF.Round(center.Y-48*scale),0,0,0x15);
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc){
        base.OnRender(dc);
        Point origin=new(48,48);
        bool flow=Flow && SystemParameters.ClientAreaAnimation;
        double v=flow?drift.Length():0;
        dc.DrawEllipse(halo,null,origin,24,24);
        if(v>1){
            dc.PushTransform(new RotateTransform(Math.Atan2(drift.Y,drift.X)*180/Math.PI,48,48));
            dc.DrawEllipse(tail,null,new Point(48-v*.55,48),9+v*.53,8);
            dc.DrawEllipse(tail,null,new Point(48-v*1.62,48),v*.18,v*.18);
            dc.Pop();
        }
        dc.DrawEllipse(glass,edge,origin,11,11);
        dc.DrawEllipse(null,shine,origin,11,11);
        dc.DrawEllipse(Brushes.White,null,new Point(44,42.8),2.3,1.45);
        dc.DrawEllipse(Brushes.White,edge,origin,2,2);
        dc.DrawEllipse(Brushes.White,null,origin,2,2);
    }
}
