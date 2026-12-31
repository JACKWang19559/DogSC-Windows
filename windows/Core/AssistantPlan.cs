using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

namespace DogSC.Core;

/// <summary>Identity stays local. Only the allow-listed timeline below goes over either transport.</summary>
public sealed class AssistantSnapshot
{
    private readonly object _identity;
    internal ImmutableArray<Clip> Clips { get; }
    public double Duration { get; }
    public IReadOnlyList<Caption> Captions { get; }
    /// <summary>Visible recording marker times on the edited timeline, in seconds.</summary>
    public IReadOnlyList<double> Markers { get; }
    internal string Revision { get; } = Guid.NewGuid().ToString("N");

    private AssistantSnapshot(Project project, IEnumerable<double> markerTimes)
    {
        _identity = project.EditIdentity;
        Clips = project.Clips.ToImmutableArray();
        Captions = project.Captions.ToImmutableArray();
        Duration = project.TimelineDuration;
        Markers = markerTimes.Where(t => double.IsFinite(t) && t >= 0 && t < Duration)
            .Order().ToImmutableArray();
    }

    public static AssistantSnapshot Capture(Project project) => new(project, []);
    public static AssistantSnapshot Capture(Project project, IEnumerable<double> markerTimes) => new(project, markerTimes);
    public bool Matches(Project project) => ReferenceEquals(_identity, project.EditIdentity);
    internal bool SameEdit(AssistantSnapshot other) => ReferenceEquals(_identity, other._identity);

    internal object Timeline() => new
    {
        duration = Duration,
        markers = Markers,
        clips = Clips.Select(c => new { duration = c.Duration, speed = c.Speed, freeze = c.IsFreeze }),
        captions = Captions.Select((c, i) => new { index = i, start = c.Start, end = c.End,
            text = c.Text, translation = c.Translation })
    };
}

/// <summary>A proposed edit to the original, pre-cut timeline. Never applied by the network or IPC layer.</summary>
public sealed class AssistantPlan
{
    public AssistantSnapshot Snapshot { get; }
    public IReadOnlyList<CutRange> Cuts { get; }
    public IReadOnlyList<Caption>? Captions { get; }
    public string Summary { get; }
    public bool HasChanges => Cuts.Count != 0 || Captions != null;

    internal AssistantPlan(AssistantSnapshot snapshot, IEnumerable<CutRange> cuts, Caption[]? captions, string mode)
    {
        Snapshot = snapshot;
        Cuts = cuts.OrderBy(c => c.Start).ToImmutableArray();
        ValidateCuts();
        if (captions != null && !captions.SequenceEqual(snapshot.Captions)) Captions = captions.ToImmutableArray();
        var changed = Captions?.Where((c, i) => c != snapshot.Captions[i]).Count() ?? 0;
        Summary = !HasChanges ? $"{mode} · 没有建议修改的内容" :
            $"{mode} · 剪掉 {Cuts.Count} 处，共 {Cuts.Sum(c => c.End - c.Start):0.##} 秒，修改 {changed} 条字幕";
    }

    private void ValidateCuts()
    {
        if (Cuts.Count == 0) return;
        var end = 0d;
        foreach (var cut in Cuts)
        {
            if (!(cut.Start >= end && cut.End - cut.Start > 1e-8 && cut.End <= Snapshot.Duration))
                throw new InvalidDataException("建议的剪切范围重叠、越界或时长无效。");
            end = cut.End;
        }
        // Don't preview an edit that cannot leave at least one output frame per retained fragment.
        double t = 0;
        int i = 0, retained = 0;
        foreach (var clip in Snapshot.Clips)
        {
            var past = t + clip.Duration;
            var start = t;
            while (i < Cuts.Count && Cuts[i].Start < past)
            {
                if (Cuts[i].Start > start) CheckFragment(clip, Cuts[i].Start - start);
                start = Math.Max(start, Cuts[i].End);
                if (Cuts[i].End > past) break;
                i++;
            }
            if (past > start) CheckFragment(clip, past - start);
            t = past;
        }
        if (retained == 0) throw new InvalidDataException("不能剪掉所有画面。");
        void CheckFragment(Clip clip, double duration)
        {
            if (duration <= 1e-8) return;
            if (duration < clip.Duration - 1e-8 && duration * Math.Min(1, clip.Speed) < 1d / Project.Fps - 1e-8)
                throw new InvalidDataException("建议会留下不足一帧的片段。请调整剪切点。");
            retained++;
        }
    }

