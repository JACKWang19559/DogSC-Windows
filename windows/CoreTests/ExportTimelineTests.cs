using System.Diagnostics;
using System.Runtime.InteropServices;
using DogSC.Core;

internal static class ExportTimelineTests
{
    public static async Task RunAsync(string dir, string ffmpeg)
    {
        // One original used out of order, a silent portrait clip and a wide greyscale
        // frame counter with a different sample rate. No desktop, microphone or network.
        const int width = 160, height = 90;
        var first = Path.Combine(dir, "录屏 A.mp4");
        var portrait = Path.Combine(dir, "静音 B.mp4");
        var wide = Path.Combine(dir, "宽屏 C.mp4");
        var output = Path.Combine(dir, "剪辑成片.mp4");
        await Run("-f", "lavfi", "-i", "color=red:s=160x90:r=30:d=2[r];color=blue:s=160x90:r=30:d=2[b];" +
            "[r][b]concat=n=2:v=1:a=0", "-f", "lavfi", "-i", "sine=f=440:d=2[a];sine=f=880:d=2[b];" +
            "[a][b]concat=n=2:v=0:a=1", "-c:v", "libx264", "-r", "30", "-c:a", "aac", first);
        await Run("-f", "lavfi", "-i", "color=lime:s=60x90:r=30:d=1,drawbox=x=12:y=40:w=6:h=10:c=white:t=fill",
            "-c:v", "libx264", portrait);
        await Run("-f", "lavfi", "-i", "nullsrc=s=320x120:r=30:d=1,geq=lum='16+N*7':cb=128:cr=128," +
            "drawbox=x=74:y=54:w=12:h=12:c=white:t=fill", "-f", "lavfi", "-i", "sine=f=660:r=48000:d=1",
            "-c:v", "libx264", "-crf", "0", "-ac", "2", "-c:a", "aac", wide);
        var project = Project.Create(Path.Combine(dir, "project.json"), first, 4, width, height, true, []);
        Check(project.Split(2) && project.Append([new(portrait, 1, 60, 90, false, []),
            new(wide, 1, 320, 120, true, [])]) && project.MoveClip(0, 3), "Reorder four clips");
        Check(project.SetSpeed(0, 2) && project.SetSpeed(2, 0.5), "Set different clip speeds");
        Check(project.AddFocus(1.5, 0.25, 0.5) && project.AddFocus(3, 0.25, 0.5), "Set camera before freeze");
        Check(project.Freeze(2.6, 0.5) && project.SetFreezeDuration(3, 0.6), "Change hold to 18 frames");
        project.Save();
        project = Project.Load(project.ProjectFile);
        Check(Math.Abs(project.TimelineDuration - 6.6) < 1e-8, "Reopened duration");
        try
        {
            await Exporter.ExportAsync(project, wide, ffmpeg, null, default);
            throw new Exception("Exported over an imported original");
        }
        catch (IOException ex) when (ex.Message.Contains("覆盖原片")) { }

        var progress = new List<double>();
        await Exporter.ExportAsync(project, output, ffmpeg, new Observer(progress.Add), default);
        Check(progress.First() == 0 && progress.Last() == 1 && progress.SequenceEqual(progress.Order()),
            "Export progress across all clips and muxing");
        var rgb = await Run("-i", output, "-map", "0:v:0", "-pix_fmt", "rgb24", "-f", "rawvideo", "-");
        const int stride = width * height * 3;
        Check(rgb.Length == 198 * stride, $"Expected 198 frames, found {rgb.Length / stride}");
        int Pixel(int f, int x, int y, int channel) => rgb[f * stride + (y * width + x) * 3 + channel];
        for (var f = 0; f < 198; f++)
        {
            if (f < 30 || f >= 138)
            {
                Check(Pixel(f, 0, 0, f < 30 ? 2 : 0) > 225, $"Same-source reorder failed at {f}");
                continue;
            }
            var vertical = f < 60;
            if (vertical)
            {
                Check(Pixel(f, 45, 45, 1) < 10 && Pixel(f, 55, 45, 1) > 220 &&
                      Pixel(f, 104, 45, 1) > 220 && Pixel(f, 115, 45, 1) < 10, $"Portrait fit {f}");
            }
            else
            {
                // Exactly frame 9 throughout the hold. After it, playback resumes at the
                // same frame, then advances every other output frame at half speed.
                var expected = f < 78 ? (f - 60) / 2 : f < 96 ? 9 : 9 + (f - 96) / 2;
                var actual = (int)Math.Round(Pixel(f, 110, 45, 0) * 219d / (255 * 7));
                Check(actual == expected && Pixel(f, 110, 5, 0) < 10 && Pixel(f, 110, 85, 0) < 10,
                    $"Wide frame {f}, expected source #{expected}, found #{actual}");
            }
            var camera = project.ViewportAt(f / 30d);
            var center = (vertical ? 50 : 0) + (vertical ? 60 : width) * (0.25 * camera.Scale - camera.OffsetX);
            var marker = Enumerable.Range(0, width).Where(x => Pixel(f, x, 45, 0) > 246).ToArray();
            Check(marker.Length > 0 && Math.Abs(marker.Average() + 0.5 - center) < 1.6,
                $"Camera mismatch at {f}: expected x={center}");
        }
        var samples = await Run("-i", output, "-map", "0:a:0", "-ac", "1", "-ar", "48000", "-f", "s16le", "-");
        var pcm = MemoryMarshal.Cast<byte, short>(samples).ToArray();
        Check(Math.Abs(pcm.Length - 198 * 1600) < 1024, "Audio duration across mux boundaries");
        foreach (var (time, tone) in new[] { (0.3, 880), (1.4, 0), (2.2, 660), (2.8, 0), (3.6, 660), (5.4, 440) })
        {
            var range = Enumerable.Range((int)(time * 48000), 12000);
            if (tone == 0) Check(range.Max(i => Math.Abs((int)pcm[i])) < 5, $"Expected silence at {time}");
            else
            {
                var hz = range.Count(i => pcm[i] < 0 && pcm[i + 1] >= 0) * 4;
                Check(Math.Abs(hz - tone) < 16, $"Expected {tone} Hz at {time}, found {hz}");
            }
        }
        using var cancel = new CancellationTokenSource();
        var previous = await File.ReadAllBytesAsync(output);
        try
        {
            await Exporter.ExportAsync(project, output, ffmpeg,
                new Observer(p => { if (p > 0 && p < 1) cancel.Cancel(); }), cancel.Token);
            throw new Exception("Cancelled multi-clip export completed");
        }
        catch (OperationCanceledException) { }
        var retained = await File.ReadAllBytesAsync(output);
        Check(previous.SequenceEqual(retained) &&
              !Directory.EnumerateFileSystemEntries(dir, ".dogsc-*").Any(), "Cancel and scratch cleanup");

        var silent = Project.Create(Path.Combine(dir, "无声.json"), portrait, 1, 60, 90, false, []);
        Check(silent.Split(1d / 30) && silent.MoveClip(0, 1) && silent.Freeze(1, 1d / 30),
            "Reorder a single frame and freeze the very end");
        await Exporter.ExportAsync(silent, output, ffmpeg, null, default);
        var luma = await Run("-i", output, "-map", "0:v:0", "-vf", "extractplanes=y", "-f", "rawvideo", "-");
        Check(luma.Length == 31 * 60 * 90, "Silent, frame-accurate concatenation with one-frame tail and hold");
        Console.WriteLine("PASS 198 frames: three sources, reversed order, letterbox, camera, 18-frame hold, " +
                          "double/half speed, tones, silence, original protection and cancellation + 31 silent frames");

        // Ten 4-pixel bars encode the input frame number as a binary counter.
        // 600 frames divide evenly at every fast preset, down to six at 100x.
        var counter = Path.Combine(dir, "快进计数.mp4");
        await Run("-f", "lavfi", "-i",
            "nullsrc=s=40x24:r=30:d=20,geq=lum='16+219*mod(floor(N/pow(2,floor(X/4))),2)':cb=128:cr=128",
            "-f", "lavfi", "-i", "sine=f=660:r=48000:d=20", "-c:v", "libx264", "-crf", "0", "-c:a", "aac", counter);
        var fast = Project.Create(Path.Combine(dir, "快进.json"), counter, 20, 40, 24, true, []);
        foreach (var rate in new[] { 4, 8, 12, 20, 50, 100 })
        {
            Check(fast.SetSpeed(0, rate), $"Set {rate}x");
            await Exporter.ExportAsync(fast, output, ffmpeg, null, default);
            // Reject any frame whose presentation time differs from n/30. Passthrough
            // prevents the raw decoder from duplicating frames over a missing timestamp.
            var frames = await Run("-i", output, "-map", "0:v:0", "-vf",
                "select='lt(abs(t-n/30),0.00001)',extractplanes=y", "-fps_mode", "passthrough", "-f", "rawvideo", "-");
            var count = 600 / rate;
            Check(frames.Length == count * 40 * 24, $"Frame count or timestamps at {rate}x");
            for (var frame = 0; frame < count; frame++)
            {
                var actual = 0;
                for (var bit = 0; bit < 10; bit++)
                    if (frames[(frame * 24 + 12) * 40 + bit * 4 + 2] > 128) actual |= 1 << bit;
                Check(actual == frame * rate, $"At {rate}x, expected #{frame * rate}, got #{actual}");
            }
            var audio = await Run("-i", output, "-map", "0:a:0", "-ac", "1", "-ar", "48000", "-f", "s16le", "-");
            var tone = MemoryMarshal.Cast<byte, short>(audio).ToArray();
            Check(Math.Abs(tone.Length - count * 1600) < 1024, $"Audio duration at {rate}x");
            var hz = Enumerable.Range(count * 800 - 2400, 4800).Count(i => tone[i] < 0 && tone[i + 1] >= 0) * 10;
            Check(Math.Abs(hz - 660) <= 20, $"Expected 660 Hz at {rate}x, found {hz}");
        }
        Console.WriteLine("PASS 4x, 8x, 12x, 20x, 50x, 100x source frames, timestamps, audio length and pitch");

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

    private sealed class Observer(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }
}
