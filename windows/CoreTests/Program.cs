using System.Diagnostics;
using System.Runtime.InteropServices;
using DogSC.Core;

// Standalone regression suite. Generates only synthetic video and test tones, never captures the desktop.
var ffmpeg = args.FirstOrDefault() ?? "ffmpeg";
if (args.Length > 1 && args[0] is "exec" or "--print" &&
    Environment.GetEnvironmentVariable("DOGSC_MCP_SESSION") is { Length: 32 })
{
    await AssistantEditTurnTests.RunFixtureAsync(args);
    return;
}
if (args is ["--cli-echo"])
{
    Console.InputEncoding = Console.OutputEncoding = new System.Text.UTF8Encoding(false);
    Console.Write(await Console.In.ReadToEndAsync());
    return;
}
if (args is ["--cli-wait"]) { await Task.Delay(15000); return; }
if (args is ["--detect-assistants"] or ["--live-codex-once"])
{
    await AssistantCliTests.ProbeAsync(args[0] == "--live-codex-once");
    return;
}
if (args is ["--assistant"])
{
    var folder = Directory.CreateTempSubdirectory("DogSC-assistant-tests-");
    try { await AssistantTests.RunAsync(folder.FullName); }
    finally { folder.Delete(true); }
    Console.WriteLine("PASS assistant tests");
    return;
}
if (args.Contains("--sync")) { await SyncTest.Run(ffmpeg); return; }
foreach (var (x,y,w,h) in new[] { (-1920,-80,1920,1080), (0,0,2880,1620), (120,100,640,480) })
{
    var frame = (x,y,w,h);
    PointerSample? Click(int a,int b,bool toolbar=false,bool visible=true) =>
        PointerMapper.Map(3,a,b,true,frame,toolbar,visible);
    Check(Click(x,y) is {X:0, Y:0, Click:true} && Click(x+w/2,y+h/2) is {X:.5, Y:.5}, "Click center");
    Check(Click(x+w-1,y+h-1) is {X:>0.99,Y:>0.99} && Click(x+w,y)==null && Click(x,y-1)==null,"Frame edges");
    Check(Click(x,y,true)==null && Click(x,y,false,false)==null,"Ignore toolbar and occluding window");
}
Console.WriteLine("PASS pointer coordinates for negative origins, physical pixels, region edges and excluded clicks");
var temp = Directory.CreateTempSubdirectory("DogSC-Core-");
try
{
    DecorationTests.Run();
    TitleTests.Run(temp.CreateSubdirectory("标题").FullName);
    await ExportOptionsTests.RunAsync(temp.CreateSubdirectory("导出选项").FullName, ffmpeg);
    TimelineTests.Run(temp.CreateSubdirectory("时间线").FullName);
    CaptionTests.Run(temp.CreateSubdirectory("字幕").FullName);
    await AssistantTests.RunAsync(temp.CreateSubdirectory("智能建议").FullName);
    await CaptionRenderTests.RunAsync(temp.CreateSubdirectory("字幕渲染").FullName, ffmpeg);
    int speech = Array.IndexOf(args, "--speech");
    if (speech >= 0) await SpeechTests.RunAsync(temp.CreateSubdirectory("语音").FullName, ffmpeg, args[speech + 1]);
    await VisualExportTests.RunAsync(temp.CreateSubdirectory("画面效果").FullName, ffmpeg);
    await VisualSettingsTests.RunAsync(temp.CreateSubdirectory("叠加素材").FullName, ffmpeg);
    await ExportTimelineTests.RunAsync(temp.CreateSubdirectory("多段导出").FullName, ffmpeg);
    await ImportTests.RunAsync(temp.CreateSubdirectory("多次导入").FullName, ffmpeg);
    var folder = temp.CreateSubdirectory("录制 1").FullName;
    var video = Path.Combine(folder, "video.mp4");
    var json = Path.Combine(folder, "project.json");
    const int width = 320, height = 180;
    await Run("-f", "lavfi", "-i",
        "color=red:s=320x180:r=30:d=2[r];color=green:s=320x180:r=30:d=2[g];" +
        "color=blue:s=320x180:r=30:d=2[b];[r][g][b]concat=n=3:v=1:a=0," +
        "drawbox=x=74:y=84:w=12:h=12:c=white:t=fill",
        "-f", "lavfi", "-i", "sine=f=440:d=2[a];sine=f=660:d=2[b];sine=f=880:d=2[c];" +
        "[a][b][c]concat=n=3:v=0:a=1", "-c:v", "libx264", "-c:a", "aac", "-r", "30", video);
    var project = Project.Create(json, video, 6, width, height, true,
        [new(4.5, 0.1, 0.1, false), new(0.7, 0.25, 0.5, true), new(3, 0.5, 0.5, true)]);
    Check(!project.Delete(0) && !project.Split(0) && !project.Split(6), "Protected clip boundaries");
    Check(project.AddFocus(3, 0.6, 0.4), "Add manual focus");
    Check(project.Split(2) && project.Split(4) && project.Delete(1), "Ripple cut");
    Check(project.ManualFocus.Count == 0 && project.Undo() && project.ManualFocus.Count == 1 &&
          project.Redo() && project.ManualFocus.Count == 0, "Undo and redo restore focus track");
    Check(project.SetSpeed(0, 0.5) && project.SetSpeed(1, 2), "Clip speeds");
    Check(project.TimelineDuration == 5 && project.SourceTimeAt(1) == 0.5 &&
          project.SourceTimeAt(4) == 4 && project.SourceTimeAt(4.5) == 5, "Time mapping");
    Check(project.AddFocus(4.5, 0.5, 0.5) && project.MoveFocus(0, 0.25, 0.5), "Adjust focus");
    project.Save();
    Check(!File.ReadAllText(json).Contains("录制 1"), "Relative source path");
    var moved = Path.Combine(temp.FullName, "移动后的工程");
    Directory.Move(folder, moved);
    project = Project.Load(Path.Combine(moved, "project.json"));
    Check(project.TimelineDuration == 5 && project.ManualFocus[0].Time == 5, "Reload movable edit");
    Check(project.ViewportAt(2.1).Scale == 1.6 && project.ViewportAt(3.9).Scale == 1, "Camera envelope");
    var output = Path.Combine(moved, "剪辑.mp4");
    var progress = new List<double>();
    await Exporter.ExportAsync(project, output, ffmpeg, new SyncProgress(progress.Add), default);
    Check(progress.First() == 0 && progress.Last() == 1 && progress.SequenceEqual(progress.Order()), "Progress");

    // Validate rendered pixels across transitions, not just FFmpeg's exit code or stream headers.
    var frames = await Run("-i", output, "-map", "0:v:0", "-pix_fmt", "rgb24", "-f", "rawvideo", "-");
    const int stride = width * height * 3;
    Check(frames.Length == stride * 150, $"Output duration: got {frames.Length / stride} frames");
    static void CheckMarker(byte[] frames, Project project, int i)
    {
        var start = i * stride;
        var view = project.ViewportAt(i / 30d);
        var marker = width * (0.25 * view.Scale - view.OffsetX);
        var positions = Enumerable.Range(0, width)
            .Where(x => frames[start + (height / 2 * width + x) * 3 + 1] > 200).ToArray();
        Check(positions.Length > 0 && Math.Abs(positions.Average() + 0.5 - marker) < 1.5,
            $"Camera mismatch at frame {i}, expected x={marker}.");
    }
    for (var i = 0; i < 150; i++)
    {
        Check(frames[i * stride + (i < 120 ? 0 : 2)] > 200, $"Unexpected source at frame {i}");
        CheckMarker(frames, project, i);
    }
    var audio = await Run("-i", output, "-map", "0:a:0", "-ac", "1", "-ar", "48000", "-f", "s16le", "-");
    var pcm = MemoryMarshal.Cast<byte, short>(audio).ToArray();
    Check(Math.Abs(pcm.Length - 48000 * 5) < 1024, "Sample count");
    foreach (var (time, frequency) in new[] { (0.7, 440), (3.5, 440), (4.1, 880) })
    {
        var crossings = Enumerable.Range((int)(time * 48000), 12000).Count(i => pcm[i] < 0 && pcm[i + 1] >= 0);
        Check(Math.Abs(crossings * 4 - frequency) < 16, $"Wrong pitch at {time}s: {crossings * 4} Hz");
    }
    Console.WriteLine("PASS 150 frames checked against preview and sample-accurate audio duration");

    var silent = Path.Combine(moved, "silent.mp4");
    await Run("-i", project.VideoFile, "-c:v", "copy", "-an", silent);
    var silentProject = Project.Create(Path.Combine(moved, "silent.json"), silent, 6, width, height, false, []);
    var muted = Path.Combine(moved, "muted.mp4");
    await Exporter.ExportAsync(silentProject, muted, ffmpeg, null, default);
    var raw = await Run("-i", muted, "-map", "0:v:0", "-pix_fmt", "gray", "-f", "rawvideo", "-");
    Check(raw.Length == 180 * width * height, "Silent render");
    silentProject.TransitionDuration = 0.1;
    for (var i = 0; i < 135; i++) silentProject.AddFocus(0.2 + i * 0.04, i % 2 == 0 ? 0.25 : 0.48, 0.5);
    await Exporter.ExportAsync(silentProject, muted, ffmpeg, null, default);
    var dense = await Run("-i", muted, "-map", "0:v:0", "-pix_fmt", "rgb24", "-f", "rawvideo", "-");
    for (var i = 0; i < 180; i++) CheckMarker(dense, silentProject, i);
    Console.WriteLine("PASS 135 focus transitions, including FFmpeg expression batch boundaries");

    var tiny = Project.Create(project.ProjectFile, project.VideoFile, 6, width, height, true, []);
    Check(tiny.Split(0.05) && tiny.Split(0.084) && tiny.Delete(2) && tiny.Delete(0) &&
          tiny.SetSpeed(0, 0.5), "Fractional timeline cut");
    await Exporter.ExportAsync(tiny, muted, ffmpeg, null, default);
    var brief = await Run("-i", muted, "-map", "0:v:0", "-pix_fmt", "gray", "-f", "rawvideo", "-");
    Check(brief.Length == 2 * width * height, "One slowed source frame");

    // Luma encodes the source frame index. This catches rounding and dropped first frames at 2x.
    var numbered = Path.Combine(moved, "numbered.mp4");
    await Run("-f", "lavfi", "-i", "nullsrc=s=64x64:d=1:r=30,geq=lum='16+N*7':cb=128:cr=128",
        "-c:v", "libx264", "-crf", "0", "-pix_fmt", "yuv420p", numbered);
    var speedProject = Project.Create(Path.Combine(moved, "numbered.json"), numbered, 1, 64, 64, false, []);
    foreach (var speed in new[] { 0.5, 0.75, 1.25, 1.5, 2.0 })
    {
        Check(speedProject.SetSpeed(0, speed), "Change test speed");
        await Exporter.ExportAsync(speedProject, muted, ffmpeg, null, default);
        var luma = await Run("-i", muted, "-vf", "extractplanes=y", "-f", "rawvideo", "-");
        Check(luma.Length == (int)(30 / speed) * 4096, $"Frame count at {speed}x");
        for (var i = 0; i < luma.Length / 4096; i++)
        {
            var expected = (int)Math.Floor(speedProject.SourceTimeAt(i / 30d) * 30 + 1e-8);
            var actual = (int)Math.Round((luma[i * 4096] - 16) / 7d);
            Check(actual == expected, $"{speed}x output frame {i}: expected #{expected}, got #{actual}");
        }
    }
    Console.WriteLine("PASS source frame indices at 0.5x, 0.75x, 1.25x, 1.5x and 2x");

    var originalJson = await File.ReadAllTextAsync(project.ProjectFile);
    var invalid = Path.Combine(moved, "invalid.json");
    foreach (var name in new[] { "../video.mp4", "C:video.mp4", "video.mp4:other.mp4", "file:///video.mp4" })
    {
        await File.WriteAllTextAsync(invalid, originalJson.Replace("video.mp4", name));
        try
        {
            Project.Load(invalid);
            throw new Exception("Loaded an out-of-project file");
        }
        catch (InvalidDataException) { }
    }
    if (OperatingSystem.IsWindows())
    {
        foreach (var source in new[] { project.VideoFile, project.ProjectFile })
        {
            var alias = Path.Combine(moved, Path.GetFileName(source) + ".alias.mp4");
            Check(CreateHardLink(alias, source, 0), "Create test hard link");
            try
            {
                await Exporter.ExportAsync(project, alias, ffmpeg, null, default);
                throw new Exception("Exported over an alias of a project file");
            }
            catch (IOException ex) when (ex.Message.Contains("覆盖原片或工程文件")) { }
        }
    }
    var link = Path.Combine(moved, "linked.mp4");
    try
    {
        File.CreateSymbolicLink(link, project.VideoFile);
        await File.WriteAllTextAsync(invalid, originalJson.Replace("video.mp4", "linked.mp4"));
        try
        {
            Project.Load(invalid);
            throw new Exception("Accepted a linked source");
        }
        catch (IOException ex) when (ex.Message.Contains("链接")) { }
        finally { File.Delete(link); }
        Console.WriteLine("PASS linked media refused");
    }
    catch (IOException ex) when ((ex.HResult & 0xffff) == 1314)
    {
        // File symlinks require Windows Developer Mode or elevation. Directory junctions do not.
        var options = new ProcessStartInfo("cmd.exe", "/d /c mklink /J alias target")
        {
            WorkingDirectory = temp.FullName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true
        };
        var target = temp.CreateSubdirectory("target").FullName;
        File.Copy(project.ProjectFile, Path.Combine(target, "project.json"));
        File.Copy(project.VideoFile, Path.Combine(target, "video.mp4"));
        using var tool = Process.Start(options)!;
        await tool.WaitForExitAsync();
        Check(tool.ExitCode == 0, "Create test junction");
        var alias = Path.Combine(temp.FullName, "alias");
        try
        {
            Project.Load(Path.Combine(alias, "project.json"));
            throw new Exception("Accepted a linked directory");
        }
        catch (IOException error) when (error.Message.Contains("链接")) { }
        finally { Directory.Delete(alias); }
        Console.WriteLine("PASS junction refused (file symlink creation requires elevation)");
    }
    Console.WriteLine("PASS project path validation and Windows file identity checks");
    try
    {
        await Exporter.ExportAsync(project, project.VideoFile, ffmpeg, null, default);
        throw new Exception("Overwrote source");
    }
    catch (IOException) { }
    using var cancel = new CancellationTokenSource();
    await File.WriteAllTextAsync(muted, "prior export");
    try
    {
        await Exporter.ExportAsync(project, muted, ffmpeg,
            new SyncProgress(value => { if (value > 0 && value < 1) cancel.Cancel(); }), cancel.Token);
        throw new Exception("Cancelled render completed");
    }
    catch (OperationCanceledException) { }
    Check(await File.ReadAllTextAsync(muted) == "prior export" &&
          !Directory.EnumerateFiles(moved, ".dogsc-*").Any(), "Cancellation preserved destination");
    Console.WriteLine("PASS movable projects, edits, history, silent export and cancellation");
}
finally
{
    temp.Delete(recursive: true);
}

[DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
static extern bool CreateHardLink(string path, string target, nint reserved);

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

async Task<byte[]> Run(params string[] arguments)
{
    var start = new ProcessStartInfo(ffmpeg)
    {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true
    };
    foreach (var arg in new[] { "-nostdin", "-loglevel", "error" }.Concat(arguments)) start.ArgumentList.Add(arg);
    using var tool = Process.Start(start)!;
    var errors = tool.StandardError.ReadToEndAsync();
    using var output = new MemoryStream();
    await tool.StandardOutput.BaseStream.CopyToAsync(output);
    await tool.WaitForExitAsync();
    Check(tool.ExitCode == 0, await errors);
    return output.ToArray();
}

sealed class SyncProgress(Action<double> report) : IProgress<double>
{
    public void Report(double value) => report(value);
}
