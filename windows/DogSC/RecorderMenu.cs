using DogSC.Capture;
using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;
using static DogSC.Ui;
using H=Microsoft.UI.Xaml.HorizontalAlignment;
using V=Microsoft.UI.Xaml.VerticalAlignment;

namespace DogSC;

internal sealed partial class Studio
{
    private void CloseMenu()
    {
        var old=menu;menu=null;
        if(mouse!=null)mouse.Menu=0;
        old?.Close();
        if(recorderBar!=null && !recording && starting==null)shortcut?.AppWindow.Show(false);
    }
    private Button Command(string label,string glyph,Action click,string? detail=null,bool selected=false)
    {
        var caption=Text(label,13,selected?Blue:Ink,selected);
        var left=new Grid{ColumnSpacing=10};
        left.ColumnDefinitions.Add(new(){Width=new GridLength(17)});
        left.ColumnDefinitions.Add(new());
        left.Children.Add(Icon(glyph,14,selected?Blue:Muted));Grid.SetColumn(caption,1);
        left.Children.Add(caption);
        var row=Spread(left,detail!=null?Row(8,Text(detail,12,Muted),Icon("\uE76C",10,Muted)):
            Icon(selected?"\uE73E":"",12,Blue));
        var b=Key(row,label,click,double.NaN,36);
        b.HorizontalAlignment=H.Stretch;
        b.HorizontalContentAlignment=H.Stretch;
        b.Padding=new Thickness(5,0,5,0);
        return b;
    }
    private Border Separator()=>new(){Background=Brush(Hairline),Height=1,Margin=new Thickness(0,7,0,7)};
    private void Popup(string title,IEnumerable<FrameworkElement> items,int width=312,Action? back=null)
    {
        if(recorderBar==null)return;
        shortcut?.AppWindow.Hide();
        var w=menu??=Floating("DogSC · 菜单",true);
        if(recording && !cameraOnly && !Native.SetWindowDisplayAffinity(WindowNative.GetWindowHandle(w),0x11))
        { CloseMenu();return; }
        if(mouse!=null)mouse.Menu=WindowNative.GetWindowHandle(w);
        var close=Key(Icon("\uE711",11,Muted),"关闭",CloseMenu,24,24);
        close.Background=Brush(Pale);close.CornerRadius=new CornerRadius(12);
        var heading=Text(title,14,Ink,true);
        var header=Spread(back==null?heading:Row(5,Key(Icon("\uE72B"),"返回",back,26,26),heading),close);
        header.Margin=new Thickness(0,0,0,9);
        var column=new StackPanel{Padding=new Thickness(20,16,20,16),Spacing=2,Width=width};
        column.Children.Add(header);
        foreach(var child in items)column.Children.Add(child);
        var scroll=new ScrollViewer{Content=column,HorizontalScrollMode=ScrollMode.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var surface=Surface(scroll);
        column.RequestedTheme=BarTheme;
        column.Measure(new Windows.Foundation.Size(width,double.PositiveInfinity));
        var screen=Native.Screen(Native.MonitorFromWindow(barHandle,2));
        menuWidth=width;menuHeight=Math.Min((int)Math.Ceiling(column.DesiredSize.Height),(int)(screen.Work.Height/panelScale)-12);
        if(w.Content==null)
        {
            w.AppWindow.Closing+=(_,e)=>{
                if(menu!=w)return;
                e.Cancel=true;
                root.DispatcherQueue.TryEnqueue(()=>{if(menu==w)CloseMenu();});
            };
            w.Activated+=(_,e)=>{
                if(e.WindowActivationState==WindowActivationState.Deactivated && menu==w)
                    root.DispatcherQueue.TryEnqueue(()=>{if(menu==w)CloseMenu();});
            };
        }
        w.Content=surface;
        AlignAuxiliary();w.Activate();
        surface.Focus(FocusState.Programmatic);
        Arrive(column);
    }
    private void InputMenu(bool mic)
    {
        if(!CanRecord)return;
        var active=mic?microphone:systemAudio;
        var label=mic?"麦克风":"系统声音";
        void Set(bool value)
        {
            if(mic)microphone=value;else systemAudio=value;
            CloseMenu();SetHomeContent();
        }
        if(!mic && cameraOnly)
        {
            Popup(label,[Text("仅录相机时，可使用麦克风录音。",12,Muted)]);
            return;
        }
        Popup(label,[
            Command("关闭",mic?"\uEC54":"\uE74F",()=>Set(false),selected:!active),
            Command(mic?"默认麦克风":"默认播放设备",mic?"\uE720":"\uE767",()=>Set(true),selected:active)
        ]);
    }
    private async void CameraMenu(bool start=false)
    {
        if(!CanRecord)return;
        Popup("摄像头",[Text("正在查找摄像头…",12,Muted)]);
        var opened=menu?.Content;
        var items=new List<FrameworkElement>();
        if(!cameraOnly)items.Add(Command("关闭","\uEA14",()=>{
            selectedCamera=null;cameraEnabled=false;CloseMenu();SetHomeContent();
        },selected:!cameraEnabled));
        try
        {
            var devices=await CameraDevice.ListAsync();
            if(menu?.Content!=opened || !CanRecord)return;
            if(devices.Length==0)items.Add(Text("没有可用的摄像头，请连接设备后重试。",12,Muted));
            foreach(var item in devices)
            {
                items.Add(Command(item.Name,"\uE714",()=>{
                    selectedCamera=item;
                    cameraEnabled=!cameraOnly;
                    CloseMenu();SetHomeContent();
                    if(start)BeginTake();
                },selected:item.Id==selectedCamera?.Id));
            }
        }
        catch(Exception ex)
        {
            Workspace.Log(ex);
            if(menu?.Content!=opened)return;
            items.Add(Text("无法读取设备，请检查 Windows 摄像头权限。",12,Muted));
        }
        items.Add(Command("刷新设备","\uE72C",()=>CameraMenu(start)));
        Popup(start?"选择摄像头并开始录制":"摄像头",items);
    }
    private void BeginTake()
    {
        if(!CanRecord)return;
        if(activeRecorder!=null){activeRecorder.recorderBar?.Activate();return;}
        if(editor!=null && !editor.TrySaveBeforeClose())return;
        if(cameraOnly && selectedCamera==null){CameraMenu(true);return;}
        if(!cameraOnly && mode==CaptureKind.Window)
        {
            var items=new List<FrameworkElement>();
            foreach(var target in Native.Windows())
            {
                items.Add(Command(target.Name,"\uE8A7",()=>{
                    if(!CanRecord || activeRecorder!=null)return;
                    chosenWindow=target.Handle;
                    CloseMenu();_=StartAsync();
                }));
            }
            if(items.Count==0)items.Add(Text("请打开要录制的窗口，并保持可见。",12,Muted));
            items.Add(Separator());items.Add(Command("刷新窗口","\uE72C",BeginTake));
            Popup("选择要录制的窗口",items,384);
            return;
        }
        if(!cameraOnly)
        {
            var displays=Native.Screens();
            if(displays.Count>1)
            {
                var items=displays.Select(display=>Command(display.Name,"\uE7F4",()=>{
                    chosenMonitor=display.Handle;
                    CloseMenu();_=StartAsync();
                },selected:display.Handle==chosenMonitor));
                Popup(mode==CaptureKind.Region?"选择框选区域所在的显示器":"选择要录制的显示器",items,324);
                return;
            }
            if(displays.Count==1)chosenMonitor=displays[0].Handle;
        }
        CloseMenu();_=StartAsync();
    }
    private void ProjectsMenu()
    {
        if(!CanRecord)return;
        var items=new List<FrameworkElement>{
            Command("打开工程…","\uE8B7",()=>{CloseMenu();_=SelectProject();}),
            Command("导入视频…","\uE8E5",()=>{CloseMenu();_=SelectVideos();})
        };
        if(Workspace.Recent.Count>0)
        {
            items.Add(Separator());
            items.Add(Text("最近工程",12,Muted,true));
            foreach(var path in Workspace.Recent)
            {
                var name=Path.GetFileName(Path.GetDirectoryName(path))??path;
                var button=Command(name,"\uE8E4",()=>{CloseMenu();_=LoadAsync(path);});
                Hint(button,path);items.Add(button);
            }
        }
        Popup("工程",items,350,SettingsMenu);
    }
    private void QualityMenu()
    {
        if(!CanRecord)return;
        var items=new List<FrameworkElement>{
            Command("保存目录","\uE8B7",()=>{CloseMenu();_=SelectStorage();},"更改"),
            new TextBlock{FontFamily=AppFonts.Text,Text=Workspace.Root,FontSize=12,Foreground=Brush(Muted),TextWrapping=TextWrapping.Wrap},
            Separator(),
            Text(cameraOnly?"摄像头 · H.264":"按原始分辨率录制 · H.264",13,Ink,true)
        };
        if(!cameraOnly)
        {
            items.Add(new TextBlock{FontFamily=AppFonts.Text,Text="帧率为目标值。录制 4K 屏幕时，选择 30 fps 可降低显卡负载。",
                FontSize=12,Foreground=Brush(Muted),TextWrapping=TextWrapping.Wrap});
            if(mode!=CaptureKind.Window)
            {
                items.Add(Separator());items.Add(Text("录制显示器",12,Muted,true));
                foreach(var display in Native.Screens())
                    items.Add(Command(display.Name,"\uE7F4",()=>{
                        chosenMonitor=display.Handle;region=null;QualityMenu();
                    },selected:chosenMonitor==display.Handle));
            }
        }
        Popup("文件与画质",items,324,SettingsMenu);
    }
    private Border Choices((string label,Action click)[] choices,int active,int width)
    {
        var row=Row(1);
        for(int i=0;i<choices.Length;i++)
        {
            var (label,action)=choices[i];
            var b=Key(Text(label,12,i==active?Ink:Muted,true),label,action,width,28);
            b.CornerRadius=new CornerRadius(7);
            if(i==active)b.Background=Brush(Paper);
            row.Children.Add(b);
        }
        return new Border{Child=row,Padding=new Thickness(2),Background=Brush(Pale),CornerRadius=new CornerRadius(9)};
    }
    private Grid Switch(string label,bool value,Action action)
    {
        var pill=new Border{Width=31,Height=18,Background=Brush(value?Blue:0xbdbdc2),CornerRadius=new CornerRadius(10),Padding=new Thickness(2)};
        var thumb=Dot(14,0xffffff);thumb.HorizontalAlignment=value?H.Right:H.Left;pill.Child=thumb;
        var row=Spread(Text(label),Key(pill,label+(value?" · 已开启":" · 已关闭"),action,32,32));
        row.Height=34;return row;
    }
    private void SettingsMenu()
    {
        if(!CanRecord)return;
        var prefs=Workspace.Capture;
        void Set(Workspace.CapturePreferences updated)
        {
            Workspace.SetCapture(updated);
            if(prefs.Dark!=updated.Dark){SetHomeContent();Shortcut();}
            SettingsMenu();
        }
        var delay=Choices([("关闭",()=>Set(prefs with{Countdown=0})),("3 秒",()=>Set(prefs with{Countdown=3})),
            ("5 秒",()=>Set(prefs with{Countdown=5}))],prefs.Countdown==0?0:prefs.Countdown==3?1:2,48);
        var items=new List<FrameworkElement>{
            Command("文件与画质","\uE8B7",QualityMenu,"H.264"),
            Command("工程与视频","\uE8B9",ProjectsMenu,"打开 · 导入"),
            Separator(),Spread(Text("倒计时"),delay)
        };
        if(!cameraOnly)
        {
            var frameChoice=Choices([("30 fps",()=>Set(prefs with{Fps=30})),("60 fps",()=>Set(prefs with{Fps=60}))],prefs.Fps==30?0:1,60);
            var frames=new StackPanel();frames.Children.Add(Text("帧率"));
            if(mode==CaptureKind.Screen && Native.Screens().FirstOrDefault(d=>d.Handle==chosenMonitor) is {} display)
            {
                var mb=RecorderSession.TargetBitrate(display.Area.Width,display.Area.Height,prefs.Fps)*60d/8e6;
                frames.Children.Add(Text($"按整屏约 {mb:0.#} MB/分钟",10,Muted));
            }
            var frameRow=Spread(frames,frameChoice);frameRow.Margin=new Thickness(0,5,0,2);items.Add(frameRow);
            items.Add(Switch("显示鼠标与点击",prefs.Cursor,()=>Set(prefs with{Cursor=!prefs.Cursor})));
        }
        items.Add(Switch("录完直接进入剪辑台",prefs.EditImmediately,()=>Set(prefs with{EditImmediately=!prefs.EditImmediately})));
        items.Add(Separator());
        var toggle=Key(Icon(prefs.Dark?"\uE708":"\uE706",16),"切换录制条外观",()=>Set(prefs with{Dark=!prefs.Dark}),30,30);
        var quit=Key(Row(6,Icon("\uE7E8"),Text(editor==null?"退出 DogSC":"隐藏录制条",13,Ink,true)),"关闭录制条",Dismiss,115,32);
        quit.Background=Brush(Pale);
        items.Add(Spread(Row(5,toggle,Key(Row(5,Icon("\uE76B",10),Text("主页",13,Ink,true)),"返回录制条",CloseMenu,56,32)),quit));
        items.Add(Text("本软件使用了 MiSans 字体",11,Muted));
        Popup("录制设置",items);
    }
    private void LiveMenu()
    {
        if(!recording || busy)return;
        string details=(microphone?"麦克风开":"麦克风关")+(cameraOnly?"":$"   ·   系统音{(systemAudio?"开":"关")}   ·   {takeSettings.Fps} fps");
        var items=new List<FrameworkElement>{
            Text(details,12,Muted),Separator(),
            Command(paused?"继续录制":"暂停录制",paused?"\uE768":"\uE769",TogglePause,hotPause?"Ctrl+Shift+P":""),
        };
        if(!paused)items.Add(Command($"添加标记 ({markers.Count})","\uE8A4",()=>{CloseMenu();AddMarker();},hotMarker?"Ctrl+Shift+M":""));
        items.Add(Command("停止录制","\uE71A",RequestStop,hotStop?"Ctrl+Shift+S":""));
        Popup(ModeName+(cameraEnabled?"和摄像头":"")+"录制",items);
    }
    private void SavedMenu(Project project)
    {
        Popup("录制已保存",[
            Text(project.Name+"   ·   "+Clock(project.Duration),12,Muted),
            Command("进入剪辑台","\uE70F",()=>Edit(project)),
            Command("继续录制","\uE714",CloseMenu)
        ]);
    }
}
