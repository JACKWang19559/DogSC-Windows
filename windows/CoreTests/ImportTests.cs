using System.Diagnostics;
using DogSC.Core;

internal static class ImportTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    public static async Task RunAsync(string dir, string ffmpeg)
    {
        var stage = Directory.CreateDirectory(Path.Combine(dir, "原始素材")).FullName;
        var original = Path.Combine(stage, "视频 第一段.mp4");
        using var tool = Process.Start(new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30:duration=2",
                "-an", "-c:v", "libx264", "-pix_fmt", "yuv420p", original }
        })!;
        await tool.WaitForExitAsync();
        Check(tool.ExitCode == 0, "Create movie");
        var old = Path.Combine(stage, "project.json");
        File.WriteAllText(old, """
        {"Version":1,"Video":"视频 第一段.mp4","Duration":2,"Width":320,"Height":180,"HasAudio":false,
         "Samples":[{"Time":0.6,"X":0.2,"Y":0.5,"Click":true}],
         "Edit":{"Clips":[{"Start":0,"End":1,"Speed":2},{"Start":1.5,"End":2,"Speed":1}],
         "ManualFocus":[{"Time":0.8,"X":0.3,"Y":0.4,"Click":false}],"AutoZoom":true,"ZoomScale":1.6,"TransitionDuration":0.7}}
        """);
        File.WriteAllText(Path.Combine(stage, "markers.json"), "[0.25,1.8]");
        var folder = Path.Combine(dir, "剪辑");
        var path = Path.Combine(folder, "project.json");
        var p = await MediaImport.CreateAsync(path, [original], ffmpeg);
        await MediaImport.AppendAsync(p, [old, original], ffmpeg, null, default);
        Check(p.Sources.Count == 3 && p.Clips.Count == 4 && p.Clips[1].Speed == 2 &&
            p.Clips[3].SourceIndex == 2 && p.ManualFocus.Single().SourceIndex == 1 &&
            p.Sources[1].Samples.Single().Click && p.Sources[1].Markers.Length == 2, "Old edits and marker import");
        Check(p.Undo() && p.Clips.Count == 1 && p.Sources.Count == 1 && p.Redo() && p.Clips.Count == 4,
            "One undo removes one batch");
        Check(p.Freeze(2.25) && p.MoveClip(0, p.Clips.Count - 1), "Freeze and reorder");
        p.Save();
        var nested = await MediaImport.CreateAsync(Path.Combine(dir, "拼接", "project.json"), [original, original], ffmpeg);
        await MediaImport.AppendAsync(nested, [path], ffmpeg, null, default);
        Check(nested.Clips.Count == p.Clips.Count + 2 && nested.ManualFocus.Single().SourceIndex == 3 &&
            nested.Clips.Single(c => c.IsFreeze).SourceIndex == 3 && nested.Sources[3].Markers[1] == 1.8,
            "Nested import rebases all indices");
        nested.Save();
        var before = Directory.GetFiles(folder).Order().ToArray();
        var broken = Path.Combine(stage, "损坏.mp4");
        File.WriteAllText(broken, "broken");
        try
        {
            await MediaImport.AppendAsync(p, [original, broken], ffmpeg, null, default);
            throw new Exception("Broken import succeeded");
        }
        catch (InvalidDataException) { }
        using var cancel = new CancellationTokenSource();
        try
        {
            await MediaImport.AppendAsync(p, [original, original], ffmpeg, new CancelOnCopy(cancel), cancel.Token);
            throw new Exception("Cancelled import succeeded");
        }
        catch (OperationCanceledException) { }
        Check(before.SequenceEqual(Directory.GetFiles(folder).Order()) && p.Sources.Count == 3, "Atomic failure and cancellation");
        var legacy = Project.Load(old);
        var oldBytes = File.ReadAllBytes(old);
        Check(legacy.Freeze(.25), "Modify old project");
        legacy.Save();
        legacy.Save();
        Check(File.ReadAllBytes(Path.ChangeExtension(old, "v0.1.json")).SequenceEqual(oldBytes) &&
            Directory.GetFiles(stage, "*.v0.1*.json").Length == 1 && Project.Load(old).Clips.Any(c => c.IsFreeze),
            "Preserve a single unmodified v1 file before the first v2 save");
        Directory.Move(stage, stage + " 已移走");
        Directory.Move(folder, folder + " 已移走");
        var moved = await MediaImport.OpenAsync(Path.Combine(folder + " 已移走", "project.json"), ffmpeg);
        var reopened = await MediaImport.OpenAsync(nested.ProjectFile, ffmpeg);
        Check(moved.Clips.SequenceEqual(p.Clips) && reopened.Clips.SequenceEqual(nested.Clips) &&
            reopened.Sources.All(s => s.VideoFile.StartsWith(Path.Combine(dir, "拼接"))),
            "Independent, portable copies");
        File.WriteAllText(reopened.Sources[1].VideoFile, "bad");
        try
        {
            await MediaImport.OpenAsync(nested.ProjectFile, ffmpeg);
            throw new Exception("Reopened damaged secondary source");
        }
        catch (InvalidDataException) { }
        Console.WriteLine("PASS MP4 + v1/v2 projects, batch undo, move, markers, nested import, cancellation, invalid secondary source");
    }

    private sealed class CancelOnCopy(CancellationTokenSource cancel) : IProgress<double>
    {
        public void Report(double value) => cancel.Cancel();
    }
}
