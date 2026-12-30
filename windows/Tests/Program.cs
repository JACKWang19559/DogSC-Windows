using System.Diagnostics;
using System.Runtime.InteropServices;
using DogSC.Capture;
using DogSC.Core;

// An opaque, owned window is the only capture target. Neither input device is opened.
internal sealed class TestPattern : Form
{
    static readonly object LogLock = new();
    static string? logFile;
    static void Log(string text)
    {
        lock(LogLock)
        {
            if(logFile!=null) File.AppendAllText(logFile,$"{DateTime.Now:HH:mm:ss.fff} {text}{Environment.NewLine}");
            try { Console.WriteLine(text); }
            catch (IOException) { /* The launcher may have closed its output stream. */ }
        }
    }
    [DllImport("user32")] static extern bool SetWindowPos(nint h, nint insertAfter, int x,int y,int cx,int cy,uint flags);
    [DllImport("user32")] static extern nint MonitorFromWindow(nint h, uint flags);
    readonly System.Windows.Forms.Timer refresh = new() { Interval = 33 };
    readonly Font title = new("Segoe UI", 36, FontStyle.Bold);
    readonly Font label = new("Consolas", 25);
    readonly Stopwatch clock = new();
    readonly int seconds;
    readonly bool pause;
    readonly bool visuals;
    readonly string folder;
    readonly List<PointerSample> points = [];
    protected override bool ShowWithoutActivation => true;
    public TestPattern(string[] args)
    {
        seconds = args.Length > 0 ? int.Parse(args[0]) : 20;
        pause = args.Contains("--pause");
        visuals = args.Contains("--visuals");
        folder = Path.GetFullPath(Path.Combine("windows", "test-output", $"capture-{seconds}-{DateTime.Now:yyyyMMdd-HHmmss}"));
        Directory.CreateDirectory(folder);
        logFile = Path.Combine(folder,"record.log");
        Log($"PID {Environment.ProcessId} starting {seconds}s");
        Text = "DogSC · Capture Test";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(0,0);
        ClientSize = new Size(1920,1080);
        DoubleBuffered = true;
        refresh.Tick += (_,_) => Invalidate();
        Shown += async (_,_) => {
            SetWindowPos(Handle, 1, 0,0,1920,1080, 0x0010);
            refresh.Start();
            try { await Run(); }
            catch (Exception ex) { Log(ex.ToString()); Environment.ExitCode=1; }
            finally { refresh.Stop(); Close(); }
        };
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.Clear(Color.FromArgb(24,31,49));
        g.DrawString("DogSC / Windows",title,Brushes.White,110,100);
        double time=clock.Elapsed.TotalSeconds;
        g.DrawString($"{time:0000.000} s   /   {seconds} s",label,Brushes.LightSkyBlue,110,200);
        // The 24 cells encode the displayed millisecond clock. Decode them from
        // the saved video to detect timing errors even when recorder logs look normal.
        int millis=(int)(time*1000);
        for(int bit=0;bit<24;bit++)
            g.FillRectangle((millis & (1<<bit))!=0?Brushes.White:Brushes.Black,bit*80,800,80,32);
        for(int i=0;i<3;i++){
            float x=Width*(0.2f+0.3f*i),y=Height*0.5f;
            var active=Math.Abs((time%20)-(3+6*i))<0.55;
            g.FillEllipse(active?Brushes.OrangeRed:Brushes.CornflowerBlue,x-75,y-75,150,150);
            g.DrawString(((char)('A'+i)).ToString(),title,Brushes.White,x-23,y-35);
        }
        g.FillRectangle(Brushes.MediumTurquoise,(float)(time%6/6)*(Width-60),Height-160,60,45);
    }
    async Task Run()
    {
        await Task.Delay(600);
        string video=Path.Combine(folder,"video.mp4");
        var exe=Environment.GetEnvironmentVariable("DOGSC_FFMPEG")??"ffmpeg.exe";
        Log($"Target {Width}x{Height}, {folder}");
        await using var recorder = new RecorderSession();
        string? error=null;
        recorder.Failed += s=>{Interlocked.Exchange(ref error,s); Log("Capture failure: "+s);};
        await recorder.StartAsync(new CaptureRequest(CaptureKind.Window,Handle,MonitorFromWindow(Handle,2),0,0,Width,Height,false,false,video,exe));
        clock.Start();
        using var monitor = new System.Threading.Timer(_ =>
        {
            using var process = Process.GetCurrentProcess();
            Log($"recorded {recorder.Elapsed:F2}s | wall clock {clock.Elapsed.TotalSeconds:F2}s | {process.PrivateMemorySize64/1048576} MiB");
        },null,0,15000);
        int next=0;
        bool didPause=false;
        while (recorder.Elapsed<seconds && Volatile.Read(ref error)==null) {
            await Task.Delay(30);
            double t=recorder.Elapsed;
            if(next<3 && t>=3+next*6) { points.Add(new(t,0.2+0.3*next,0.5,true));next++; }
            if(pause && t>=5 && !didPause) {
                didPause=true; recorder.Pause();clock.Stop();var before=recorder.Elapsed;
                await Task.Delay(1600);
                if(Math.Abs(recorder.Elapsed-before)>0.1) throw new Exception("Pause clock advanced");
                recorder.Resume();clock.Start();
            }
        }
        clock.Stop();
        Log($"Finalizing at {recorder.Elapsed:F3}s");
        await recorder.StopAsync();
        if(error!=null)throw new Exception(error);
        Log($"Captured {clock.Elapsed.TotalSeconds:F3}s, {new FileInfo(video).Length} bytes");
#if !CAPTURE_ONLY
        if (seconds==20) {
            var project=Project.Create(Path.Combine(folder,"project.json"),video,20,1920,1080,false,points);
            if(visuals)project.SetVisuals(0, new VisualSettings
            {
                Cursor=CursorStyle.Halo, ClickPulse=true, Background=Backdrop.Ocean, Padding=.08,
                Radius=.05, Shadow=true, Tilt=9, Pitch=2, Motion=true,
                Masks=[new PrivacyMask(.045,.17,.34,.075,0,20)]
            });
            if (!project.Split(6)||!project.Split(12)||!project.Delete(1)||Math.Abs(project.TimelineDuration-14)>0.01)throw new Exception("Cut failure");
            project.Save();
            var copy=Project.Load(project.ProjectFile);
            if (Math.Abs(copy.SourceTimeAt(9)-15)>0.01) throw new Exception("Lost click after cut");
            await Exporter.ExportAsync(copy,Path.Combine(folder,"cut.mp4"),exe,null,CancellationToken.None);
            Log($"20s -> {copy.TimelineDuration}s, remap C: 15 -> 9");
        }
#endif
    }
    [STAThread] static void Main(string[] args) {
        if(args is ["--check-clock" or "--check-stress",string path,string seconds])
        {
            Environment.ExitCode=ClockVerification.Check(path,double.Parse(seconds,System.Globalization.CultureInfo.InvariantCulture),args[0]=="--check-stress").GetAwaiter().GetResult();
            return;
        }
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        AppDomain.CurrentDomain.UnhandledException += (_,e)=>Log($"Unhandled: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_,e)=>Log($"Unobserved task: {e.Exception}");
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        try { Application.Run(new TestPattern(args)); }
        catch (Exception e) { Log(e.ToString()); Environment.ExitCode = 1; }
        finally { Log($"Done, code {Environment.ExitCode}"); }
    }
}
