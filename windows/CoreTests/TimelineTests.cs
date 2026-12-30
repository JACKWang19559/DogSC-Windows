using DogSC.Core;

internal static class TimelineTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static bool Same(Viewport a, Viewport b) =>
        Math.Abs(a.Scale - b.Scale) < 1e-8 && Math.Abs(a.OffsetX - b.OffsetX) < 1e-8 &&
        Math.Abs(a.OffsetY - b.OffsetY) < 1e-8;

    public static void Run(string dir)
    {
        var folder = Directory.CreateDirectory(Path.Combine(dir, "多段剪辑")).FullName;
        var json = Path.Combine(folder, "project.json");
        string Placeholder(string name)
        {
            var path = Path.Combine(folder, name);
            File.WriteAllText(path, name);
            return path;
        }

        // The fixtures here exercise document editing only. No real media is decoded.
        var a = Placeholder("A.mp4");
        var b = Placeholder("B.mp4");
        var c = Placeholder("C.mp4");
        File.WriteAllText(json, """
            {"Version":1,"Video":"A.mp4","Duration":6,"Width":640,"Height":360,"HasAudio":false,
            "Samples":[{"Time":0.4,"X":0.1,"Y":0.5,"Click":true},{"Time":4.4,"X":0.9,"Y":0.5,"Click":true}],
            "Edit":{"Clips":[{"Start":0,"End":2,"Speed":1},{"Start":4,"End":6,"Speed":1}],
            "ManualFocus":[],"AutoZoom":true,"ZoomScale":1.6,"TransitionDuration":0.7}}
            """);
        var p = Project.Load(json);
        Check(p.Sources.Count == 1 && !p.HasAudio && p.TimelineDuration == 4, "Open v0.1");
        Check(!p.MoveClip(0, 0) && !p.MoveClip(-1, 1) && !p.MoveClip(0, 2) && !p.CanUndo,
            "Invalid moves do not create history");
        Check(p.MoveClip(1, 0) && p.SourceTimeAt(1) == 5 && p.SourceTimeAt(2) == 0 &&
            p.ViewportAt(1.1).OffsetX > .59 && p.ViewportAt(2).Scale == 1 &&
            p.ViewportAt(3.1).Scale > 1.59 && p.ViewportAt(3.1).OffsetX == 0, "Reordered click tracks");
        Check(p.AddFocus(2.8, .3, .6), "Manual focus on original");
        var second = new VideoSource(b, 2, 320, 180, true, [new(.4, .8, .3, true)], [.4, 1.5]);
        var third = new VideoSource(c, 3, 360, 640, false, []);
        Check(p.Append([second, third], [new(0, 2), new(0, 3, 1.5, 1)], [new(.8, .9, .7, false)]) &&
              p.Sources.Count == 3 && p.Sources[1].Samples[0].SourceIndex == 1 &&
              p.Clips.Count == 4 && p.Clips[3].SourceIndex == 2 && p.HasAudio &&
              p.ManualFocus[1].SourceIndex == 1 && p.TimelineDuration == 8, "Append imported edits");
        Check(p.Undo() && p.Sources.Count == 1 && p.ManualFocus.Count == 1 && !p.HasAudio &&
              p.Redo() && p.Sources.Count == 3 && p.ManualFocus.Count == 2, "Atomic append history");
        Check(p.MoveClip(2, 0) && p.SetSpeed(0, 2) && p.TimelineDuration == 7 &&
              p.SourceTimeAt(.25) == .5 && p.ViewportAt(.4).OffsetX > .59 &&
              p.ViewportAt(1).Scale == 1, "Speed and cut between sources");
        Check(p.Delete(0) && !p.HasAudio && p.ManualFocus.Single().SourceIndex == 0 &&
              p.Undo() && p.HasAudio, "Deleting one recording preserves another's focus at same source time");

        try
        {
            p.Append([second with { VideoFile = Path.Combine(dir, "outside.mp4") }]);
            throw new Exception("Accepted an out-of-project path");
        }
        catch (InvalidDataException) { }
        try
        {
            p.Append([second], [new Clip(0, 1, SourceIndex: 1)]);
            throw new Exception("Accepted index outside import batch");
        }
        catch (InvalidDataException) { }
        Check(p.Sources.Count == 3 && p.Clips.Count == 4 && p.CanRedo, "Failed imports leave history unchanged");

        var q = Project.Create(Path.Combine(folder, "hold.json"), a, 6, 640, 360, true,
            [new(.4, .9, .3, true), new(4.4, .5, .5, true)]);
        var before = Enumerable.Range(0, 180).Select(i => q.ViewportAt(i / 30d)).ToArray();
        Check(q.Freeze(.8) && q.TimelineDuration == 8 && q.Clips[1].IsFreeze &&
              q.SourceTimeAt(1.5) == .8 && !q.SetSpeed(1, 2) && !q.AddFocus(1, .1, .1) &&
              !q.Freeze(1) && !q.SetFreezeDuration(1, double.NaN), "Silent still editing rules");
        Check(q.Undo() && q.Clips.Count == 1 && q.Redo() && q.SetFreezeDuration(1, 1.5) &&
              q.Split(1.3) && q.Clips[1].Duration == .5 && q.Clips[2].Duration == 1, "Resize and split still");
        for (var i = 0; i < 225; i++)
        {
            var sample = i < 24 ? i : i < 69 ? 24 : i - 45;
            Check(Same(q.ViewportAt(i / 30d), before[sample]), $"Camera pause and resume frame {i}");
        }
        Check(q.Delete(3) && q.Delete(0) && !q.HasAudio &&
              Same(q.ViewportAt(1.5), before[24]) && q.Undo() && q.Undo(), "Still survives both neighboring cuts");
        Check(q.Freeze(q.TimelineDuration) && q.SourceTimeAt(q.TimelineDuration) == 179d / 30 &&
              q.Freeze(0) && q.SourceTimeAt(0) == 0, "Freeze at either edge");
        Check(p.Append(q.Sources, q.Clips, q.ManualFocus) && p.Clips[^1].SourceIndex == 3 &&
              Same(p.ViewportAt(10), before[24]), "Import holds from another project");
        p.Save();
        var data = File.ReadAllText(json);
        Check(!data.Contains(folder) && data.Contains("\"Version\":5"), "Relative v1.0 document");
        var moved = Path.Combine(dir, "搬迁后的多段工程");
        Directory.Move(folder, moved);
        var copy = Project.Load(Path.Combine(moved, "project.json"));
        Check(copy.Sources[1].Markers.SequenceEqual([.4, 1.5]) &&
            copy.Sources[1].VideoFile == Path.Combine(moved, "B.mp4") && copy.Clips.SequenceEqual(p.Clips) &&
            copy.ManualFocus.SequenceEqual(p.ManualFocus) && Same(copy.ViewportAt(10), before[24]),
            "Move and reopen all sources, holds, markers, speeds and focus");
        Console.WriteLine("PASS legacy import, reorder, speed, camera continuity through holds, history and relocation");
    }
}
