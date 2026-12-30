using System.Runtime.InteropServices;
using DogSC.Capture;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;
using static DogSC.Ui;
using H=Microsoft.UI.Xaml.HorizontalAlignment;
using V=Microsoft.UI.Xaml.VerticalAlignment;
using Line=Microsoft.UI.Xaml.Shapes.Path;

namespace DogSC;

internal static class Ui
{
    public static Color ColorOf(uint c)=>Color.FromArgb(255,(byte)(c>>16),(byte)(c>>8),(byte)c);
    public static SolidColorBrush Brush(uint c)=>new(ColorOf(c));
    public static StackPanel Row(double gap,params UIElement[] children)
    {
        var p=new StackPanel{Spacing=gap,Orientation=Orientation.Horizontal,VerticalAlignment=V.Center};
        foreach(var c in children)p.Children.Add(c);
        return p;
    }
    public static Grid Spread(FrameworkElement left,FrameworkElement right)
    {
        var grid=new Grid{ColumnSpacing=8,VerticalAlignment=V.Center};
        grid.ColumnDefinitions.Add(new());
        grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        Grid.SetColumn(right,1);
        grid.Children.Add(left);grid.Children.Add(right);
        return grid;
    }
    public static void Hint(FrameworkElement c,string name)
    {
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(c,name);
        ToolTipService.SetToolTip(c,name);
    }
}

internal sealed partial class Studio
{
    private bool cameraOnly,cameraEnabled;
    private CameraDevice? selectedCamera;
    private bool compact;
    private Button barPause=null!,barStop=null!,barMark=null!;
    private TextBlock counter=null!,startHint=null!;
    private ProgressRing dial=null!;
    private Grid liveLamp=null!;
    private int wheelDelta;
    private uint Paper=>Workspace.Capture.Dark?0x141414u:0xffffffu;
    private uint Ink=>Workspace.Capture.Dark?0xf5f6f8u:0x191d23u;
    private uint Muted=>Workspace.Capture.Dark?0xa7aab1u:0x606873u;
    private uint Pale=>Workspace.Capture.Dark?0x2b2b2bu:0xedededu;
    private uint Blue=>Workspace.Capture.Dark?0x88c3ffu:0x2d5dc4u;
    private uint Contrast=>Workspace.Capture.Dark?0x10223bu:0xffffffu;
    private uint Hairline=>Workspace.Capture.Dark?0x343434u:0xe5e6e8u;
    private ElementTheme BarTheme=>Workspace.Capture.Dark?ElementTheme.Dark:ElementTheme.Light;
    private static bool Animate=>new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;

    private TextBlock Text(string text,double size=13,uint? color=null,bool strong=false)=>new(){
        Text=text,FontSize=size<=15?size+1:size,Foreground=Brush(color??Ink),FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,
        VerticalAlignment=V.Center,TextTrimming=TextTrimming.CharacterEllipsis,
        FontFamily=AppFonts.For(strong)
    };
    private FontIcon Icon(string glyph,int size=15,uint? color=null)=>new(){
        FontFamily=new FontFamily("Segoe Fluent Icons"),Glyph=glyph,FontSize=size,Foreground=Brush(color??Ink)
    };
    private Button Key(object content,string hint,Action action,double width=44,double height=44)
    {
        var b=new Button{Content=content,Padding=new Thickness(0),BorderThickness=new Thickness(0),
            Background=new SolidColorBrush(Colors.Transparent),Foreground=Brush(Ink),
            Width=width,Height=height,MinWidth=0,MinHeight=0,CornerRadius=new CornerRadius(10),
            VerticalAlignment=V.Center,HorizontalContentAlignment=H.Center,VerticalContentAlignment=V.Center,
            AllowFocusOnInteraction=false};
        b.Resources["ButtonBackgroundPointerOver"]=Brush(Pale);
        b.Resources["ButtonBackgroundPressed"]=Brush(Hairline);
        b.Click+=(_,_)=>action();
        Hint(b,hint);
        return b;
    }
    private static Border Dot(double size,uint color,double? height=null)=>new(){
        Width=size,Height=height??size,CornerRadius=new CornerRadius(size/2),Background=Brush(color),
        HorizontalAlignment=H.Center,VerticalAlignment=V.Center
    };

