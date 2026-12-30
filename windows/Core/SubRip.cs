using System.Globalization;
using System.Text;

namespace DogSC.Core;

/// <summary>Plain-text SubRip. The caller handles UTF-8 file access and the Windows file picker.</summary>
public static class SubRip
{
    public static IReadOnlyList<Caption> Parse(string srt, double duration)
    {
        if (!double.IsFinite(duration) || duration <= 0) throw new ArgumentOutOfRangeException(nameof(duration));
        var lines = srt.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');
        var cues = new List<Caption>();
        int i = 0;
        while (i < lines.Length)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) { i++; continue; }
            if (int.TryParse(lines[i].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out _)) i++;
            if (i >= lines.Length || !Timing(lines[i], out var start, out var end) || end <= start)
                throw new InvalidDataException($"SRT 第 {i + 1} 行的时间范围无效。");
            int first = ++i;
            while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]))
            {
                if (Timing(lines[i], out _, out _))
                    throw new InvalidDataException($"SRT 第 {i + 1} 行前缺少字幕分隔空行。");
                i++;
            }
            if (i == first) throw new InvalidDataException($"SRT 第 {first} 行没有对应的字幕文字。");
            if (start >= duration) continue;

            // SRT has no translation field. Split two distinct scripts, preserving single-language
            // line wrapping so hiding the translation doesn't hide half of a sentence.
            var split = first + 1;
            var cjk = HasCjk(lines[first]);
            while (split < i && HasCjk(lines[split]) == cjk) split++;
            for (var j = split; j < i; j++)
                if (HasCjk(lines[j]) == cjk) { split = i; break; }
            var text = string.Join("\n", lines, first, split - first);
            var translated = string.Join("\n", lines, split, i - split);
            cues.Add(new Caption(start, Math.Min(duration, end), text, translated));
        }
        if (cues.Count == 0) throw new InvalidDataException("SRT 中没有落在当前时间线内的字幕。");
        if (!CaptionTrack.TryNormalize(cues, duration, out var result))
            throw new InvalidDataException("字幕时间有重叠，或单条字幕含无效字符、超过 4096 个字符。");
        return result;
    }

    private static bool HasCjk(string line) => line.Any(c => c is >= '\u3040' and <= '\u30FF'
        or >= '\u3400' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7AF' or >= '\uF900' and <= '\uFAFF');

    private static bool Timing(string line, out double start, out double end)
    {
        start = end = 0;
        int arrow = line.IndexOf("-->", StringComparison.Ordinal);
        if (arrow < 0) return false;
        var right = line[(arrow + 3)..].Trim();
        var position = right.IndexOfAny([' ', '\t']);
        if (position >= 0) right = right[..position]; // Optional legacy positioning tags.
        return Seconds(line[..arrow].Trim(), out start) && Seconds(right, out end);
    }

    private static bool Seconds(string stamp, out double time)
    {
        time = 0;
        var fields = stamp.Split(':');
        if (fields.Length != 3 ||
            !int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours) ||
            !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) || minutes >= 60 ||
            !double.TryParse(fields[2].Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var seconds) || seconds is not (>= 0 and < 60)) return false;
        time = hours * 3600d + minutes * 60 + seconds;
        return true;
    }

    public static string Format(IReadOnlyList<Caption> captions, bool bilingual = true)
    {
        if (!CaptionTrack.TryNormalize(captions, TimeSpan.MaxValue.TotalSeconds, out var track))
            throw new InvalidDataException("字幕内容或时间范围无效。");
        var output = new StringBuilder();
        long previous = 0;
        for (int i = 0; i < track.Length; i++)
        {
            var cue = track[i];
            long start = Math.Max(previous, Milliseconds(cue.Start));
            long end = Math.Max(start + 1, Milliseconds(cue.End));
            output.Append((i + 1).ToString(CultureInfo.InvariantCulture)).Append("\r\n")
                .Append(Stamp(start)).Append(" --> ").Append(Stamp(end)).Append("\r\n")
                .Append(cue.Text.ReplaceLineEndings("\r\n")).Append("\r\n");
            if (bilingual && cue.Translation.Length != 0)
                output.Append(cue.Translation.ReplaceLineEndings("\r\n")).Append("\r\n");
            output.Append("\r\n");
            previous = end;
        }
        return output.ToString();
    }

    private static long Milliseconds(double seconds) =>
        (long)Math.Round(seconds * 1000, MidpointRounding.AwayFromZero);
    private static string Stamp(long ms) => FormattableString.Invariant(
        $"{ms / 3600000:00}:{ms / 60000 % 60:00}:{ms / 1000 % 60:00},{ms % 1000:000}");
}
