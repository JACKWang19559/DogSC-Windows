using System.Collections.Immutable;

namespace DogSC.Core;

public enum TitleKind { Step, Heading, Label, Keys }
public enum TitleMotion { None, Fade, Rise, Pop }
public enum TitleFont { System, Black, Serif, Mono }

/// <summary>Manual text overlays on the edited timeline, painted in insertion order.</summary>
public sealed record TitleCue(double Start, double End, string Text, TitleKind Kind = TitleKind.Step,
    string Subtitle = "", int Number = 1, double X = .5, double Y = .5, double Scale = 1,
    double Opacity = 1, uint Color = 0x10203C, bool Bold = true, TitleMotion Motion = TitleMotion.Pop,
    TitleFont Typeface = TitleFont.System, uint Fill = 0xF9FBFF, double BackgroundOpacity = 1, bool Hidden = false)
{
    public bool IsActive(double time) => time >= Start && time < End;
    internal TitleCue Shift(double dt) => this with { Start = Start + dt, End = End + dt };
    internal bool Valid(double duration) =>
        Start >= 0 && End > Start && End <= duration + 1e-8 &&
        Enum.IsDefined(Kind) && Enum.IsDefined(Motion) && Enum.IsDefined(Typeface) &&
        Color <= 0xffffff && Fill <= 0xffffff && BackgroundOpacity is >= 0 and <= 1 &&
        Number is >= 1 and <= 999 && X is >= 0 and <= 1 && Y is >= 0 and <= 1 &&
        Scale is >= .25 and <= 3 && Opacity is >= 0 and <= 1 &&
        !string.IsNullOrWhiteSpace(Text) && Text.Length <= 160 && !Text.Any(char.IsControl) &&
        Subtitle != null && Subtitle.Length <= 240 && !Subtitle.Any(char.IsControl);
}

public sealed partial class Project
{
    public IReadOnlyList<TitleCue> Titles => _edit.Titles;
    public IReadOnlyList<TitleCue> TitlesAt(double time) => _edit.Titles.Where(c => c.IsActive(time)).ToArray();

    public bool SetTitles(IEnumerable<TitleCue> titles)
    {
        var incoming = titles.ToImmutableArray();
        var length = TimelineDuration;
        return incoming.All(c => c != null && c.Valid(length)) && !_edit.Titles.SequenceEqual(incoming) &&
            Commit(_edit with { Titles = incoming });
    }

    private ImmutableArray<TitleCue> RemapTitles(IReadOnlyList<CaptionSpan> spans)
    {
        if (_edit.Titles.IsEmpty) return [];
        // Overlapping titles are independent layers. Rejoin surviving halves of
        // the same card only, never two distinct cards with matching text.
        var result = ImmutableArray.CreateBuilder<TitleCue>();
        foreach (var title in _edit.Titles)
        {
            var original = new Caption(title.Start, title.End, title.Text);
            foreach (var part in CaptionTrack.Remap([original], spans))
                result.Add(title with { Start = part.Start, End = part.End });
        }
        return result.ToImmutable();
    }

    private ImmutableArray<TitleCue> HoldTitles(double at, double length) =>
        _edit.Titles.Select(t => t.Start >= at - Epsilon ? t.Shift(length) :
            t.End > at + Epsilon ? t with { End = t.End + length } : t).ToImmutableArray();
}
