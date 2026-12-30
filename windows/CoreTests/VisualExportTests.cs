using System.Diagnostics;
using System.Runtime.InteropServices;
using DogSC.Core;

internal static class VisualExportTests
{
    public static async Task RunAsync(string dir, string ffmpeg)
    {
        const int width = 160, height = 96, stride = width * height * 3;
        var video = Path.Combine(dir, "背景 主屏.mp4");
        var picture = Path.Combine(dir, "画中画.mp4");
        var still = Path.Combine(dir, "静态图片.mp4");
        var output = Path.Combine(dir, "带效果的成片.mp4");
        await Run("-f", "lavfi", "-i",
            "color=red:s=160x96:r=30:d=4,drawbox=x=34:y=42:w=12:h=12:c=white:t=fill",
            "-f", "lavfi", "-i", "sine=f=440:r=48000:d=4", "-c:v", "libx264", "-c:a", "aac", video);
        await Run("-f", "lavfi", "-i", "color=lime:s=64x64:r=30:d=0.5[g];color=blue:s=64x64:r=30:d=0.5[b];" +
            "[g][b]concat=n=2:v=1:a=0", "-c:v", "libx264", "-r", "30", picture);
        await Run("-f", "lavfi", "-i", "color=lime:s=64x64:r=30", "-frames:v", "1", "-c:v", "libx264", still);

        var project = Project.Create(Path.Combine(dir, "project.json"), video, 4, width, height, true, []);
        var media = new OverlayMedia(picture, 1, 64, 64, .5);
        var mask = new PrivacyMask(.42, .2, .16, .28, .305, 1.305);
        Check(project.SetOverlay(0, media) && project.SetVisuals(0, new VisualSettings
        {
            ShowOverlay = true, Shape = OverlayShape.Rectangle, OverlayScale = .32, Masks = [mask]
        }), "Attach camera and timed mask");
        Check(project.AddFocus(.6, .25, .5) && project.Split(1) && project.SetSpeed(1, 2) &&
              project.Freeze(.8, .5), "Camera, rate change, hold");
        project.Save();
        project = Project.Load(project.ProjectFile);
        var rgb = await Render(project, 90);
        for (var f = 0; f < 90; f++)
        {
            // A half-second freeze holds green at source .8, followed by blue at double speed.
            CheckPicture(rgb, f, f is >= 15 and < 45 ? 1 : f is >= 45 and < 53 ? 2 : 0);
            var view = project.ViewportAt(f / 30d);
            int Sample(double x, double y) => f * stride + 3 * (
                (int)((y * view.Scale - view.OffsetY) * height) * width +
                (int)((x * view.Scale - view.OffsetX) * width));
            var marker = Sample(.25, .5);
            Check(rgb[marker] > 200 && rgb[marker + 1] > 200 && rgb[marker + 2] > 200,
                $"Zoom or source registration at frame {f}");
            var center = Sample(.5, .35);
            var hidden = mask.IsActive(project.SourceTimeAt(f / 30d));
            Check(hidden ? rgb[center] < 65 : rgb[center] > 200, $"Privacy mask timing at frame {f}");
        }
        var samples = await Run("-i", output, "-map", "0:a:0", "-ac", "1", "-ar", "48000", "-f", "s16le", "-");
        var pcm = MemoryMarshal.Cast<byte, short>(samples).ToArray();
        Check(Math.Abs(pcm.Length - 144000) < 1024, "Visual audio duration");
        foreach (var t in new[] { .3, 2.3 })
        {
            var hz = 4 * Enumerable.Range((int)(48000 * t), 12000).Count(i => pcm[i] < 0 && pcm[i + 1] >= 0);
            Check(Math.Abs(hz - 440) < 15, $"Visual audio pitch at {t}");
        }
        Check(Enumerable.Range(43200, 12000).Max(i => Math.Abs((int)pcm[i])) < 5, "Silent visual hold");

        // A negative, half-frame offset must preserve phase on half-speed playback.
        var slow = Project.Create(Path.Combine(dir, "半速.json"), video, 4, width, height, false,
            [new(.2, .5, .5, true)]);
        Check(slow.Split(1) && slow.Delete(1) && slow.SetSpeed(0, .5) &&
              slow.SetOverlay(0, media with { Offset = -.25 }), "Negative offset and slow motion");
        rgb = await Render(slow, 60);
        for (var f = 0; f < 60; f++) CheckPicture(rgb, f, f < 15 ? 1 : f < 45 ? 2 : 0);

        Check(slow.SetOverlay(0, new OverlayMedia(still, 1d / 30, 64, 64, Still: true)) &&
              slow.SetVisuals(0, new VisualSettings
              {
                  Background = Backdrop.Ocean, Padding = .12, Radius = .06, Shadow = true,
                  Tilt = 12, Pitch = 6, Motion = true, Cursor = CursorStyle.Halo, ClickPulse = true,
                  ShowOverlay = true, Shape = OverlayShape.Circle, Mirror = true
              }), "Still, cursor and perspective");
        rgb = await Render(slow, 60);
        for (var f = 0; f < 60; f++)
        {
            CheckPicture(rgb, f, 1);
            Check(rgb[f * stride + 2] > 15, $"Ocean background at frame {f}");
        }

        // A trimmed clip spans just three output frames at 100x. The mask on the
        // left starts on the cut; the center mask covers only the last source frame.
        var longVideo = Path.Combine(dir, "快进.mp4");
        await Run("-f", "lavfi", "-i", "color=red:s=160x96:r=30:d=12," +
            "drawbox=x=12:y=60:w=12:h=12:c=white:t=fill:enable='eq(mod(n,100),60)'", "-c:v", "libx264", longVideo);
        var fast = Project.Create(Path.Combine(dir, "快进.json"), longVideo, 12, width, height, false, []);
        Check(fast.Split(2.02) && fast.Delete(0) && fast.SetSpeed(0, 100) &&
              fast.SetOverlay(0, media with { Offset = 8.35 }) &&
              fast.SetVisuals(0, new VisualSettings
              {
                  ShowOverlay = true,
                  Masks = [new(.1, .1, .2, .3, 2.02, 2.1), new(.4, .1, .2, .3, 8.66, 12),
                           new(.7, .1, .2, .3, 2.02, 12)]
              }), "Fast trim boundary masks");
        Check(fast.Append([new(picture, 1, 64, 64, false, [])]), "Mix styled and plain render paths");
        rgb = await Render(fast, 33);
        for (var f = 0; f < 3; f++)
        {
            bool Hidden(int x) => rgb[(f * height * width + 24 * width + x) * 3] < 70;
            Check(Hidden(32) == (f == 0) && Hidden(80) == (f == 2) && Hidden(128), $"100x mask on frame {f}");
            Check(rgb[(f * height * width + 66 * width + 18) * 3 + 1] > 200, $"100x source frame {60 + 100 * f}");
            CheckPicture(rgb, f, f == 2 ? 1 : 0);
        }
        CheckPicture(rgb, 3, 1);
        CheckPicture(rgb, 32, 2);

        var previous = await File.ReadAllBytesAsync(output);
        using var cancel = new CancellationTokenSource();
        try
        {
            await Exporter.ExportAsync(project, output, ffmpeg, new CancelAtFirstFrame(cancel), cancel.Token);
            throw new Exception("Cancelled visual export completed");
        }
        catch (OperationCanceledException) { }
        var retained = await File.ReadAllBytesAsync(output);
        Check(previous.SequenceEqual(retained) && !Directory.EnumerateFileSystemEntries(dir, ".dogsc-*").Any(),
            "Cancelled visual export left output or temporary files");
        Console.WriteLine("PASS 243 visual timeline frames: timed masks, positive/negative overlay offsets, " +
                          "still, camera, tilt, background, cursor, holds, 0.5/2/100x, mixed paths, audio and cancel");

        static void CheckPicture(byte[] pixels, int frame, int expected)
        {
            var green = 0;
            var blue = 0;
            for (var p = frame * stride; p < (frame + 1) * stride; p += 3)
            {
                if (pixels[p] > 55) continue;
                if (pixels[p + 1] > 200 && pixels[p + 2] < 55) green++;
                if (pixels[p + 2] > 200 && pixels[p + 1] < 55) blue++;
            }
            Check((green > 100) == (expected == 1) && (blue > 100) == (expected == 2),
                $"Overlay frame {frame}, expected channel {expected}, got green={green}, blue={blue}");
        }

        async Task<byte[]> Render(Project p, int count)
        {
            await Exporter.ExportAsync(p, output, ffmpeg, null, default);
            var frames = await Run("-i", output, "-map", "0:v:0", "-pix_fmt", "rgb24",
                "-fps_mode", "passthrough", "-f", "rawvideo", "-");
            Check(frames.Length == count * stride, $"Expected {count} visual frames, got {frames.Length / stride}");
            return frames;
        }

        async Task<byte[]> Run(params string[] args)
        {
            var start = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true, RedirectStandardOutput = true
            };
            foreach (var arg in new[] { "-nostdin", "-loglevel", "error" }.Concat(args)) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            using var bytes = new MemoryStream();
            await process.StandardOutput.BaseStream.CopyToAsync(bytes);
            await process.WaitForExitAsync();
            Check(process.ExitCode == 0, await error);
            return bytes.ToArray();
        }
    }

    private sealed class CancelAtFirstFrame(CancellationTokenSource cancel) : IProgress<double>
    {
        public void Report(double progress) { if (progress > 0 && progress < 1) cancel.Cancel(); }
    }

    private static void Check(bool condition, string detail)
    {
        if (!condition) throw new Exception(detail);
    }
}