    // 16-point hand-drawn line symbols keep identical stroke weights in all display scales.
    private Grid Glyph(string kind,bool enabled=true)
    {
        var line=kind switch
        {
            "屏幕"=>"M3,3 H13 Q14.5,3 14.5,4.5 V10 Q14.5,11.5 13,11.5 H3 Q1.5,11.5 1.5,10 V4.5 Q1.5,3 3,3 Z M8,11.5 V14 M5.5,14 H10.5",
            "窗口"=>"M3,2.5 H13 Q14.3,2.5 14.3,4 V12 Q14.3,13.5 13,13.5 H3 Q1.7,13.5 1.7,12 V4 Q1.7,2.5 3,2.5 Z M2,5.5 H14 M3.5,4 h.1 M5.5,4 h.1",
            "区域"=>"M2,5 V2.5 Q2,2 3,2 H5 M11,2 H13 Q14,2 14,3 V5 M2,11 V13 Q2,14 3,14 H5 M11,14 H13 Q14,14 14,13 V11",
            "麦克风"=>"M5.8,4.5 C5.8,1.5 10.2,1.5 10.2,4.5 V7.6 C10.2,10.7 5.8,10.7 5.8,7.6 Z M3.6,8 C3.6,13.6 12.4,13.6 12.4,8 M8,12.4 V14.6",
            "摄像头" or "相机"=>"M3,4 H9 Q10.5,4 10.5,5.5 V10.5 Q10.5,12 9,12 H3 Q1.5,12 1.5,10.5 V5.5 Q1.5,4 3,4 Z M10.5,7 L14.2,5 V11 L10.5,9",
            "系统声音"=>"M2,6.5 H4.6 L8.4,3.7 V12.3 L4.6,9.5 H2 Z M11,6 Q14.8,8 11,10",
            "标记"=>"M4.7,3.2 H11.3 Q12.8,3.2 12.8,4.7 V11.3 Q12.8,12.8 11.3,12.8 H4.7 Q3.2,12.8 3.2,11.3 V4.7 Q3.2,3.2 4.7,3.2 Z M6,6 H10 M6,8 H10 M6,10 H8",
            "播放"=>"M5,3.8 L12,8 L5,12.2 Z",
            "暂停"=>"M5.8,5 V11 M10.2,5 V11",
            "上"=>"M5.5,9.3 L8,6.7 L10.5,9.3",
            "下"=>"M5.5,6.7 L8,9.3 L10.5,6.7",
            "箭头"=>"M1,8 H15 M9,2 L15,8 L9,14",
            _=>"M3,3 L13,13 M3,13 L13,3"
        };
        var color=kind switch
        {
            "屏幕" or "窗口" or "相机" or "区域"=>Blue,
            "上" or "下" or "标记"=>Muted,
            "箭头"=>Contrast,
            _=>enabled?Ink:Muted
        };
        var grid=new Grid{Width=16,Height=16,VerticalAlignment=V.Center};
        Line Draw(string data,uint c,double thickness)
        {
            var path=(Line)XamlReader.Load($"<Path xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Data='{data}'/>");
            path.Stroke=Brush(c);
            path.StrokeThickness=thickness;
            path.StrokeLineJoin=PenLineJoin.Round;
            path.StrokeStartLineCap=path.StrokeEndLineCap=PenLineCap.Round;
            grid.Children.Add(path);
            return path;
        }
        var shape=Draw(line,color,kind=="暂停"?2:1.32);
        if(kind is "播放")shape.Fill=Brush(color);
        if(kind is "屏幕" or "相机" or "麦克风" or "系统声音" or "摄像头" or "标记")
            shape.Fill=new SolidColorBrush(Color.FromArgb(36,(byte)(color>>16),(byte)(color>>8),(byte)color));
        if(!enabled)
        {
            Draw("M2.6,2.6 L13.4,13.4",Paper,2.9);
            Draw("M2.6,2.6 L13.4,13.4",color,1.3);
        }
        return grid;
    }
    private StackPanel Dots()=>Row(1.7,Dot(2.35,Muted),Dot(2.35,Muted),Dot(2.35,Muted));

