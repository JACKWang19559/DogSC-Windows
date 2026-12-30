using System.Collections.Immutable;

namespace DogSC.Core;

public sealed partial class Project
{
    public IReadOnlyList<Caption> Captions => _edit.Captions;

    public CaptionStyle CaptionStyle
    {
        get => _edit.CaptionStyle;
        set
        {
            if (value == null || !value.IsValid) throw new ArgumentOutOfRangeException(nameof(value));
            Commit(_edit with { CaptionStyle = value });
        }
    }

    // Available even when hidden so an editor can still select and correct the cue.
    public Caption? CaptionAt(double time)
    {
        var track = _edit.Captions;
        int i = CaptionTrack.LowerBound(track, time);
        return i < track.Length && track[i].Start <= time ? track[i] : null;
    }

    public bool SetCaptions(IEnumerable<Caption> captions) =>
        captions != null && CaptionTrack.TryNormalize(captions, TimelineDuration, out var track) &&
        !_edit.Captions.SequenceEqual(track) && Commit(_edit with { Captions = track });

    private bool Retime(int index, Clip replacement)
    {
        double start = _edit.Clips.Take(index).Sum(c => c.Duration);
        double end = start + _edit.Clips[index].Duration;
        double total = TimelineDuration;
        CaptionSpan[] spans = [new(0, start, start), new(start, end, replacement.Duration),
            new(end, total, total - end)];
        return Commit(_edit with
        {
            Clips = _edit.Clips.SetItem(index, replacement),
            Captions = CaptionTrack.Remap(_edit.Captions, spans),
            Titles = RemapTitles(spans)
        });
    }

    public bool ApplyCuts(IReadOnlyList<CutRange> cuts) => ApplyEdit(cuts, null);

    /// <summary>Both arguments are in the original timeline coordinates. Null retains the old text,
    /// an empty list removes it. No changes are committed until the complete edit is valid.</summary>
    public bool ApplyEdit(IReadOnlyList<CutRange> cuts, IReadOnlyList<Caption>? captions) =>
        PrepareEdit(cuts, captions) is { } edit && Commit(edit);

    internal object EditIdentity => _edit;
    internal bool CanApplyEdit(IReadOnlyList<CutRange> cuts, IReadOnlyList<Caption>? captions) =>
        PrepareEdit(cuts, captions) != null;

    private Edit? PrepareEdit(IReadOnlyList<CutRange> cuts, IReadOnlyList<Caption>? captions)
    {
        if (cuts == null) return null;
        var duration = TimelineDuration;
        var track = _edit.Captions;
        if (captions != null && !CaptionTrack.TryNormalize(captions, duration, out track)) return null;
        if (cuts.Count == 0)
            return _edit.Captions.SequenceEqual(track) ? null : _edit with { Captions = track };

        // Compute the complement once. Later cuts are never applied to an already shortened movie.
        var ordered = cuts.ToArray();
        if (ordered.Any(c => c == null || !(c.Start >= 0 && c.End - c.Start > Epsilon && c.End <= duration + Epsilon)))
            return null;
        Array.Sort(ordered, (a, b) => a.Start.CompareTo(b.Start));
        var kept = new List<CaptionSpan>(ordered.Length + 1);
        double cursor = 0;
        foreach (var cut in ordered)
        {
            if (cut.Start < cursor - Epsilon) return null;
            if (cut.Start > cursor + Epsilon) kept.Add(new(cursor, cut.Start, cut.Start - cursor));
            cursor = cut.End;
        }
        if (duration > cursor + Epsilon) kept.Add(new(cursor, duration, duration - cursor));
        if (kept.Count == 0) return null;

        var clips = ImmutableArray.CreateBuilder<Clip>();
        double time = 0;
        int next = 0;
        foreach (var clip in _edit.Clips)
        {
            double end = time + clip.Duration;
            while (next < kept.Count && kept[next].End <= time + Epsilon) next++;
            for (int j = next; j < kept.Count && kept[j].Start < end - Epsilon; j++)
            {
                double a = Math.Max(time, kept[j].Start);
                double b = Math.Min(end, kept[j].End);
                bool wholeStart = a <= time + Epsilon, wholeEnd = b >= end - Epsilon;
                if (wholeStart && wholeEnd)
                    clips.Add(clip);
                else if (clip.IsFreeze)
                {
                    if (!ValidFreeze(b - a)) return null;
                    clips.Add(clip with { FreezeDuration = b - a });
                }
                else
                {
                    var from = wholeStart ? clip.Start : clip.Start + (a - time) * clip.Speed;
                    var to = wholeEnd ? clip.End : clip.Start + (b - time) * clip.Speed;
                    if (to - from < Frame * Math.Max(1, clip.Speed) - Epsilon) return null;
                    clips.Add(clip with { Start = from, End = to });
                }
            }
            time = end;
        }
        if (clips.Count == 0) return null;
        var remaining = clips.ToImmutable();
        return _edit with
        {
            Clips = remaining,
            Captions = CaptionTrack.Remap(track, kept),
            Titles = RemapTitles(kept),
            ManualFocus = KeepFocus(remaining)
        };
    }

    private ImmutableArray<PointerSample> KeepFocus(ImmutableArray<Clip> clips)
    {
        if (_edit.ManualFocus.IsEmpty) return [];
        // Focus is stored in source order. A still has its own crop and must not retain
        // a pointer event whose original moving footage was removed.
        var ranges = clips.Where(c => !c.IsFreeze).OrderBy(c => c.SourceIndex).ThenBy(c => c.Start).ToArray();
        var kept = ImmutableArray.CreateBuilder<PointerSample>();
        int next = 0;
        foreach (var p in _edit.ManualFocus)
        {
            while (next < ranges.Length && (ranges[next].SourceIndex < p.SourceIndex ||
                (ranges[next].SourceIndex == p.SourceIndex && ranges[next].End <= p.Time))) next++;
            if (next == ranges.Length) break;
            if (ranges[next].SourceIndex == p.SourceIndex && ranges[next].Start <= p.Time) kept.Add(p);
        }
        return kept.ToImmutable();
    }
}
