using DogSC.Core;
using System.Diagnostics;
using System.Text.Json.Nodes;

internal static class VisualSettingsTests
{
    public static async Task RunAsync(string folder, string ffmpeg)
    {
        const int w = 320, h = 180;
        var video = Path.Combine(folder, "原片.mp4");
        var photo = Path.Combine(folder, "海报 03.png");
        var json = Path.Combine(folder, "project.json");
        await Generate("testsrc2=size=320x180:duration=2:rate=30", "-c:v", "libx264", video);
        await Generate("color=lime:size=160x160", "-frames:v", "1", photo);
        var p = Project.Create(json, video, 2, w, h, false, [new(.1, .4, .5, true), new(.5, 0, 0, false, Visible:false)]);
        p.Save();
        var legacy = JsonNode.Parse(File.ReadAllText(json))!;
        legacy["Version"] = 2;
        var item = legacy["Sources"]![0]!.AsObject();
        item.Remove("Visuals");
        item.Remove("Overlay");
        item["Samples"]![0]!.AsObject().Remove("Visible");
        File.WriteAllText(json, legacy.ToJsonString());
        p = Project.Load(json);
        Check(!p.Sources[0].Visuals.HasEffects && p.Samples[0].Visible, "v2 defaults");
        await MediaImport.AttachOverlayAsync(p, 0, photo, ffmpeg, null, default);
        var overlay = p.Sources[0].Overlay!;
        Check(overlay.Still && overlay.IsActive(2000) && p.Undo() && p.Sources[0].Overlay == null && p.Redo(),
            "Independent photo track history");
        var settings = new VisualSettings
        {
            Background = Backdrop.Aurora, Padding = .15, Radius = .08, Shadow = true, Motion = true,
            Tilt = -12, Pitch = 8, Cursor = CursorStyle.HaloOnly, ClickPulse = true,
            ShowOverlay = true, Shape = OverlayShape.Circle,
            Masks = [new(.35,.15,.45,.65,0,1), new(.1,.1,.3,.2,0,2, MaskStyle.Pixelate),
                     new(.7,.5,.25,.3,0,2, MaskStyle.Blur)]
        };
        Check(p.SetVisuals(0, settings), "Apply settings");
        var style = p.Sources[0];
        var frame = Enumerable.Repeat((byte)255, w * h * 4).ToArray();
        var camera = new byte[80 * 80 * 4];
        for (var i = 0; i < camera.Length; i += 4) { camera[i + 1] = camera[i + 3] = 255; }
        var output = new byte[frame.Length];
        var reference = new byte[frame.Length];
        using var painter = new FrameCompositor(w,h);
        void Render(FrameCompositor c, VideoSource s, double t, byte[] result) =>
            c.Render(s, t, new Viewport(1,0,0), frame, w,h, camera,80,80,result);
        Render(painter, style, .25, output);
        var moved = style with { Visuals = settings with { OverlayY = 0, OverlayX = .1 } };
        Render(painter, moved, .7, output);
        using var fresh = new FrameCompositor(w,h);
        Render(fresh, moved, .7, reference);
        Check(output.SequenceEqual(reference), "No trace of previous PiP or camera position in a reused pixel buffer");
        var center = (h / 2 * w + w / 2) * 4;
        Check(output[center + 2] == 16 && output[center + 1] == 20 && output[center] == 30, "Solid mask under projection");
        Render(painter, moved, 1, output);
        Check(output[center] == 255, "Mask end is exclusive");
        var cursor = style with { Visuals = new VisualSettings { Cursor = CursorStyle.Spotlight } };
        Render(painter, cursor, .2, output);
        Check(output[0] < 180, "Pointer spotlight");
        Render(painter, cursor, .6, output);
        Check(output[0] == 255, "Exited capture region hides pointer");
        var plain = new VideoSource(video,2,w,h,false,[]);
        Check(p.Append([plain]) && p.ApplyScene(0) && p.Sources[1].Visuals.Tilt == settings.Tilt &&
            p.Sources[1].Visuals.Masks.IsEmpty && p.Sources[1].Overlay == null && p.Undo(), "Copy style only");
        p.Save();
        Check(File.Exists(Path.ChangeExtension(json,"v0.2.json")) && !File.ReadAllText(json).Contains(folder),
            "Legacy backup and relative PiP filename");
        try
        {
            await Exporter.ExportAsync(p, overlay.VideoFile, ffmpeg, null, default);
            throw new Exception("Overwrote original overlay");
        }
        catch (IOException ex) when (ex.Message.Contains("覆盖原片")) { }
        var other = await MediaImport.CreateAsync(Path.Combine(folder, "合并", "project.json"), [video], ffmpeg);
        await MediaImport.AppendAsync(other, [json], ffmpeg, null, default);
        other.Save();
        File.Move(overlay.VideoFile, overlay.VideoFile + ".moved");
        other = await MediaImport.OpenAsync(other.ProjectFile, ffmpeg);
        Check(other.Sources[1].Overlay?.Still == true && other.Sources[1].Visuals.Masks.SequenceEqual(settings.Masks),
            "Project append copies overlay and masks");
        try
        {
            other.SetVisuals(0, new VisualSettings { Masks = [new(.8,.5,.3,.4,0,1)] });
            throw new Exception("Invalid mask accepted");
        }
        catch (InvalidDataException) { }
        Console.WriteLine("PASS v2 backup, photo import, overlay relocation, projection, masks, cursor visibility and ghost-free buffers");

        async Task Generate(string filter, params string[] outputArgs)
        {
            var start = new ProcessStartInfo(ffmpeg)
            {
                CreateNoWindow = true, UseShellExecute = false,
                ArgumentList = { "-v", "error", "-nostdin", "-f", "lavfi", "-i", filter }
            };
            foreach (var arg in outputArgs) start.ArgumentList.Add(arg);
            using var child = Process.Start(start)!;
            await child.WaitForExitAsync();
            Check(child.ExitCode == 0, "Generate visual media");
        }
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
