using System.Text.Json.Nodes;
using DogSC.Core;

internal static class CaptionTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static void Track(Project p, params Caption[] expected)
    {
        Check(p.Captions.Count == expected.Length, "Caption count");
        for (int i = 0; i < expected.Length; i++)
        {
            var a = p.Captions[i];
            var b = expected[i];
            Check(Math.Abs(a.Start - b.Start) < 1e-8 && Math.Abs(a.End - b.End) < 1e-8 &&
                a.Text == b.Text && a.Translation == b.Translation, $"Caption #{i}: got {a}, expected {b}");
            Check(p.CaptionAt((a.Start + a.End) / 2) == a, "Lookup in edited time");
        }
    }

    private static void Animation(Project p)
    {
        foreach (var bad in new CaptionStyle[] { new(BoxOpacity: -1), new(BoxOpacity: 101),
            new(Motion: -1), new(Motion: 5) })
        {
            try { p.CaptionStyle = bad; throw new Exception("Invalid caption style accepted"); }
            catch (ArgumentOutOfRangeException) { }
        }
        Check(new CaptionStyle().PanelAlpha == 195 && new CaptionStyle(BoxOpacity: 0).PanelAlpha == 0 &&
            new CaptionStyle(BoxOpacity: 100).PanelAlpha == 255, "Legacy and endpoint panel alpha");
        Check(CaptionStyle.Reveal("👨‍👧e\u0301完", .2) == "👨‍👧" &&
            CaptionStyle.Reveal("👨‍👧e\u0301完", .5) == "👨‍👧e\u0301", "Reveal whole graphemes");
        var cue = new Caption(2, 4, "字幕动画", "Caption motion");
        var frame = Enumerable.Repeat((byte)255, 320 * 180 * 4).ToArray();
        using var compositor = new FrameCompositor(320, 180);
        byte[] Render(CaptionStyle style, double time)
        {
            var pixels = new byte[frame.Length];
            // Even during a freeze, animate in edited time, independent of the source frame.
            compositor.Render(p.Sources[0], .5, new(1, 0, 0), frame, 320, 180, null, 0, 0,
                pixels, cue, style, timelineTime: time);
            return pixels;
        }
        var full = Render(new(), 2);
        Check(p.CaptionStyle == CaptionStyle.Default && p.CaptionStyle.SoftPanel && p.CaptionStyle.Size == 4 &&
            p.CaptionStyle.BoxOpacity == 81, "New project has the neutral bilingual style");
        var neutral = Render(p.CaptionStyle, 2);
        static bool HasMint(byte[] pixels)
        {
            for (int i = 0; i < pixels.Length; i += 4)
                if (pixels[i + 1] > pixels[i + 2] + 32 && pixels[i] > 150) return true;
            return false;
        }
        Check(HasMint(full) && !HasMint(neutral) &&
            !neutral.SequenceEqual(Render(p.CaptionStyle with { Bilingual = false }, 2)) &&
            full.SequenceEqual(Render(new(), 2)), "Neutral translation and legacy style coexist");
        Check(!full.SequenceEqual(Render(new(BoxOpacity: 0), 2)), "Panel opacity changes rendered pixels");
        var entrances = new List<byte[]>();
        for (int motion = 0; motion <= 4; motion++)
        {
            var style = new CaptionStyle(Motion: motion);
            Check(full.SequenceEqual(Render(style, 3)), $"Motion {motion} settles to original caption");
            var entrance = Render(style, 2.09);
            Check(!entrances.Any(entrance.SequenceEqual), $"Motion {motion} has a distinct intermediate frame");
            entrances.Add(entrance);
        }
    }

    public static void Run(string dir)
    {
        var folder = Directory.CreateDirectory(Path.Combine(dir, "字幕测试")).FullName;
        var video = Path.Combine(folder, "screen.mp4");
        var second = Path.Combine(folder, "lecture.mp4");
        File.WriteAllText(video, "placeholder");
        File.WriteAllText(second, "placeholder");
        Project New(double duration = 12) => Project.Create(Path.Combine(folder, "project.json"),
            video, duration, 320, 180, false, []);
        var q = New();
        Animation(q);
        var imported = SubRip.Parse("\uFEFF1\r\n00:00:00,000 --> 00:00:01,250\r\n打开工程\r\nOpen project\r\n\r\n" +
            "00:00:01.25 --> 00:00:03.00\nSame language\nstill here\n\n" +
            "3\r00:00:11,500 --> 00:00:13,100\rSave\r保存\r\r" +
            "4\n00:00:14,000 --> 00:00:18,000\nOutside movie\n", q.TimelineDuration);
        Check(q.SetCaptions(imported.Reverse()), "Set sorted subtitles");
        Track(q, new(0,1.25,"打开工程","Open project"), new(1.25,3,"Same language\nstill here"), new(11.5,12,"Save","保存"));
        Check(q.CaptionAt(-1) == null && q.CaptionAt(1.25) == q.Captions[1] && q.CaptionAt(3) == null &&
              q.CaptionAt(12) == null && q.CaptionAt(double.NaN) == null, "Half-open lookup");
        var exported = SubRip.Format(q.Captions);
        Check(SubRip.Parse(exported, 12).SequenceEqual(q.Captions) &&
            !SubRip.Format(q.Captions, false).Contains("Open project") &&
            SubRip.Format([new(90000, 90000.5676, "Day two")]).Contains("25:00:00,568"),
            "SubRip round-trip, mono output, long timestamp");
        foreach (var bad in new[] { "", "1\nmissing timecodes\n", "00:00:61,000 --> 00:02:00,000\nBad",
            "00:00:01,000 --> 00:00:02,000\nA\n\n00:00:01,500 --> 00:00:03,000\nB",
            "00:00:00,000 --> 00:00:03,000\n", "00:00:13,000 --> 00:00:14,000\nOutside" })
        {
            try { SubRip.Parse(bad, 12); throw new Exception("Accepted malformed or out-of-range SRT"); }
            catch (InvalidDataException) { }
        }
        q.CaptionStyle = new(false, false, 9, 80, false, 21, 4);
        Check(q.CaptionAt(0) != null && q.Undo() && q.CaptionStyle == CaptionStyle.Default && q.Redo(),
            "Hidden captions remain editable, style history");
        q.Save();
        var saved = Project.Load(q.ProjectFile);
        Check(saved.Captions.SequenceEqual(q.Captions) && saved.CaptionStyle == q.CaptionStyle, "Persist styled captions");
        var legacy = JsonNode.Parse(File.ReadAllText(q.ProjectFile))!.AsObject();
        var previousStyle = legacy["Edit"]!["CaptionStyle"]!.AsObject();
        previousStyle.Remove("Motion");
        previousStyle.Remove("BoxOpacity");
        previousStyle.Remove("SoftPanel");
        File.WriteAllText(q.ProjectFile, legacy.ToJsonString());
        Check(Project.Load(q.ProjectFile).CaptionStyle == new CaptionStyle(false, false, 9, 80, false),
            "Legacy caption style defaults");
        legacy["Version"] = 3;
        legacy["Edit"]!.AsObject().Remove("Captions");
        legacy["Edit"]!.AsObject().Remove("CaptionStyle");
        var before = legacy.ToJsonString();
        File.WriteAllText(q.ProjectFile, before);
        var upgraded = Project.Load(q.ProjectFile);
        Check(upgraded.Captions.Count == 0 && upgraded.CaptionStyle == new CaptionStyle(), "v3 defaults");
        upgraded.Save();
        upgraded.Save();
        Check(File.ReadAllText(Path.ChangeExtension(q.ProjectFile, "v0.3.json")) == before &&
            Directory.GetFiles(folder, "project.v0.3*.json").Length == 1, "v3 first-save backup");

        var p = New();
        Check(p.SetCaptions([new(1, 3, "A", "甲"), new(4, 5, "B"), new(8, 9, "C")]) &&
              p.Freeze(2), "Insert hold within line");
        Track(p, new(1,5,"A","甲"), new(6,7,"B"), new(10,11,"C"));
        Check(p.SetFreezeDuration(1, 1) && p.Split(2.5) && p.Delete(1), "Resize and trim a hold");
        Track(p, new(1,3.5,"A","甲"), new(4.5,5.5,"B"), new(8.5,9.5,"C"));
        Check(p.Delete(1) && p.SetSpeed(0, 2), "Retime across a former hold");
        Track(p, new(.5,2,"A","甲"), new(3,4,"B"), new(7,8,"C"));
        Check(p.MoveClip(1, 0), "Move a span crossing a caption");
        Track(p, new(0,1,"A","甲"), new(2,3,"B"), new(6,7,"C"), new(10.5,11,"A","甲"));
        Check(p.Undo() && p.Freeze(3) && p.CaptionAt(3) == null && p.CaptionAt(5)?.Text == "B",
            "Hold at a caption boundary keeps the caption on its moving clip");

        var batch = New();
        foreach (int t in new[] { 1, 3, 5, 8, 11 }) batch.AddFocus(t, .25, .75);
        batch.SetCaptions([new(0, 1, "Before")]);
        batch.ClearHistory();
        Caption[] edits = [new(1,3,"a"), new(3,5,"b"), new(5,10,"c","丙"), new(10,12,"d")];
        Check(batch.ApplyEdit([new(7,9), new(2,4)], edits) && batch.TimelineDuration == 8 &&
              batch.SourceTimeAt(2) == 4 && batch.SourceTimeAt(5) == 9 &&
              batch.ManualFocus.Select(f => f.Time).SequenceEqual([1d,5,11]), "Pre-cut batch times and source focus");
        Track(batch, new(1,2,"a"), new(2,3,"b"), new(3,6,"c","丙"), new(6,8,"d"));
        Check(batch.Undo() && !batch.CanUndo && batch.Captions.Single().Text == "Before" &&
            batch.Clips.Count == 1 && batch.ManualFocus.Count == 5, "One undo for all cuts and text");
        Check(!batch.ApplyEdit([new(0,12)], edits) && !batch.ApplyEdit([new(0,2),new(1,3)], edits) &&
            !batch.ApplyEdit([new(-1,3)], edits) && !batch.ApplyEdit([new(1,13)], edits) &&
            !batch.ApplyEdit([new(.001,5)], edits) && !batch.ApplyEdit([new(1,2)], [new(0,1,"")]) &&
            !batch.SetCaptions([new(double.NaN,2,"bad")]) && !batch.SetCaptions([new(0,3,"a"),new(2,4,"b")]) &&
            !batch.CanUndo && batch.CanRedo && batch.Captions.Single().Text == "Before" && batch.Redo(),
            "Invalid transactions never overwrite edits or clear redo");
        var combo = New(6);
        Check(combo.SetSpeed(0,2) && combo.Append([new(second,4,640,360,true,[])],
            [new(0,4,.5)], captions:[new(0,2,"part two","第二段")]), "Append with captions");
        Track(combo, new Caption(3,5,"part two","第二段"));
        Check(combo.Freeze(4) && combo.ApplyCuts([new(2,4.5),new(6.5,8)]) &&
            combo.TimelineDuration == 9 && combo.Clips.Count == 4 && combo.Clips[1].FreezeDuration == 1.5 &&
            combo.Clips[3].SourceIndex == 1 && combo.Clips[3].Start == 1.5, "Cross-source cuts through speed and freeze");
        Track(combo, new Caption(2,4,"part two","第二段"));
        Check(combo.ApplyEdit([], []) && combo.Captions.Count == 0 && combo.Undo() && combo.Captions.Count == 1,
            "Explicit clear and restore");
        Console.WriteLine("PASS bilingual SubRip, v3 upgrade, caption retiming, multi-source edits and atomic cut transactions");
    }
}
