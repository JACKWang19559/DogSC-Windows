using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using DogSC.Capture;
using DogSC.Core;
using Windows.Graphics;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace DogSC;

public partial class App : Application
{
    private Studio? _studio;
    public App()
    {
        AppDomain.CurrentDomain.UnhandledException+=(_,args)=>{if(args.ExceptionObject is Exception e)Workspace.Log(e);};
        UnhandledException+=(_,args)=>Workspace.Log(args.Exception);
        InitializeComponent();
    }
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Workspace.Initialize();
        _studio=new Studio();
        _studio.Open();
    }
}

internal sealed partial class Studio
{
    private readonly Window window=new(){Title="DogSC"};
    private Window? recorderBar;
    private nint barHandle;
    private nint hwnd;
    private AppWindow appWindow=null!;
    private readonly Grid root=new(){Background=Ui.Brush(0xf5f5f6)};
    private OverlappedPresenter presenter=null!;
    private readonly Native.Subclass subclass;
    private EditorView? editor;
    private bool busy,recording,paused,closing;
    private RecorderSession? session;
    private CameraRecording? camera;
    private double cameraOffset;
    private string? cameraFault;
    private CancellationTokenSource? starting;
    private bool changingPause,stopRequested;
    private Workspace.CapturePreferences takeSettings=new();
    private double Elapsed=>session?.Elapsed??camera?.Elapsed??0;
    private MouseTrack? mouse;
    private string? projectFolder;
    private CaptureKind mode;
    private nint chosenMonitor,chosenWindow;
    private Native.Rect? region;
    private bool systemAudio=true,microphone;
    private bool hotStop,hotPause,hotMarker;
    private string? fault;
    private readonly DispatcherTimer clock=new(){Interval=TimeSpan.FromMilliseconds(200)};
    private readonly List<double> markers=[];
    private static readonly HashSet<Studio> studios=[];
    private static Studio? activeRecorder;
    private string? openProject;
    private bool CanRecord=>!busy && !recording && editor?.IsBusy!=true;
    private nint Owner=>barHandle==0?hwnd:barHandle;

