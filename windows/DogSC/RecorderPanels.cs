using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;
using static DogSC.Ui;

namespace DogSC;

// The bar and its menus have separate HWNDs. Transparent gaps remain clickable by
// the app underneath, and the editor keeps its normal resize and maximize behavior.
internal sealed partial class Studio
{
    private Window? shortcut,menu;
    private DispatcherTimer? resizing;
    private bool skip;
    private int panelWidth,panelHeight;
    private double panelScale;
    private bool dismissed;
    private int menuWidth,menuHeight;
    [DllImport("gdi32")] private static extern nint CreateRoundRectRgn(int x,int y,int right,int bottom,int w,int h);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint handle);
    [DllImport("user32")] private static extern int SetWindowRgn(nint h,nint region,bool redraw);
    [DllImport("user32",CharSet=CharSet.Unicode)] private static extern int MessageBoxW(nint h,string msg,string title,uint flags);

    private Window Floating(string title,bool auxiliary)
    {
        var w=new Window{Title=title};
        var aw=w.AppWindow;
        aw.SetIcon(Path.Combine(AppContext.BaseDirectory,"DogSC.ico"));
        var floating=(OverlappedPresenter)aw.Presenter;
        floating.IsResizable=floating.IsMaximizable=false;
        floating.IsAlwaysOnTop=true;
        floating.SetBorderAndTitleBar(false,false);
        aw.IsShownInSwitchers=!auxiliary;
        return w;
    }
    private Border Surface(FrameworkElement child)
    {
        var panel=new Border{Background=Brush(Paper),RequestedTheme=BarTheme,Child=child,IsTabStop=true,
            UseSystemFocusVisuals=false};
        panel.PreviewKeyDown+=BarKey;
        return panel;
    }
    private static void Place(Window w,RectInt32 bounds,double scale,int radius=14)
    {
        w.AppWindow.MoveAndResize(bounds);
        int round=(int)Math.Round(radius*scale*2);
        var clip=CreateRoundRectRgn(0,0,bounds.Width+1,bounds.Height+1,round,round);
        // On success the window owns the region.
        if(clip!=0 && SetWindowRgn(WindowNative.GetWindowHandle(w),clip,true)==0)DeleteObject(clip);
    }
    private static RectInt32 Fit(Native.Rect area,double left,double top,double width,double height)
    {
        int w=Math.Min((int)Math.Round(width),area.Width),h=Math.Min((int)Math.Round(height),area.Height);
        return new RectInt32(Math.Clamp((int)Math.Round(left),area.Left,area.Right-w),
            Math.Clamp((int)Math.Round(top),area.Top,area.Bottom-h),w,h);
    }
    private void SetPanel(FrameworkElement content,int width,int height,bool morph=false,int? offset=null)
    {
        resizing?.Stop();resizing=null;
        bool fresh=recorderBar==null;
        if(fresh)
        {
            var w=recorderBar=Floating("DogSC · 录制",false);
            barHandle=WindowNative.GetWindowHandle(w);
            w.AppWindow.Closing+=(_,e)=>{
                if(recorderBar!=w)return;
                e.Cancel=true;
                root.DispatcherQueue.TryEnqueue(()=>{
                    if(recorderBar!=w)return;
                    if(recording || busy)RequestStop();else Dismiss();
                });
            };
            w.AppWindow.Changed+=(_,e)=>{
                if(recorderBar!=w || !e.DidPositionChange || resizing!=null)return;
                var screen=Native.Screen(Native.MonitorFromWindow(barHandle,2));
                var dpi=Native.Scale(screen.Handle);
                if(panelScale!=dpi)
                {
                    panelScale=dpi;
                    var pos=w.AppWindow.Position;
                    Place(w,Fit(screen.Work,pos.X,pos.Y,panelWidth*dpi,panelHeight*dpi),dpi);
                }
                AlignAuxiliary();
            };
        }
        var bar=recorderBar!;
        var screen=Native.Screen(Native.MonitorFromWindow(fresh?hwnd:barHandle,2));
        var scale=panelScale=Native.Scale(screen.Handle);
        panelWidth=width;panelHeight=height;
        var area=screen.Work;
        var pos=bar.AppWindow.Position;
        var size=bar.AppWindow.Size;
        double targetW=width*scale,targetH=height*scale;
        double x=fresh?area.Left+(area.Width-targetW)/2:pos.X+(size.Width-targetW)/2+(offset??0)*scale;
        double y=fresh?area.Bottom-144*scale:pos.Y+(size.Height-targetH)/2;
        var to=Fit(area,x,y,targetW,targetH);
        var panel=Surface(content);
        bar.Content=panel;
        if(fresh || !morph || !Animate || size.Width==to.Width && size.Height==to.Height)
            Place(bar,to,scale);
        else
        {
            var time=Stopwatch.StartNew();
            var timer=resizing=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(16)};
            timer.Tick+=(_,_)=>{
                if(resizing!=timer || recorderBar!=bar){timer.Stop();return;}
                var t=Math.Min(1,time.Elapsed.TotalMilliseconds/210);
                var p=1-Math.Pow(1-t,4)*(1+3*t);
                double Mix(double a,double b)=>a+(b-a)*p;
                Place(bar,Fit(area,Mix(pos.X,to.X),Mix(pos.Y,to.Y),
                    Mix(size.Width,to.Width),Mix(size.Height,to.Height)),scale);
                if(t>=1){timer.Stop();resizing=null;AlignAuxiliary();}
            };
            timer.Start();
        }
        if(fresh)bar.Activate();
        if(fresh || morph)Arrive(content);
        panel.Focus(FocusState.Programmatic);
    }
    private void AlignAuxiliary()
    {
        if(recorderBar==null || (shortcut==null && menu==null))return;
        var pos=recorderBar.AppWindow.Position;
        var size=recorderBar.AppWindow.Size;
        var screen=Native.Screen(Native.MonitorFromWindow(barHandle,2));
        var s=Native.Scale(screen.Handle);
        var area=screen.Work;
        void Adjacent(Window w,int width,int height,bool above)
        {
            double top=pos.Y-(height+7)*s,bottom=pos.Y+size.Height+7*s;
            if(above && top<area.Top || !above && bottom+height*s>area.Bottom)
                above=pos.Y-area.Top>=area.Bottom-pos.Y-size.Height;
            Place(w,Fit(area,pos.X+(size.Width-width*s)/2,above?top:bottom,width*s,height*s),s);
        }
        if(menu!=null)Adjacent(menu,menuWidth,menuHeight,true);
        else if(shortcut!=null)Adjacent(shortcut,136,36,false);
    }
    private void Shortcut()
    {
        shortcut??=Floating("DogSC · 工程",true);
        var back=editor!=null;
        var latest=Workspace.Recent.FirstOrDefault(File.Exists);
        var label=back?"隐藏录制条":latest!=null?"继续剪辑":"打开工程…";
        var command=Key(Row(6,Icon(back?"\uE72B":latest!=null?"\uE70F":"\uE8B7",13),Text(label,13,Ink,true)),
            back?"隐藏录制条，返回剪辑台":latest??"打开工程",()=>{
                if(back)Dismiss();
                else if(latest!=null)_=LoadAsync(latest);
                else _=SelectProject();
            },136,36);
        command.RightTapped+=(_,e)=>{e.Handled=true;ProjectsMenu();};
        shortcut.Content=Surface(command);
        AlignAuxiliary();
        shortcut.AppWindow.Show(false);
    }
    private void Ready()
    {
        CloseMenu();
        if(recorderBar!=null)Native.SetWindowDisplayAffinity(barHandle,0);
        compact=cameraEnabled=false;selectedCamera=null;
        SetHomeContent();
        Shortcut();
    }
    private void CloseBar()
    {
        resizing?.Stop();resizing=null;
        var bar=recorderBar;recorderBar=null;barHandle=0;
        CloseMenu();
        shortcut?.Close();shortcut=null;
        bar?.Close();
    }
    private void ToggleRecorder()
    {
        if(recorderBar==null){if(CanRecord)Ready();}
        else if(recording || busy)recorderBar.Activate();
        else Dismiss();
    }
    private void Dismiss()
    {
        if(busy || recording || dismissed)return;
        dismissed=true;
        try
        {
            CloseBar();
            if(editor!=null)window.Activate();else window.Close();
        }
        finally{dismissed=false;}
    }
    private void BarKey(object sender,KeyRoutedEventArgs e)
    {
        if(e.Handled)return;
        if(menu!=null)
        {
            if(e.Key==VirtualKey.Escape){e.Handled=true;CloseMenu();recorderBar?.Activate();}
            return;
        }
        if(e.Key==VirtualKey.Escape)
        {
            if(starting!=null)CancelStart();
            else if(!busy && !recording && editor!=null)Dismiss();
            e.Handled=true;
        }
        else if(e.Key is VirtualKey.Space or VirtualKey.Enter && e.OriginalSource is not Button)
        {
            e.Handled=true;
            if(e.KeyStatus.WasKeyDown)return;
            if(starting!=null)SkipCountdown();
            else if(recording){if(e.Key==VirtualKey.Space)TogglePause();else RequestStop();}
            else if(CanRecord)BeginTake();
        }
    }
    private void SkipCountdown()=>skip=true;
    private async Task Countdown(CancellationToken token)
    {
        int seconds=takeSettings.Countdown;
        skip=false;
        LeadIn(seconds);
        recorderBar?.Activate();
        var time=Stopwatch.StartNew();
        while(!skip && time.Elapsed.TotalSeconds<seconds)
        {
            double left=Math.Max(0,seconds-time.Elapsed.TotalSeconds);
            dial.Value=left/seconds;
            var label=Math.Ceiling(left).ToString();
            if(countdownLabel.Text!=label){countdownLabel.Text=label;Arrive(countdownLabel);}
            await Task.Delay(35,token);
        }
        token.ThrowIfCancellationRequested();
        countdownSkip.IsEnabled=false;
        countdownLabel.Text="";
        dial.IsIndeterminate=true;
        startHint.Text="按 Esc 取消";
        counter.Text="启动中";
    }
}