    [DllImport("user32")] static extern bool ReleaseCapture();
    [DllImport("user32")] static extern bool PostMessageW(nint h,int msg,nint wp,nint lp);
    private Grid Grip()
    {
        var a=Dot(1.7,Muted,13);
        var b=Dot(1.7,Muted,9);
        var g=new Grid{Width=22,Height=40,Background=new SolidColorBrush(Colors.Transparent)};
        var lines=Row(2.5,a,b);
        lines.Opacity=.7;
        lines.HorizontalAlignment=H.Center;
        g.Children.Add(lines);
        g.PointerEntered+=(_,_)=>{ a.Background=b.Background=Brush(Blue);a.Height=16;b.Height=12; };
        g.PointerExited+=(_,_)=>{ a.Background=b.Background=Brush(Muted);a.Height=13;b.Height=9; };
        g.PointerPressed+=(_,e)=>{
            if(!e.GetCurrentPoint(g).Properties.IsLeftButtonPressed)return;
            CloseMenu();ReleaseCapture();PostMessageW(barHandle,0xA1,2,0);e.Handled=true;
        };
        Hint(g,"拖动录制条");
        return g;
    }
    private static void Arrive(FrameworkElement c,double offset=4)
    {
        if(!Animate)return;
        var motion=new TranslateTransform{Y=offset};c.RenderTransform=motion;
        var animation=new Storyboard();
        void Add(DependencyObject target,string property,double from,double to)
        {
            var a=new DoubleAnimation{Duration=TimeSpan.FromMilliseconds(160),From=from,To=to,
                EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};
            Storyboard.SetTarget(a,target);Storyboard.SetTargetProperty(a,property);
            animation.Children.Add(a);
        }
        Add(motion,"Y",offset,0);Add(c,"Opacity",.55,1);animation.Begin();
    }
    private string ModeName=>cameraOnly?"相机":mode switch{CaptureKind.Window=>"窗口",CaptureKind.Region=>"区域",_=>"屏幕"};
    private void Roll(int direction)
    {
        if(!CanRecord)return;
        int index=((cameraOnly?3:(int)mode)+direction+4)%4;
        cameraOnly=index==3;
        if(!cameraOnly)mode=(CaptureKind)index;
        region=null;chosenWindow=0;
        CloseMenu();
        SetHomeContent(direction);
    }
    private void SetHomeContent(int direction=0)
    {
        var title=Row(8,Glyph(ModeName),Text(ModeName,13,Ink,true));
        var wheel=Key(title,"录制范围 · 点按或滚动切换",()=>Roll(1),62,40);
        wheel.Padding=new Thickness(10,0,0,0);
        var buttons=new StackPanel{VerticalAlignment=V.Center};
        buttons.Children.Add(Key(Glyph("上"),"上一种录制范围",()=>Roll(-1),28,20));
        buttons.Children.Add(Key(Glyph("下"),"下一种录制范围",()=>Roll(1),28,20));
        var modes=Row(0,wheel,buttons);
        modes.Margin=new Thickness(8,0,5,0);
        modes.PointerWheelChanged+=(_,e)=>{
            wheelDelta+=e.GetCurrentPoint(modes).Properties.MouseWheelDelta;
            if(Math.Abs(wheelDelta)>=100){Roll(-Math.Sign(wheelDelta));wheelDelta=0;}
            e.Handled=true;
        };
        var keys=Row(0,modes,new Border{Background=Brush(Hairline),Width=1,Height=20},
            Key(Glyph("麦克风",microphone),"麦克风",()=>InputMenu(true)),
            Key(Glyph("摄像头",cameraEnabled || cameraOnly),"摄像头",()=>CameraMenu()),
            Key(Glyph("系统声音",!cameraOnly && systemAudio),"系统声音",()=>InputMenu(false)),
            Key(Dots(),"录制设置 · 打开工程 · 导入视频",SettingsMenu));
        var plate=new Grid{Width=38,Height=38,CornerRadius=new CornerRadius(10.64,18.62,18.62,10.64),Background=Brush(Blue)};
        if(cameraOnly)plate.Children.Add(Glyph("箭头"));
        else
        {
            plate.Children.Add(new Border{Width=19,Height=19,CornerRadius=new CornerRadius(10),BorderBrush=Brush(Contrast),BorderThickness=new Thickness(1.6)});
            plate.Children.Add(Dot(10,Contrast));
        }
        var start=Key(plate,cameraOnly?"选择摄像头":"开始录制",BeginTake);
        start.Margin=new Thickness(8,0,0,0);
        keys.Children.Add(start);keys.Children.Add(Grip());
        SetPanel(keys,358,56);
        if(direction!=0)Arrive(title,direction*14);
    }
    private static string Clock(double value)
    {
        var t=TimeSpan.FromSeconds(value);
        return t.TotalHours>=1?$"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}":$"{t.Minutes:00}:{t.Seconds:00}";
    }
    private void LeadIn(int seconds)
    {
        var cancel=Key(Icon("\uE711",13),"取消倒计时    Esc",CancelStart,30,30);
        cancel.Background=Brush(Pale);cancel.CornerRadius=new CornerRadius(15);
        cancel.Margin=new Thickness(10,0,12,0);
        var title=new StackPanel{Width=110,Spacing=1,VerticalAlignment=V.Center};
        counter=Text("即将开始",13,Ink,true);title.Children.Add(counter);
        startHint=Text("回车跳过倒计时",11,Muted);title.Children.Add(startHint);
        var button=new Grid{Width=36,Height=36,CornerRadius=new CornerRadius(10),Background=Brush(Blue)};
        dial=new ProgressRing{Width=28,Height=28,MinHeight=0,MinWidth=0,IsIndeterminate=false,
            Minimum=0,Maximum=1,Value=1,Foreground=Brush(Contrast)};
        dial.Resources["ProgressRingMinHeight"]=0d;
        dial.Resources["ProgressRingMinWidth"]=0d;
        button.Children.Add(dial);
        var number=Text(seconds.ToString(),15,Contrast,true);
        number.HorizontalAlignment=H.Center;button.Children.Add(number);
        barStop=cancel;
        var skip=Key(button,"跳过倒计时    Enter",SkipCountdown,36,36);
        SetPanel(Row(0,cancel,title,skip,Grip()),224,48,true);
        countdownLabel=number;
        countdownSkip=skip;
    }
    private TextBlock countdownLabel=null!;
    private Button countdownSkip=null!;