    public Studio()
    {
        studios.Add(this);
        window.Content=root;
        hwnd=WindowNative.GetWindowHandle(window);
        appWindow=window.AppWindow;
        appWindow.SetIcon(Path.Combine(AppContext.BaseDirectory,"DogSC.ico"));
        presenter=(OverlappedPresenter)appWindow.Presenter;
        int dark=1;
        Native.DwmSetWindowAttribute(hwnd,20,ref dark,sizeof(int));
        if(AppWindowTitleBar.IsCustomizationSupported())
        {
            var title=appWindow.TitleBar;
            title.BackgroundColor=title.ButtonBackgroundColor=Ui.ColorOf(0x111318);
            title.ForegroundColor=title.ButtonForegroundColor=Colors.White;
            title.InactiveBackgroundColor=title.ButtonInactiveBackgroundColor=Ui.ColorOf(0x111318);
            title.InactiveForegroundColor=title.ButtonInactiveForegroundColor=Ui.ColorOf(0x9299aa);
        }
        subclass=HandleMessage;
        Native.SetWindowSubclass(hwnd,subclass,1,0);
        appWindow.Closing+=(sender,e)=>
        {
            if(closing)return;
            if(recording || busy || editor?.IsBusy==true)
            {
                e.Cancel=true;
                RequestStop();
                return;
            }
            if(editor!=null && !editor.TrySaveBeforeClose())
            {
                e.Cancel=true;
                return;
            }
        };
        window.Closed+=(_,_)=>{
            closing=true;
            studios.Remove(this);
            CloseBar();
            editor?.Dispose();
            RemoveHotkeys();
            Native.RemoveWindowSubclass(hwnd,subclass,1);
        };
        clock.Tick+=(_,_)=>UpdateTimer();
        chosenMonitor=Native.MonitorFromWindow(hwnd,2);
    }
    public void Open()
    {
        Home();
        var path=Environment.GetCommandLineArgs().Skip(1).FirstOrDefault();
        if(path!=null && Path.GetExtension(path).Equals(".json",StringComparison.OrdinalIgnoreCase))
            root.DispatcherQueue.TryEnqueue(async ()=>await LoadAsync(path));
    }
    private nint HandleMessage(nint h,uint msg,nint wp,nint lp,nuint id,nuint data)
    {
        if(msg==0x312 && wp==901 && (starting!=null || changingPause))
        {
            root.DispatcherQueue.TryEnqueue(RequestStop);
            return 0;
        }
        if(msg==0x312 && recording && !busy)
        {
            if(wp==901)root.DispatcherQueue.TryEnqueue(async ()=>await StopAsync());
            if(wp==902)root.DispatcherQueue.TryEnqueue(TogglePause);
            if(wp==903)root.DispatcherQueue.TryEnqueue(AddMarker);
            return 0;
        }
        var r=Native.DefSubclassProc(h,msg,wp,lp);
        if(msg==0x24 && editor!=null)
        {
            var dpi=Native.GetDpiForWindow(h)/96d;
            var info=System.Runtime.InteropServices.Marshal.PtrToStructure<Native.Minmax>(lp);
            var area=Native.Screen(Native.MonitorFromWindow(h,2)).Work;
            info.MinTrack.X=(int)Math.Min(980*dpi,Math.Min(area.Width,area.Height*1440d/942));
            info.MinTrack.Y=(int)Math.Min(610*dpi,Math.Min(area.Height,area.Width*942d/1440));
            System.Runtime.InteropServices.Marshal.StructureToPtr(info,lp,false);
        }
        return r;
    }
    private void SizeEditor()
    {
        var screen=Native.Screen(Native.MonitorFromWindow(Owner,2));
        var area=screen.Work;
        double scale=Math.Min(Native.Scale(screen.Handle),Math.Min(area.Width/1440d,area.Height/942d));
        if(presenter.State!=OverlappedPresenterState.Restored)presenter.Restore();
        presenter.IsResizable=presenter.IsMaximizable=true;
        int width=(int)Math.Round(1440*scale);
        int pixels=(int)Math.Round(942*scale);
        int y=area.Top+(area.Height-pixels)/2;
        appWindow.MoveAndResize(new RectInt32(area.Left+(area.Width-width)/2,y,width,pixels));
    }
    private void Show(UIElement view)
    {
        root.Children.Clear();
        root.Children.Add(view);
    }
    private void Home()
    {
        if(busy || recording)return;
        editor?.Dispose(); editor=null;openProject=null;
        window.Title="DogSC";
        root.Children.Clear();
        appWindow.Hide();
        Ready();
    }
    private async Task LoadAsync(string path)
    {
        if(!CanRecord)return;
        busy=true;
        try { var project=await MediaImport.OpenAsync(path,Workspace.FFmpeg); Edit(project); }
        catch(Exception e){await Error("无法打开工程",e);}
        finally {busy=false;}
    }
    private void Edit(Project project)
    {
        var existing=studios.FirstOrDefault(s=>string.Equals(s.openProject,project.ProjectFile,StringComparison.OrdinalIgnoreCase));
        if(existing!=null)
        {
            CloseBar();
            if(editor==null)window.Close();
            if(existing.presenter.State==OverlappedPresenterState.Minimized)existing.presenter.Restore();
            existing.window.Activate();
            return;
        }
        if(editor!=null)
        {
            var other=new Studio();
            try{other.Edit(project);}
            catch{other.window.Close();throw;}
            CloseBar();
            return;
        }
        var view=new EditorView(project,hwnd,Workspace.FFmpeg,Home){ToggleRecorder=ToggleRecorder};
        Workspace.Remember(project.ProjectFile);
        editor=view;
        SizeEditor();
        window.Title=$"{project.Name}  ·  DogSC";
        Show(view);
        openProject=project.ProjectFile;
        window.ExtendsContentIntoTitleBar=true;
        presenter.SetBorderAndTitleBar(true,false);
        if(view.TitleHandle!=null)window.SetTitleBar(view.TitleHandle);
        CloseBar();
        window.Activate();
    }
    private async Task SelectVideos()
    {
        if(!CanRecord)return;
        busy=true;
        try
        {
            var paths=await EditorView.PickMediaAsync(Owner, projects:false);
            if(paths.Length==0)return;
            shortcut?.AppWindow.Hide();
            var importing=Ui.Row(10,new ProgressRing{Width=22,Height=22,IsIndeterminate=true,Foreground=Ui.Brush(Blue)},Text("正在导入视频…",13,Ink,true));
            importing.HorizontalAlignment=HorizontalAlignment.Center;
            SetPanel(importing,224,48,true);
            var folder=Workspace.NewFolder("剪辑");
            var project=await MediaImport.CreateAsync(Path.Combine(folder,"project.json"),paths,Workspace.FFmpeg);
            Edit(project);
        }
        catch(Exception e){Ready();await Error("导入视频失败",e);}
        finally
        {
            busy=false;
        }
    }
    private async Task SelectProject()
    {
        if(!CanRecord)return;
        busy=true;
        try
        {
            var dialog=new FileOpenPicker { SuggestedStartLocation=PickerLocationId.VideosLibrary,ViewMode=PickerViewMode.List };
            dialog.FileTypeFilter.Add(".json");
            InitializeWithWindow.Initialize(dialog,Owner);
            var item=await dialog.PickSingleFileAsync();
            busy=false;
            if(item!=null)await LoadAsync(item.Path);
        }catch(Exception e){await Error("打开工程失败",e);}
        finally{busy=false;}
    }
    private async Task SelectStorage()
    {
        if(!CanRecord)return;
        busy=true;
        try
        {
            var picker=new FolderPicker { SuggestedStartLocation=PickerLocationId.VideosLibrary };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker,Owner);
            var dir=await picker.PickSingleFolderAsync();
            if(dir!=null)Workspace.SetRoot(dir.Path);
            busy=false;
            if(recorderBar!=null)QualityMenu();
        }catch(Exception e){await Error("保存目录不可用",e);}
        finally{busy=false;}
    }
    private Task Error(string title,Exception error)
    {
        Workspace.Log(error);
        MessageBoxW(Owner,error.Message,title,0x30);
        return Task.CompletedTask;
    }

    private async Task<bool> PickRegion()
    {
        var monitor=Native.Screen(chosenMonitor);
        recorderBar!.AppWindow.Hide();shortcut?.AppWindow.Hide();
        try
        {
            var picked=await RegionSelector.Pick(monitor);
            if(picked==null)return false;
            region=picked;
            return true;
        }
        finally { recorderBar?.Activate();shortcut?.AppWindow.Show(false); }
    }
    private void RequestStop()
    {
        if(starting!=null)CancelStart();
        else if(changingPause)stopRequested=true;
        else if(recording && !busy)_=StopAsync();
    }
    private void CancelStart()
    {
        starting?.Cancel();
        if(recorderBar==null)return;
        barStop.IsEnabled=false;
        counter.Text="取消中";
    }
    private async Task StartAsync()
    {
        if(!CanRecord || activeRecorder!=null)return;
        busy=true;
        activeRecorder=this;
        takeSettings=Workspace.Capture;
        using var startup=new CancellationTokenSource();
        var token=startup.Token;
        bool screenStarted=false;
        try
        {
            if(!cameraOnly && mode==CaptureKind.Region && !await PickRegion())return;
            var device=selectedCamera;
            if((cameraOnly || cameraEnabled) && device==null)throw new InvalidOperationException("请选择摄像头，或关闭摄像头后录制屏幕。");
            var ffmpeg=Workspace.FFmpeg;
            projectFolder=Workspace.NewFolder(cameraOnly?"摄像头":"录屏");
            cameraFault=fault=null;paused=stopRequested=false;markers.Clear();cameraOffset=0;
            CaptureRequest? request=null;
            if(!cameraOnly)
            {
                var target=mode==CaptureKind.Window ?
                    Native.Windows().FirstOrDefault(t=>t.Handle==chosenWindow)??throw new InvalidOperationException("请先选择一个可见窗口。"):
                    Native.Screen(chosenMonitor);
                var r=mode==CaptureKind.Region?region!.Value:target.Area;
                request=new CaptureRequest(mode,mode==CaptureKind.Window?chosenWindow:0,
                    mode==CaptureKind.Window?Native.MonitorFromWindow(chosenWindow,2):chosenMonitor,
                    r.Left,r.Top,r.Width,r.Height,systemAudio,microphone,Path.Combine(projectFolder,"video.mp4"),ffmpeg);
            }
            shortcut?.AppWindow.Hide();
            if(!cameraOnly && !Native.SetWindowDisplayAffinity(barHandle,0x11))
                throw new InvalidOperationException("无法从录屏中隐藏控制条，请检查 Windows 桌面合成是否正常。");
            starting=startup;
            hotStop=Native.RegisterHotKey(hwnd,901,0x4006,0x53);
            hotPause=Native.RegisterHotKey(hwnd,902,0x4006,0x50);
            hotMarker=Native.RegisterHotKey(hwnd,903,0x4006,0x4D);
            await Countdown(token);
            if(!cameraOnly && mode==CaptureKind.Window)Native.SetForegroundWindow(chosenWindow);
            if(cameraEnabled || cameraOnly)
            {
                counter.Text="启用相机";
                var webcam=camera=new CameraRecording();
                webcam.Failed+=msg=>root.DispatcherQueue.TryEnqueue(()=>{
                    if(camera!=webcam)return;
                    cameraFault=msg;
                    if(recording)RequestStop();
                });
                await webcam.PrepareAsync(device!,projectFolder,cameraOnly,microphone,token);
                if(cameraFault!=null)throw new IOException(cameraFault);
            }
            counter.Text="启动中";
            if(request!=null)
            {
                var recorder=session=new RecorderSession();
                recorder.Failed+=msg=>root.DispatcherQueue.TryEnqueue(()=>{
                    if(session!=recorder)return;
                    fault=msg;
                    if(recording)RequestStop();
                });
                token.ThrowIfCancellationRequested();
                await recorder.StartAsync(request,takeSettings.Fps);
                screenStarted=true;
                token.ThrowIfCancellationRequested();
                if(takeSettings.Cursor)mouse=new MouseTrack(recorder,barHandle,request.Window);
            }
            if(camera!=null)
            {
                if(cameraFault!=null)throw new IOException(cameraFault);
                // The camera was prepared before the first screen frame. Take a midpoint on
                // the screen clock across its short start call, not across device discovery.
                var before=session?.Elapsed??0;
                await camera.StartAsync(token);
                cameraOffset=(before+(session?.Elapsed??0))/2;
            }
            token.ThrowIfCancellationRequested();
            if(cameraFault!=null)throw new IOException(cameraFault);
            if(fault!=null)throw new IOException(fault);
            recording=true;
            LiveControls();
            UpdateTimer();
            clock.Start();
        }
        catch(Exception ex)
        {
            var cancelled=token.IsCancellationRequested;
            await ResetRecording(discardCamera:true,discardScreen:screenStarted);
            Ready();
            if(!cancelled)await Error("无法开始录制",ex is TimeoutException
                ?new IOException("录制设备启动超时，请检查设备是否已连接或正被其他应用占用。",ex):ex);
        }
        finally { starting=null;busy=false;if(!recording)activeRecorder=null; }
    }
    private void RemoveHotkeys()
    {
        if(hotStop)Native.UnregisterHotKey(hwnd,901);
        if(hotPause)Native.UnregisterHotKey(hwnd,902);
        if(hotMarker)Native.UnregisterHotKey(hwnd,903);
        hotStop=hotPause=hotMarker=false;
    }
    private async Task ResetRecording(bool discardCamera=false,bool discardScreen=false)
    {
        clock.Stop();
        RemoveHotkeys();
        mouse?.Dispose();mouse=null;
        var old=session;
        session=null;
        var webcam=camera;
        camera=null;
        recording=paused=false;
        var screenClose=old?.DisposeAsync()??ValueTask.CompletedTask;
        if(webcam!=null)await webcam.DisposeAsync();
        try {await screenClose;} catch(Exception e){Workspace.Log(e);}
        if(activeRecorder==this)activeRecorder=null;
        if(projectFolder!=null && Directory.Exists(projectFolder))
        {
            // A cancelled startup has no take. Only remove files known to have been
            // created by this attempt, never an existing camera path or completed take.
            if(discardCamera && webcam?.FilePath is {} path)Discard(path);
            if(discardScreen)
            {
                Discard(Path.Combine(projectFolder,"video.mp4"));
                if(systemAudio && microphone)
                    foreach(var file in new[]{"video.system.m4a","video.mic.m4a"})
                        Discard(Path.Combine(projectFolder,file));
            }
            try{ Directory.Delete(projectFolder,recursive:false); } catch(IOException){}catch(UnauthorizedAccessException){}
        }
        projectFolder=null;
        static void Discard(string path)
        {
            try {File.Delete(path);}catch(Exception e){Workspace.Log(e);}
        }
    }
    private async Task StopAsync()
    {
        if(!recording || busy)return;
        busy=true;
        clock.Stop();RemoveHotkeys();
        mouse?.Dispose();
        CloseMenu();Saving();
        var folder=projectFolder!;
        try
        {
            // Issue both stop requests before either encoder can begin remuxing its file.
            var screenStop=session?.StopAsync()??Task.CompletedTask;
            if(camera!=null)
            {
                try { await camera.StopAsync(); }
                catch(Exception ex){ Workspace.Log(ex); cameraFault??=ex.Message; }
            }
            if(cameraOnly)fault??=cameraFault;
            try { await screenStop; }
            catch(Exception ex)
            {
                // The encoder may have committed playable fragments before an interruption.
                Workspace.Log(ex);
                fault??=ex.Message;
            }
            var project=await Workspace.FinishAsync(folder,mouse?.Samples??[],fault!=null,cameraOnly,takeSettings.Fps,takeSettings.Cursor);
            if(!cameraOnly && cameraFault==null && camera?.FilePath is {} path)
            {
                try { await Workspace.AttachCameraAsync(project,path,cameraOffset); }
                catch(Exception ex){ Workspace.Log(ex); cameraFault=ex.Message; }
            }
            if(markers.Count>0)
                await File.WriteAllTextAsync(Path.Combine(folder,"markers.json"),System.Text.Json.JsonSerializer.Serialize(markers));
            await ResetRecording();
            if(takeSettings.EditImmediately)Edit(project);
            else
            {
                Workspace.Remember(project.ProjectFile);
                Ready();
                SavedMenu(project);
            }
            if(!cameraOnly && cameraFault!=null)
                await Error("已保留录屏，未添加摄像头画面",
                    new IOException($"摄像头录制未能正常完成。{cameraFault}\n文件保存在 {folder}"+
                        (fault!=null?$"\n录屏也提前结束。{fault}":"")));
            else if(fault!=null)
                await Error("录制提前结束，已恢复可读取的内容",
                    new IOException($"已保留 {project.Duration:0.0} 秒画面。请检查结尾后再导出。\n{fault}"));
        }
        catch(Exception ex)
        {
            await ResetRecording();
            Ready();
            var detail=fault==null?ex.Message:$"{fault}\n{ex.Message}";
            await Error("录制未能正常完成",new IOException(detail+(Directory.Exists(folder)?$"\n文件保存在 {folder}":""),ex));
        }
        finally {busy=false;}
    }
    private async void TogglePause()
    {
        if(busy || !recording)return;
        busy=changingPause=true;
        barPause.IsEnabled=barMark.IsEnabled=false;
        try {
            if(paused)session?.Resume();else session?.Pause();
            paused=!paused;
            if(mouse!=null)mouse.Paused=paused;
            if(camera!=null)
            {
                try { await camera.SetPausedAsync(paused); }
                catch(Exception ex){ cameraFault=ex.Message;stopRequested=true;return; }
            }
            CloseMenu();
            SetBarHints();
        }
        catch(Exception ex){fault=ex.Message;stopRequested=true;}
        finally
        {
            busy=changingPause=false;
            barPause.IsEnabled=true;
            barMark.IsEnabled=!paused;
            if(stopRequested)await StopAsync();
        }
    }
    private void AddMarker()
    {
        if(busy || paused || !recording)return;
        markers.Add(Elapsed);
        SetBarHints();
        Arrive(barMark,-6);
    }
    private void UpdateTimer()
    {
        counter.Text=Clock(Elapsed);
    }
}
