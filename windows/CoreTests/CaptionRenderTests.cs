using System.Diagnostics;
using DogSC.Core;

internal static class CaptionRenderTests
{
    private const int Width = 480, Height = 270, Frames = 84;

    public static async Task RunAsync(string dir, string ffmpeg)
    {
        Directory.CreateDirectory(dir);
        var video = Path.Combine(dir, "纯灰横屏.mp4");
        using (var generator = Start(ffmpeg, "-f", "lavfi", "-i",
            $"color=c=0x606060:s={Width}x{Height}:r=30:d=3", "-pix_fmt", "yuv420p",
            "-c:v", "libx264", "-threads", "2", "-y", video))
        {
            await generator.WaitForExitAsync();
            Check(generator.ExitCode == 0, await generator.StandardError.ReadToEndAsync());
        }

        var project = Project.Create(Path.Combine(dir, "project.json"), video, 3, Width, Height, false, []);
        Check(project.Split(1) && project.SetSpeed(1, 2) && project.Freeze(.6, .8), "timeline fixture");
        // Frames 18..41 hold one source image, frame 54 starts the 2x clip. The first
        // two cues change inside that hold. The third crosses both following edits.
        Caption[] cues =
        [
            new(6d / 30, 24d / 30, "开始录制", "Start recording"),
            new(27d / 30, 39d / 30, "定格画面", "Frozen frame"),
            new(39d / 30, 62d / 30, "保存", "Save"),
            new(69d / 30, 79d / 30, "已完成")
        ];
        Check(project.SetCaptions(cues), "set captions");
        project.CaptionStyle = new CaptionStyle(Size: 8);
        project.Save();
        project = Project.Load(project.ProjectFile);
        Check(!project.Sources[0].Visuals.HasEffects && Math.Abs(project.TimelineDuration - Frames / 30d) < 1e-7 &&
              project.CaptionStyle == new CaptionStyle(Size: 8), "standalone caption path and saved style");

        // A flat canvas makes it possible to compare the actual glyph shapes with
        // the same Skia composition used in the editor, even after lossy H.264.
        var raw = new byte[Width * Height * 4];
        for (int i = 0; i < raw.Length; i += 4)
        {
            raw[i] = raw[i + 1] = raw[i + 2] = 96;
            raw[i + 3] = 255;
        }
        var expected = new byte[raw.Length];
        var actual = new byte[raw.Length];
        using var compositor = new FrameCompositor(Width, Height);
        await Verify("双语");
        project.CaptionStyle = new CaptionStyle(Bilingual: false, Size: 6, Bottom: 32, Box: false);
        await Verify("原文描边");
        project.CaptionStyle = new CaptionStyle(Visible: false);
        await Verify("隐藏");
        Console.WriteLine("PASS captions: 252 decoded frames vs Skia, bilingual, outline, hidden, blanks, freeze and speed changes");

        async Task Verify(string label)
        {
            var output = Path.Combine(dir, label + ".mp4");
            await Exporter.ExportAsync(project, output, ffmpeg, null, CancellationToken.None);
            using var decoder = Start(ffmpeg, "-i", output, "-map", "0:v:0", "-pix_fmt", "bgra",
                "-fps_mode", "passthrough", "-threads", "1", "-c:v", "rawvideo", "-f", "rawvideo", "pipe:1");
            var errors = decoder.StandardError.ReadToEndAsync();
            var pipe = decoder.StandardOutput.BaseStream;
            try
            {
                for (int f = 0; f < Frames; f++)
                {
                    await pipe.ReadExactlyAsync(actual);
                    var cue = cues.FirstOrDefault(x => x.Start <= f / 30d && f / 30d < x.End);
                    var style = project.CaptionStyle;
                    compositor.Render(project.Sources[0], project.SourceTimeAt(f / 30d), project.ViewportAt(f / 30d),
                        raw, Width, Height, null, 0, 0, expected, cue, style);
                    CheckFrame(actual, expected, cue, style, $"{label} frame {f}");
                }
                Check(await pipe.ReadAsync(new byte[1]) == 0, "extra frame");
                await decoder.WaitForExitAsync();
                Check(decoder.ExitCode == 0, await errors);
            }
            finally { if (!decoder.HasExited) decoder.Kill(); }
        }
    }

    private static void CheckFrame(byte[] pixels, byte[] reference, Caption? cue, CaptionStyle style, string label)
    {
        int white = 0, mint = 0, dark = 0, mismatch = 0, lowest = -1;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
            if (g > 210 && b > 205 && r > 205)
            {
                white++;
                lowest = i / (4 * Width);
            }
            if (g > 195 && b > 165 && g - r > 32 && b - r > 18) mint++;
            if (g < 60) dark++;
            if (Math.Abs(g - reference[i + 1]) > 42) mismatch++;
        }
        if (cue == null || !style.Visible)
        {
            Check(white + mint + dark + mismatch == 0, $"{label} contains unexpected lettering");
            return;
        }
        Check(white > 30, $"{label} missing original");
        bool hasTranslation = style.Bilingual && cue.Translation.Length > 0;
        Check(hasTranslation ? mint > 15 : mint == 0, $"{label} translation pixels {mint}");
        Check(style.Box ? dark > 1200 : dark > 15 && dark < 1200, $"{label} backing pixels {dark}");
        Check(style.Bottom == 32 ? lowest < Height * .7 : lowest > Height * .70, $"{label} position {lowest}");
        Check(mismatch < 30 + (white + mint) / 10, $"{label} wrong glyphs or timing ({mismatch} mismatched pixels)");
    }

    private static Process Start(string exe, params string[] args)
    {
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in new[] { "-nostdin", "-hide_banner", "-loglevel", "error" }.Concat(args))
            start.ArgumentList.Add(arg);
        return Process.Start(start) ?? throw new IOException("FFmpeg start failed.");
    }

    private static void Check(bool pass, string message)
    {
        if (!pass) throw new Exception("Caption render: " + message);
    }
}
