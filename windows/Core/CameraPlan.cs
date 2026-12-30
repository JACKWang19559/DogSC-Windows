namespace DogSC.Core;

/// <summary>For either axis: normalized output = normalized source * Scale - Offset.</summary>
public readonly record struct Viewport(double Scale, double OffsetX, double OffsetY);

// Store crops in source space so each edge can be interpolated directly by the video filter.
internal readonly record struct Crop(double Left, double Top, double Size)
{
    public static readonly Crop Full = new(0, 0, 1);

    public static Crop Centered(double x, double y, double scale)
    {
        var size = 1 / scale;
        return new Crop(Math.Clamp(x - size / 2, 0, 1 - size),
                        Math.Clamp(y - size / 2, 0, 1 - size), size);
    }
}

internal sealed record Move(double Start, double End, Crop From, Crop To, double? ResumeFrom = null)
{
    // A resumed move becomes active at Start but keeps its original position on the cosine curve.
    public double EaseStart => ResumeFrom ?? Start;

    // The perspective filter uses the same raised cosine on each crop edge.
    public Viewport At(double time)
    {
        var t = End > EaseStart ? Math.Clamp((time - EaseStart) / (End - EaseStart), 0, 1) : 1;
        var weight = (1 - Math.Cos(Math.PI * t)) / 2;
        double Mix(double a, double b) => a + weight * (b - a);
        var scale = 1 / Mix(From.Size, To.Size);
        return new Viewport(scale, Mix(From.Left, To.Left) * scale, Mix(From.Top, To.Top) * scale);
    }
}

internal sealed class CameraPlan
{
    private sealed record Cue(double Start, double Last, Crop Target, bool Manual);
    private readonly List<Move> _moves = [new Move(0, 0, Crop.Full, Crop.Full)];
    public IReadOnlyList<Move> Moves => _moves;

    public Viewport At(double time)
    {
        var low = 0;
        var high = _moves.Count;
        while (high > low + 1)
        {
            var middle = (low + high) / 2;
            if (_moves[middle].Start <= time) low = middle;
            else high = middle;
        }
        return _moves[low].At(time);
    }

    public static CameraPlan Build(Project project)
    {
        var plan = new CameraPlan();
        var clips = project.Clips.Where(c => !c.IsFreeze).ToArray();
        if (project.ZoomScale != 1) plan.PlanMotion(project, clips);
        return clips.Length == project.Clips.Count ? plan : plan.AddHolds(project.Clips);
    }

    private void PlanMotion(Project project, IReadOnlyList<Clip> clips)
    {
        var manual = project.ManualFocus.ToLookup(p => p.SourceIndex);
        var tracks = project.Sources.Select((source, index) => project.AutoZoom
            ? source.Samples.Where(s => s.Click).Concat(manual[index]).OrderBy(s => s.Time).ToArray()
            : manual[index].ToArray()).ToArray();
        var transition = project.TransitionDuration;
        var cues = new List<Cue>();
        var time = 0d;
        var groupStart = 0d;
        for (var i = 0; i < clips.Count; i++)
        {
            var clip = clips[i];
            // Clips may run in any order, including two cuts of a single recording in reverse order.
            var track = tracks[clip.SourceIndex];
            var lo = 0;
            var hi = track.Length;
            while (lo < hi)
            {
                var mid = lo + (hi - lo) / 2;
                if (track[mid].Time < clip.Start) lo = mid + 1;
                else hi = mid;
            }
            for (var j = lo; j < track.Length && track[j].Time < clip.End; j++)
            {
                var point = track[j];
                var t = time + (point.Time - clip.Start) / clip.Speed;
                var target = Crop.Centered(point.X, point.Y, project.ZoomScale);
                // As in AutoZoomPlanner, anticipate automatic clicks by 18% of the ease-in.
                // A hand-placed focus should already be framed when the playhead reaches it.
                var start = Math.Max(groupStart, t - transition * (point.Click ? 0.18 : 1));
                if (cues.Count > 0 && point.Click)
                {
                    var prev = cues[^1];
                    var nearby = Math.Abs(target.Left - prev.Target.Left) < 0.04 &&
                                 Math.Abs(target.Top - prev.Target.Top) < 0.04;
                    if ((nearby && t - prev.Last < 0.9) || (prev.Manual && t - prev.Last < 0.25))
                    {
                        cues[^1] = prev with { Last = t };
                        continue;
                    }
                }
                while (cues.Count > 0 && cues[^1].Start >= start) cues.RemoveAt(cues.Count - 1);
                cues.Add(new Cue(start, t, target, !point.Click));
            }
            time += clip.Duration;
            // A split alone must not interrupt an existing zoom. A deletion *is* a camera cut.
            if (i + 1 < clips.Count && clip.SourceIndex == clips[i + 1].SourceIndex &&
                clip.End == clips[i + 1].Start) continue;
            AddGroup(cues, groupStart, time, transition);
            cues.Clear();
            groupStart = time;
        }
    }

    // Build the moving footage first. Inserting a still pauses the camera clock instead of
    // shortening the preceding animation or firing the same source click a second time.
    private CameraPlan AddHolds(IReadOnlyList<Clip> clips)
    {
        var result = new CameraPlan();
        var next = 1; // both plans begin with the unchanged full frame
        double movingTime = 0, delay = 0;
        for (var i = 0; i < clips.Count; i++)
        {
            var clip = clips[i];
            if (!clip.IsFreeze)
            {
                movingTime += clip.Duration;
                while (next < _moves.Count && _moves[next].Start < movingTime)
                {
                    var move = _moves[next++];
                    result._moves.Add(move with { Start = move.Start + delay, End = move.End + delay });
                }
                continue;
            }
            var start = movingTime + delay;
            var crop = clip.FrozenView is { } view
                ? new Crop(view.OffsetX / view.Scale, view.OffsetY / view.Scale, 1 / view.Scale)
                : Crop.Full;
            result._moves.Add(new Move(start, start, crop, crop));
            delay += clip.Duration;
            if (i + 1 == clips.Count || clips[i + 1].IsFreeze) continue;
            var active = _moves[next - 1];
            var end = movingTime + delay;
            result._moves.Add(active.End <= movingTime
                ? new Move(end, end, active.To, active.To)
                : active with { Start = end, End = active.End + delay, ResumeFrom = active.Start + delay });
        }
        return result;
    }

    private void AddGroup(List<Cue> cues, double start, double end, double transition)
    {
        var current = Crop.Full;
        if (_moves[^1].To != current || _moves[^1].End > start)
            _moves.Add(new Move(start, start, current, current));
        for (var i = 0; i < cues.Count; i++)
        {
            var cue = cues[i];
            var next = i + 1 < cues.Count ? cues[i + 1].Start : end;
            var arrival = Math.Min(cue.Start + transition, next);
            if (cue.Manual) arrival = Math.Min(arrival, cue.Last);
            if (current != cue.Target) _moves.Add(new Move(cue.Start, arrival, current, cue.Target));
            current = cue.Target;
            var release = Math.Max(cue.Last + 0.9, arrival);
            if (release + transition <= next || (i == cues.Count - 1 && release < end))
            {
                _moves.Add(new Move(release, release + transition, current, Crop.Full));
                current = Crop.Full;
            }
        }
    }
}
