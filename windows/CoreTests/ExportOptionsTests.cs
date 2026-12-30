using System.Diagnostics;
using System.Runtime.InteropServices;
using DogSC.Core;

internal static class ExportOptionsTests
{
    public static async Task RunAsync(string dir, string ffmpeg)
    {
        Directory.CreateDirectory(dir);
        var hd = new ExportOptions(60, ExportResolution.FullHD1080);
        Check(hd.GetSize(800, 600) == (1440, 1080) && hd.GetSize(720, 1280) == (1080, 1920) &&
              hd.GetSize(1200, 1200) == (1080, 1080) && hd.GetSize(2560, 1080) == (1920, 810) &&
              new ExportOptions().GetSize(641, 359) == (642, 360), "Preserve canvas proportions");
        foreach (var (shape, w, h) in new[]
        {
            (ExportCanvas.Landscape16x9, 1920, 1080), (ExportCanvas.Portrait9x16, 1080, 1920),
            (ExportCanvas.Square1x1, 1080, 1080), (ExportCanvas.Portrait4x5, 1080, 1350),
            (ExportCanvas.Classic4x3, 1440, 1080)
        })
            Check((hd with { Canvas = shape }).GetSize(760, 540) == (w, h), $"Canvas {shape}");

        // Every input frame has a different six-bit value. A duplicated 30 Hz stream cannot pass.
        var small = Path.Combine(dir, "counter.mp4");
        var large = Path.Combine(dir, "input-4k60.mp4");
        await Run("-f", "lavfi", "-i",
            "nullsrc=s=96x54:r=60:d=1,geq=lum='16+219*mod(floor(N/pow(2,floor(X/16))),2)':cb=128:cr=128",
            "-f", "lavfi", "-i", "sine=f=440:r=48000:d=1", "-c:v", "libx264", "-threads:v", "2",
            "-crf", "10", "-c:a", "aac", small);
        var p = Project.Create(Path.Combine(dir, "project.json"), small, 1, 96, 54, true, []);
        var a = Path.Combine(dir, "parallel30.mp4");
        var b = Path.Combine(dir, "parallel60.mp4");
        var portrait = Path.Combine(dir, "portrait.mp4");
        await Task.WhenAll(
            Exporter.ExportAsync(p, a, ffmpeg, new ExportOptions(30, Quality: ExportQuality.Compact), null, default),
            Exporter.ExportAsync(p, b, ffmpeg, new ExportOptions(60, Quality: ExportQuality.Balanced), null, default));
        await Verify(a, 96, 54, 30, 30, i => i * 2);
        await Verify(b, 96, 54, 60, 60, i => i);

        Check(p.Freeze(.3, .25) && p.SetSpeed(2, 2) &&
              p.SetCaptions([new Caption(.25, .6, "定格", "HOLD")]) &&
              p.SetVisuals(0, new VisualSettings { Masks = [new(0, 0, .25, .25, 0, 1)] }),
            "Compose 60 Hz freeze, speed, captions and privacy mask");
        await Exporter.ExportAsync(p, portrait, ffmpeg,
            new ExportOptions(60, ExportResolution.HD720, Canvas: ExportCanvas.Portrait9x16), null, default);
        await Verify(portrait, 720, 1280, 60, 54, i => i < 18 ? i : i < 33 ? 18 : 18 + 2 * (i - 33));
        var subtitle = await Run("-i", portrait, "-vf", "crop=500:230:110:1020,scale=96:44",
            "-pix_fmt", "gray", "-f", "rawvideo", "-");
        for (var i = 0; i < 54; i++)
            Check((subtitle.AsSpan(i * 96 * 44, 96 * 44).IndexOfAnyInRange((byte)115, (byte)255) >= 0)
                  == (i is >= 15 and < 36), $"Caption frame {i}");
        Console.WriteLine("PASS parallel 30/60 fps, 720p portrait, 15-frame hold, 2x, captions and audio");

        // A single test tone is a deterministic substitute for locally supplied audio.
        var wav = Path.Combine(dir, "外部测试音.wav");
        var black = Path.Combine(dir, "silent.mp4");
        var styled = Path.Combine(dir, "music-title.mp4");
        await Run("-f", "lavfi", "-i", "sine=f=880:r=48000:d=1.5", "-c:a", "pcm_s16le", wav);
        await Run("-f", "lavfi", "-i", "color=black:s=320x180:r=30:d=2", "-c:v", "libx264", "-threads:v", "2", black);
        var track = Project.Create(Path.Combine(dir, "sound.json"), black, 2, 320, 180, false, []);
        await track.ImportMusicAsync(wav, ffmpeg);
        Check(track.MusicPath != null && File.Exists(track.MusicPath) &&
              Math.Abs(track.Mix.MusicDuration - 1.5) < .025, "Import local audio");
        File.Delete(wav);
        Check(track.SetMix(track.Mix with { Offset = .25, MusicVolume = .8, FadeIn = .25, FadeOut = .25 }) &&
              track.SetTitles([new(.25, .75, "Title", TitleKind.Label, Motion: TitleMotion.None)]) &&
              track.RemoveMusic() && track.Undo(), "Set and restore soundtrack");
        track.Save();
        var restored = Project.Load(track.ProjectFile);
        Check(restored.Mix == track.Mix && !File.ReadAllText(track.ProjectFile).Contains(dir), "Reload local soundtrack");
        await Exporter.ExportAsync(restored, styled, ffmpeg, new ExportOptions(60), null, default);
        var titleLuma = await Run("-i", styled, "-vf", "scale=160:90", "-pix_fmt", "gray", "-f", "rawvideo", "-");
        Check(titleLuma.Length == 120 * 160 * 90, "Title-only composition length");
        for (var i = 0; i < 120; i++)
            Check((titleLuma.AsSpan(i * 160 * 90, 160 * 90).IndexOfAnyInRange((byte)115, (byte)255) >= 0)
                  == (i is >= 15 and < 45), $"Title at 60 fps frame {i}");
        var solo = await Audio(styled);
        var peak = Tone(solo, .8, 880);
        Check(Math.Abs(solo.Length - 96000) < 1024 && peak > 500 &&
              Tone(solo, .1, 880) < 5 && Tone(solo, 1.85, 880) < 5 &&
              Tone(solo, .27, 880) / peak is > .04 and < .4 &&
              Tone(solo, 1.68, 880) / peak is > .04 and < .4, "Audio-only track, delayed start and fades");
        var mix = Project.Create(Path.Combine(dir, "mix.json"), small, 1, 96, 54, true, []);
        Check(mix.Freeze(.25, .25) && mix.SetMix(track.Mix with
            { MainVolume = .5, MusicVolume = .4, Offset = -.9, FadeIn = 0, FadeOut = 0 }), "Negative audio offset");
        await Exporter.ExportAsync(mix, styled, ffmpeg, new ExportOptions(60), null, default);
        var both = await Audio(styled);
        var baseline = await Audio(b);
        Check(Math.Abs(both.Length - 60000) < 1024 &&
              Tone(both, .1, 440) / Tone(baseline, .1, 440) is > .45 and < .55 &&
              Tone(both, .1, 880) / peak is > .45 and < .55 &&
              Tone(both, .35, 440) < 15 && Tone(both, .35, 880) > 200 &&
              Tone(both, .85, 440) > 200 && Tone(both, .85, 880) < 15, "Mixed gains and music across hold");
        Console.WriteLine("PASS local audio import, project, gains, positive/negative offset, fades, silent source, hold and titles");

        await Run("-i", small, "-vf", "scale=3840:2160:flags=neighbor", "-c:v", "libx264",
            "-threads:v", "2", "-preset", "ultrafast", "-c:a", "copy", large);
        var uhd = Project.Create(Path.Combine(dir, "4k.json"), large, 1, 3840, 2160, true, []);
        var checkedFailure = false;
        foreach (var encoder in Enum.GetValues<ExportEncoder>())
        {
            var settings = new ExportOptions(60, ExportResolution.UHD4K, ExportQuality.High, encoder);
            var destination = Path.Combine(dir, $"{encoder}-4k60.mp4");
            if (!await Exporter.ProbeEncoderAsync(ffmpeg, encoder, 3840, 2160, 60, default))
            {
                Check(encoder != ExportEncoder.Software, "Software encoder is required");
                Console.WriteLine($"SKIP {encoder} unavailable at 3840×2160 / 60 fps");
                if (!checkedFailure)
                {
                    await File.WriteAllTextAsync(destination, "previous export");
                    try
                    {
                        await Exporter.ExportAsync(uhd, destination, ffmpeg, settings, null, default);
                        throw new Exception("Unavailable encoder was silently changed");
                    }
                    catch (IOException ex) when (ex.Message.Contains("软件编码")) { }
                    Check(await File.ReadAllTextAsync(destination) == "previous export", "Prior output preserved");
                    File.Delete(destination);
                    checkedFailure = true;
                }
                continue;
            }
            var timer = Stopwatch.StartNew();
            await Exporter.ExportAsync(uhd, destination, ffmpeg, settings, null, default);
            timer.Stop();
            await Verify(destination, 3840, 2160, 60, 60, i => i);
            Console.WriteLine($"PASS {encoder} 3840×2160 / 60 unique frames, timestamps, AAC, " +
                $"synthetic 1s export including preflight {timer.Elapsed.TotalSeconds:F2}s");
        }

        async Task<short[]> Audio(string path)
        {
            var bytes = await Run("-i", path, "-map", "0:a:0", "-ac", "1", "-ar", "48000", "-f", "s16le", "-");
            return MemoryMarshal.Cast<byte, short>(bytes).ToArray();
        }

        static double Tone(short[] pcm, double start, int hz)
        {
            double x = 0, y = 0;
            int first = (int)(48000 * start);
            for (int i = 0; i < 2400; i++)
            {
                var phase = Math.Tau * hz * i / 48000;
                x += pcm[first + i] * Math.Cos(phase);
                y += pcm[first + i] * Math.Sin(phase);
            }
            return Math.Sqrt(x * x + y * y) / 1200;
        }

        async Task Verify(string path, int w, int h, int fps, int count, Func<int, int> expected)
        {
            var luma = await Run("-i", path, "-map", "0:v:0", "-vf",
                $"select='eq(iw,{w})*eq(ih,{h})*lt(abs(t-n/{fps}),0.00001)'," +
                "scale=96:54:flags=neighbor,format=yuv420p,extractplanes=y",
                "-fps_mode", "passthrough", "-f", "rawvideo", "-");
            Check(luma.Length == 96 * 54 * count, $"Dimensions, frame count or PTS failed for {path}");
            for (var i = 0; i < count; i++)
            {
                var bits = 0;
                for (var bit = 0; bit < 6; bit++)
                    if (luma[(i * 54 + 27) * 96 + bit * 16 + 8] > 128) bits |= 1 << bit;
                Check(bits == expected(i), $"{path} frame {i}: expected source #{expected(i)}, got #{bits}");
            }
            var pcm = await Audio(path);
            Check(Math.Abs(pcm.Length - count * 48000 / fps) < 1024, $"Audio length: {path}");
            if (path == portrait)
                Check(Enumerable.Range(17000, 7000).Max(i => Math.Abs((int)pcm[i])) < 6, "Silent hold");
            else
                Check(Math.Abs(Enumerable.Range(12000, 24000).Count(i => pcm[i] < 0 && pcm[i + 1] >= 0) * 2 - 440) < 10,
                    $"AAC tone: {path}");
        }

        async Task<byte[]> Run(params string[] args)
        {
            var start = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true, RedirectStandardOutput = true
            };
            foreach (var arg in new[] { "-nostdin", "-loglevel", "error", "-threads", "2",
                                        "-filter_threads", "2" }.Concat(args)) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            using var bytes = new MemoryStream();
            await process.StandardOutput.BaseStream.CopyToAsync(bytes);
            await process.WaitForExitAsync();
            Check(process.ExitCode == 0, await error);
            return bytes.ToArray();
        }
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }
}
