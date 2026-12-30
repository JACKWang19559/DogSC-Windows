using DogSC.Core;
using SkiaSharp;

internal static class TitleTests
{
    public static void Run(string dir)
    {
        Directory.CreateDirectory(dir);
        var video = Path.Combine(dir, "标题示例.mp4");
        File.WriteAllBytes(video, []);
        var project = Project.Create(Path.Combine(dir, "project.json"), video, 6, 480, 270, false, []);
        var step = new TitleCue(1, 4, "收藏到相册", Subtitle: "把喜欢的照片放在一起", X: .31, Number: 2);
        var keys = new TitleCue(2, 3, "Ctrl + S", TitleKind.Keys, Y: .81, Typeface: TitleFont.Mono);
        Check(project.SetTitles([step, keys]) && project.TitlesAt(2).Count == 2 &&
              project.TitlesAt(3).Single() == step && project.TitlesAt(4).Count == 0, "layered timing");
        Check(!project.SetTitles([step with { X = double.NaN }]) &&
              !project.SetTitles([step with { End = 7 }]) &&
              !project.SetTitles([step with { Text = "\0" }]) &&
              !project.SetTitles([step with { Kind = (TitleKind)64 }]), "invalid titles");
        Check(project.Split(3) && project.SetSpeed(1, 2) &&
              project.Titles.SequenceEqual([step with { End = 3.5 }, keys]), "retime through split");
        Check(project.Freeze(2.5, 1) && project.Titles.SequenceEqual([step with { End = 4.5 }, keys with { End = 4 }]),
            "hold extends active titles");
        Check(project.ApplyCuts([new CutRange(2.25, 3.25)]) &&
              project.Titles.SequenceEqual([step with { End = 3.5 }, keys]), "join surviving halves per layer");
        Check(project.Undo() && project.Redo() && project.Undo() && project.Undo() && project.Undo() &&
              project.Titles.SequenceEqual([step, keys]), "undo and redo");
        Check(project.MoveClip(0, 1) && project.Titles.Count == 3 && project.Titles[0] == step with { Start = 0, End = 1 } &&
              project.Titles[1] == step with { Start = 4, End = 6 } && project.Titles[2] == keys.ShiftForTest(3), "reorder");
        var appended = Path.Combine(dir, "额外素材.mp4");
        File.WriteAllBytes(appended, []);
        Check(project.Append([new VideoSource(appended, 6, 480, 270, false, [])], titles: [step, keys]) &&
              project.Titles[^1] == keys.ShiftForTest(6), "append offsets");
        project.Save();
        Check(Project.Load(project.ProjectFile).Titles.SequenceEqual(project.Titles), "save and reopen");
        const int width = 640, height = 360;
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        SKColor[] Paint(TitleCue title, double time)
        {
            canvas.Clear(SKColors.Transparent);
            TitlePainter.Draw(canvas, width, height, [title], time);
            canvas.Flush();
            return bitmap.Pixels;
        }
        var colors = Paint(step, 2);
        Check(colors.Count(c => c.Blue > 170 && c.Red < 90 && c.Alpha > 200) > 200, "blue number card");
        Check(colors.Count(c => c.Red > 230 && c.Alpha > 200) > 1200, "white card background");
        Check(Paint(step, 4).All(c => c.Alpha == 0) &&
            Paint(step with { Hidden = true }, 2).All(c => c.Alpha == 0) &&
            Paint(keys, 2.5).Count(c => c.Alpha > 230) > 800, "half-open interval and keycaps");
        var fade = step with { Kind = TitleKind.Heading, Motion = TitleMotion.Fade, Color = 0xffffff };
        Check(Paint(fade, 1).Max(c => c.Alpha) < Paint(fade, 2).Max(c => c.Alpha), "fade opacity");
        var rise = step with { Motion = TitleMotion.Rise };
        Check(TitlePainter.Bounds(rise, width, height, 1).Top > TitlePainter.Bounds(rise, width, height, 2).Top &&
              TitlePainter.Bounds(step, width, height, 1).Width < TitlePainter.Bounds(step, width, height, 2).Width,
              "animated hit bounds");
        var edge = TitlePainter.Bounds(step with { Text = new string('测', 85), X = 1 }, width, height, 2);
        Check(edge.Left >= -1e-3 && edge.Right <= width + 1e-3, "long title fits canvas");
        Console.WriteLine("PASS step cards, manual keys, motion bounds, timeline edits and project persistence");
    }

    private static TitleCue ShiftForTest(this TitleCue cue, double seconds) =>
        cue with { Start = cue.Start + seconds, End = cue.End + seconds };

    private static void Check(bool pass, string name)
    {
        if (!pass) throw new Exception("Title: " + name);
    }
}
