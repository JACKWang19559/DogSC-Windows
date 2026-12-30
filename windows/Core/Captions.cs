using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Serialization;

namespace DogSC.Core;

/// <summary>Half-open time range in seconds on the edited timeline.</summary>
public sealed record Caption(double Start, double End, string Text, string Translation = "")
{
    internal Caption Shift(double seconds) => this with { Start = Start + seconds, End = End + seconds };
}

public sealed record CaptionStyle(bool Visible = true, bool Bilingual = true, int Size = 5,
    int Bottom = 8, bool Box = true, int BoxOpacity = 76, int Motion = 0, bool SoftPanel = false,
    uint TextColor = 0xffffff, bool Bold = true)
{
    // Only newly created projects adopt the white bilingual style. Omitting
    // a field when deserializing older projects preserves the original mint.
    public static CaptionStyle Default { get; } = new(Size: 4, BoxOpacity: 81, SoftPanel: true);

    internal bool IsValid => Size is >= 2 and <= 9 && Bottom is >= 0 and <= 80 &&
        BoxOpacity is >= 0 and <= 100 && Motion is >= 0 and <= 4 && TextColor <= 0xffffff;

    // v0.4 used 195/255, displayed as 76%. Keep old projects pixel-identical.
    [JsonIgnore]
    public byte PanelAlpha => BoxOpacity == 76 ? (byte)195 : (byte)Math.Round(BoxOpacity * 255d / 100);

    public double Progress(Caption cue, double timelineTime)
    {
        if (Motion == 0 || cue.End <= cue.Start) return 1;
        var duration = Math.Min(Motion == 4 ? .65 : .24, (cue.End - cue.Start) * .5);
        return Math.Clamp((timelineTime - cue.Start) / duration, 0, 1);
    }

    public static string Reveal(string text, double progress)
    {
        if (progress >= 1 || text.Length == 0) return text;
        var starts = StringInfo.ParseCombiningCharacters(text);
        var count = Math.Max(1, (int)Math.Ceiling(progress * starts.Length));
        return count >= starts.Length ? text : text[..starts[count]];
    }
}

public sealed record CutRange(double Start, double End);

// A portion of the old timeline to play in the new order, possibly at a different speed.
internal readonly record struct CaptionSpan(double Start, double End, double Duration);

internal static class CaptionTrack
{
    private const double Epsilon = 1e-8;

    private static string Clean(string text) =>
        string.Join('\n', text.ReplaceLineEndings("\n").Split('\n',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static bool ValidText(string text) => text.Length <= 4096 &&
        !text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'));

    public static bool TryNormalize(IEnumerable<Caption> input, double duration, out ImmutableArray<Caption> result)
    {
        result = [];
        var sorted = input.ToArray();
        if (sorted.Length == 0) return true;
        if (sorted.Any(c => c == null)) return false;
        Array.Sort(sorted, (a, b) => a.Start.CompareTo(b.Start));
        double previous = 0;
        var items = ImmutableArray.CreateBuilder<Caption>(sorted.Length);
        foreach (var cue in sorted)
        {
            if (!(cue.Start >= 0 && cue.Start >= previous - Epsilon && cue.End <= duration + Epsilon) ||
                string.IsNullOrWhiteSpace(cue.Text) || !ValidText(cue.Text) || !ValidText(cue.Translation ?? ""))
                return false;
            var start = Math.Max(cue.Start, previous);
            var end = Math.Min(cue.End, duration);
            if (!(end > start)) return false;
            items.Add(cue with { Start = start, End = end, Text = Clean(cue.Text), Translation = Clean(cue.Translation ?? "") });
            previous = end;
        }
        result = items.MoveToImmutable();
        return true;
    }

    // Like the original editor, a cue already visible at insertion spans the still. A cue
    // starting right at the cut stays with the first frame of the following motion.
    public static ImmutableArray<Caption> InsertHold(ImmutableArray<Caption> track, double time, double length) =>
        track.Select(c => c.Start >= time - Epsilon ? c.Shift(length) :
            c.End > time + Epsilon ? c with { End = c.End + length } : c).ToImmutableArray();

    // The first caption whose end is strictly later than time. Its start may be in the future.
    public static int LowerBound(ImmutableArray<Caption> track, double time)
    {
        int lo = 0, hi = track.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (track[mid].End <= time) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    public static ImmutableArray<Caption> Remap(ImmutableArray<Caption> track, IEnumerable<CaptionSpan> spans)
    {
        if (track.IsEmpty) return track;
        var mapped = ImmutableArray.CreateBuilder<Caption>();
        int lastCue = -1;
        double cursor = 0;
        foreach (var span in spans)
        {
            if (span.End <= span.Start || span.Duration <= 0) continue;
            double Map(double t) => cursor + span.Duration * Math.Clamp((t - span.Start) / (span.End - span.Start), 0, 1);
            for (int i = LowerBound(track, span.Start); i < track.Length && track[i].Start < span.End; i++)
            {
                var cue = track[i];
                var start = Map(cue.Start);
                var end = Map(cue.End);
                if (end - start <= Epsilon) continue;
                // Join the two surviving halves of a cut through one line. Adjacent,
                // independently authored lines with the same text must remain independent.
                if (lastCue == i && Math.Abs(mapped[^1].End - start) <= Epsilon)
                    mapped[^1] = mapped[^1] with { End = end };
                else
                    mapped.Add(cue with { Start = start, End = end });
                lastCue = i;
            }
            cursor += span.Duration;
        }
        return mapped.ToImmutable();
    }
}
