using System.Diagnostics;
using System.Text.Json;
using DogSC.Core;

namespace DogSC;

internal static class Workspace
{
    private static readonly string SettingsFile=Path.Combine(Environment.GetEnvironmentVariable("DOGSC_TEST_HOME") ??
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DogSC","settings.json");
    public static string FFmpeg
    {
        get {
            var exe=Path.Combine(AppContext.BaseDirectory,"ffmpeg.exe");
            if(File.Exists(exe))return exe;
#if DEBUG
            return "ffmpeg.exe";
#else
            throw new FileNotFoundException("找不到 ffmpeg.exe。请解压完整的 DogSC 文件夹后再启动。");
#endif
        }
    }
    public static string Root {get;private set;} = DefaultDirectory();
    public static List<string> Recent {get;}=[];
    internal sealed record CapturePreferences(int Fps=30,int Countdown=3,bool Cursor=true,
        bool EditImmediately=true,bool Dark=false);
    internal static CapturePreferences Capture {get;private set;} = new();
    private sealed record Settings(string Root,string[] Recent,CapturePreferences? Capture=null);
    public static void SetCapture(CapturePreferences capture)
    {
        Capture=capture;
        SaveSettings();
    }
    private static string DefaultDirectory()
    {
        var parent=Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if(string.IsNullOrEmpty(parent))parent=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Path.Combine(parent,"DogSC");
    }
    public static void Initialize()
    {
        try {
            if(!File.Exists(SettingsFile))return;
            var settings=JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsFile));
            if(settings==null)return;
            if(!string.IsNullOrEmpty(settings.Root) && Path.IsPathFullyQualified(settings.Root)) Root=settings.Root;
            Recent.AddRange(settings.Recent.Where(File.Exists).Take(8));
            if(settings.Capture is { Fps:30 or 60, Countdown:0 or 3 or 5 } capture)Capture=capture;
        } catch(Exception ex) { Log(ex); }
    }
    public static void Log(Exception error)
    {
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
            File.AppendAllText(Path.ChangeExtension(SettingsFile,"log"),$"{DateTime.Now:u} {error}{Environment.NewLine}");
        } catch { Debug.WriteLine(error); }
    }
    public static void SetRoot(string root)
    {
        if(!Directory.Exists(root))throw new DirectoryNotFoundException("请选择可访问的文件夹。");
        CheckStorage(root);
        Root=root;
        SaveSettings();
    }
    public static void Remember(string file)
    {
        Recent.RemoveAll(s=>string.Equals(s,file,StringComparison.OrdinalIgnoreCase));
        Recent.Insert(0,file);
        if(Recent.Count>8)Recent.RemoveRange(8,Recent.Count-8);
        SaveSettings();
    }
    private static void SaveSettings()
    {
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
            File.WriteAllText(SettingsFile,JsonSerializer.Serialize(new Settings(Root,[..Recent],Capture)));
        } catch(Exception ex){Log(ex);}
    }
    public static string NewFolder(string prefix="录屏")
    {
        CheckStorage(Root);
        string name=prefix+" "+DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss");
        var path=Path.Combine(Root,name);
        for(int i=2;Directory.Exists(path);i++)path=Path.Combine(Root,$"{name} ({i})");
        Directory.CreateDirectory(path);
        return path;
    }
    private static void CheckStorage(string folder)
    {
        var path=Path.GetFullPath(folder);
        if(path.StartsWith(@"\\",StringComparison.Ordinal) || new DriveInfo(Path.GetPathRoot(path)!).DriveType==DriveType.Network)
            throw new IOException("请选择本机磁盘上的工程目录。");
    }
    public static async Task<Project> FinishAsync(string folder,IReadOnlyList<PointerSample> samples,
        bool interrupted,bool cameraOnly=false,int fps=30,bool showCursor=true)
    {
        string video=Path.Combine(folder,"video.mp4");
        if(interrupted && File.Exists(video) && new FileInfo(video).Length>0)
        {
            var readable=Path.Combine(folder,"recovered.mp4");
            var start=new ProcessStartInfo(FFmpeg){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,
                ArgumentList={"-nostdin","-loglevel","error","-n","-protocol_whitelist","file","-f","mov",
                    "-i",video,"-map","0:v:0","-map","0:a:0?","-c","copy",readable}
            };
            using var child=Process.Start(start)??throw new IOException("无法启动录屏恢复。");
            var read=child.StandardError.ReadToEndAsync();
            await child.WaitForExitAsync();
            var errors=await read;
            if(errors.Length>0) Log(new IOException(errors));
            if(File.Exists(readable) && new FileInfo(readable).Length>0)
            {
                try { await MediaImport.ProbeAsync(readable,FFmpeg); video=readable; }
                catch(InvalidDataException e){ Log(e); }
            }
        }
        var (duration,width,height,audio)=await MediaImport.ProbeAsync(video,FFmpeg);
        var project=Project.Create(Path.Combine(folder,"project.json"),video,duration,width,height,audio,samples);
        if (!cameraOnly && showCursor && project.Samples.Count > 0)
            project.SetVisuals(0, new VisualSettings { Cursor = CursorStyle.Arrow, CursorScale = 1.3, ClickPulse = true });
        project.ClearHistory();
        await Task.Run(project.Save);
        if(!cameraOnly && fps==60)
        {
            try { await File.WriteAllTextAsync(Path.Combine(folder,"capture-fps.txt"),"60"); }
            catch(Exception ex) { Log(ex); }
        }
        return project;
    }

    // Save the screen first. An unplugged webcam must not prevent editing the primary recording.
    public static async Task AttachCameraAsync(Project project,string cameraFile,double offset)
    {
        var (duration,width,height,audio)=await MediaImport.ProbeAsync(cameraFile,FFmpeg);
        if(audio)throw new InvalidDataException("摄像头轨道意外包含声音，已停止添加。");
        if(offset>=project.Duration)throw new InvalidDataException("摄像头启动前录屏已结束。");
        if(!project.SetOverlay(0,new OverlayMedia(cameraFile,duration,width,height,offset)))
            throw new InvalidDataException("无法关联摄像头素材。");
        try { await Task.Run(project.Save); }
        catch { project.Undo(); throw; }
        finally { project.ClearHistory(); }
    }
}