    private void LiveControls(bool shrink=false)
    {
        var small=compact;
        int side=small?28:36;
        liveLamp=new Grid{Width=small?14:18,Height=small?14:18};
        var halo=new Border{CornerRadius=new CornerRadius(12),Background=Brush(Blue),Opacity=.13};
        liveLamp.Children.Add(halo);
        if(Animate)
        {
            var pulse=new DoubleAnimation{From=.06,To=.23,AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,
                Duration=TimeSpan.FromMilliseconds(850)};
            Storyboard.SetTarget(pulse,halo);
            Storyboard.SetTargetProperty(pulse,"Opacity");
            var breathing=new Storyboard{Children={pulse}};
            halo.Loaded+=(_,_)=>breathing.Begin();
            halo.Unloaded+=(_,_)=>breathing.Stop();
        }
        liveLamp.Children.Add(Dot(8,Blue));
        counter=Text(Clock(Elapsed),small?13:15,Ink,true);
        counter.FontFamily=AppFonts.Emphasis;
        var time=Row(small?5:9,liveLamp,counter);
        var clockKey=Key(new Viewbox{Child=time,Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly},
            small?"展开录制条":"收起录制条",()=>{
                if(busy)return;
                compact=!compact;
                CloseMenu();
                LiveControls(true);
            },small?70:90,small?30:36);
        clockKey.Margin=new Thickness(small?4:8,0,0,0);
        var row=Row(0,clockKey);
        barMark=Key(Glyph("标记"),"添加录制标记",AddMarker,36,36);
        if(!small)
        {
            var mic=Key(Glyph("麦克风",microphone),microphone?"麦克风已开启":"麦克风已关闭",LiveMenu,28,36);
            row.Children.Add(mic);row.Children.Add(barMark);
        }
        barPause=Key(Glyph("暂停"),"暂停录制",TogglePause,small?30:36,side);
        row.Children.Add(barPause);
        if(!small)row.Children.Add(Key(Dots(),"更多录制操作",LiveMenu,32,36));
        var stop=Dot(side,Blue);
        stop.CornerRadius=new CornerRadius(side*.28);
        var block=Dot(small?10:12,Contrast);
        block.CornerRadius=new CornerRadius(2.7);stop.Child=block;
        barStop=Key(stop,"停止录制",RequestStop,side,side);
        barStop.Margin=new Thickness(small?4:6,0,0,0);
        row.Children.Add(barStop);row.Children.Add(Grip());
        SetPanel(row,small?162:300,small?40:48,true,shrink?(small?14:-14):null);
        SetBarHints();
    }

    private void SetBarHints()
    {
        Hint(barStop,"停止录制"+(hotStop?"    Ctrl + Shift + S":""));
        Hint(barPause,(paused?"继续录制":"暂停录制")+(hotPause?"    Ctrl + Shift + P":""));
        Hint(barMark,$"添加录制标记  ·  已标记 {markers.Count} 处"+(hotMarker?"    Ctrl + Shift + M":""));
        barMark.IsEnabled=!paused;
        barPause.Content=Glyph(paused?"播放":"暂停");
        counter.Foreground=Brush(paused?Muted:Ink);
        liveLamp.Children[0].Visibility=paused?Visibility.Collapsed:Visibility.Visible;
        liveLamp.Children[1]=paused?Glyph("暂停"):Dot(8,Blue);
    }
    private void Saving()
    {
        var row=Row(12,new ProgressRing{IsIndeterminate=true,Width=22,Height=22,Foreground=Brush(Blue)},Text("正在保存录制…",13,Ink,true));
        row.HorizontalAlignment=H.Center;
        SetPanel(row,224,48,true);
    }
}