    public string Describe()
    {
        var note = new StringBuilder(Summary);
        foreach (var cut in Cuts)
            note.AppendLine().Append($"剪掉 {cut.Start:0.###} – {cut.End:0.###} 秒");
        if (Captions != null)
        {
            for (int i = 0; i < Captions.Count; i++)
            {
                var before = Snapshot.Captions[i];
                var after = Captions[i];
                if (before == after) continue;
                note.AppendLine().Append($"第 {i + 1} 条 · {before.Start:0.###} 秒");
                if (before.Text != after.Text) note.AppendLine().Append($"原文「{before.Text}」→「{after.Text}」");
                if (before.Translation != after.Translation)
                    note.AppendLine().Append($"译文「{before.Translation}」→「{after.Translation}」");
            }
        }
        return note.ToString();
    }

    public bool Apply(Project project)
    {
        if (!Snapshot.Matches(project))
            throw new InvalidOperationException("工程已经修改，请重新生成建议。");
        if (!HasChanges) return false;
        if (!project.CanApplyEdit(Cuts, Captions)) throw new InvalidDataException("无法应用这些剪切点或字幕。");
        return project.ApplyEdit(Cuts, Captions);
    }

    internal static AssistantPlan Parse(AssistantSnapshot snapshot, JsonElement proposed, bool translate, string mode)
    {
        static InvalidDataException Invalid() => new("建议格式不正确，请检查剪切范围、字幕序号和内容。");
        static void Fields(JsonElement element, params string[] allowed)
        {
            if (element.ValueKind != JsonValueKind.Object ||
                element.EnumerateObject().Any(p => !allowed.Contains(p.Name))) throw Invalid();
        }

        static string ReadText(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.String) throw Invalid();
            var text = value.GetString()!.Trim();
            if (text.Length is 0 or > 4096 || text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
                throw Invalid();
            return text;
        }

        Fields(proposed, "revision", "cuts", "changes");
        var cuts = new List<CutRange>();
        if (proposed.TryGetProperty("cuts", out var ranges))
        {
            if (ranges.ValueKind != JsonValueKind.Array || ranges.GetArrayLength() > 2048) throw Invalid();
            foreach (var range in ranges.EnumerateArray())
            {
                Fields(range, "start", "end");
                if (translate || !range.TryGetProperty("start", out var start) || start.ValueKind != JsonValueKind.Number ||
                    !range.TryGetProperty("end", out var end) || end.ValueKind != JsonValueKind.Number ||
                    !start.TryGetDouble(out var a) || !end.TryGetDouble(out var b)) throw Invalid();
                cuts.Add(new CutRange(a, b));
            }
        }
        var seen = new HashSet<int>();
        Caption[]? captions = null;
        if (proposed.TryGetProperty("changes", out var updates))
        {
            if (updates.ValueKind != JsonValueKind.Array || updates.GetArrayLength() > snapshot.Captions.Count)
                throw Invalid();
            captions = snapshot.Captions.ToArray();
            foreach (var change in updates.EnumerateArray())
            {
                Fields(change, "index", "text", "translation");
                if (!change.TryGetProperty("index", out var key) || key.ValueKind != JsonValueKind.Number ||
                    !key.TryGetInt32(out var i) || i < 0 || i >= captions.Length || !seen.Add(i)) throw Invalid();
                bool original = change.TryGetProperty("text", out var text);
                bool translated = change.TryGetProperty("translation", out var target);
                if (translate && original || (!original && !translated)) throw Invalid();
                if (original) captions[i] = captions[i] with { Text = ReadText(text) };
                if (translated) captions[i] = captions[i] with { Translation = ReadText(target) };
            }
        }
        if (translate && seen.Count != snapshot.Captions.Count)
            throw new InvalidDataException("没有收到全部译文，请重试。原字幕已保留。");
        if (!proposed.TryGetProperty("cuts", out _) && !proposed.TryGetProperty("changes", out _)) throw Invalid();
        return new AssistantPlan(snapshot, cuts, captions, mode);
    }
}
