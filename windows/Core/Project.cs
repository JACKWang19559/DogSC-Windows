using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DogSC.Core;

/// <summary>Time is in the original video. Positions are fractions of its width and height.</summary>
public sealed record PointerSample(double Time, double X, double Y, bool Click, int SourceIndex = 0, bool Visible = true);

/// <summary>Absolute path in memory, sibling filename on disk. Samples and markers use source time.</summary>
public sealed record VideoSource(string VideoFile, double Duration, int Width, int Height, bool HasAudio,
    ImmutableArray<PointerSample> Samples, ImmutableArray<double> Markers = default)
{
    public VisualSettings Visuals { get; init; } = new();
    public OverlayMedia? Overlay { get; init; }
}

/// <summary>A half-open source range. A silent freeze holds one frame (Start == End) and its crop.</summary>
public sealed record Clip(double Start, double End, double Speed = 1, int SourceIndex = 0,
    double FreezeDuration = 0, Viewport? FrozenView = null)
{
    [JsonIgnore] public bool IsFreeze => FreezeDuration > 0;
    [JsonIgnore] public double Duration => IsFreeze ? FreezeDuration : (End - Start) / Speed;
}

public sealed partial class Project
{
    private const int CurrentVersion = 5;
    internal const int Fps = 30;
    private const double Frame = 1d / Fps;
    private const double Epsilon = 1e-8;
    private const int MaxHistory = 100;
    private readonly List<Edit> _undo = [];
    private readonly Stack<Edit> _redo = [];
    private Edit _edit;
    private CameraPlan? _camera;
    private int _legacyVersion;

    // Snapshots share immutable recordings. A multi-file append is a single undo step.
    private sealed record Edit(ImmutableArray<Clip> Clips, ImmutableArray<PointerSample> ManualFocus,
        bool AutoZoom = true, double ZoomScale = 1.6, double TransitionDuration = 0.7,
        [property: JsonIgnore] ImmutableArray<VideoSource> Sources = default)
    {
        // Captions always refer to the edited timeline, unlike source-local mouse samples.
        public ImmutableArray<Caption> Captions { get; init; } = [];
        public ImmutableArray<TitleCue> Titles { get; init; } = [];
        public CaptionStyle CaptionStyle { get; init; } = new();
        public string? Name { get; init; }
        public ExportCanvas Canvas { get; init; }
        public AudioMix Mix { get; init; } = new();
    }
    // The trailing single-recording fields are read only when opening a v0.1 document.
    private sealed record Document(int Version, Edit Edit, ImmutableArray<VideoSource> Sources = default,
        string? Video = null, double Duration = 0, int Width = 0, int Height = 0, bool HasAudio = false,
        ImmutableArray<PointerSample> Samples = default);

    public string ProjectFile { get; }
    public IReadOnlyList<VideoSource> Sources => _edit.Sources;
    // Canvas and v0.1 recording metadata stay stable when clips are moved or removed.
    public string VideoFile => _edit.Sources[0].VideoFile;
    public string Name => _edit.Name ?? Path.GetFileName(Path.GetDirectoryName(ProjectFile))!;
    public bool Rename(string name) => ValidName(name.Trim()) && Commit(_edit with { Name = name.Trim() });
    private static bool ValidName(string name) => name.Length is > 0 and <= 100 &&
        !string.IsNullOrWhiteSpace(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !name.EndsWith('.');
    public ExportCanvas Canvas => _edit.Canvas;
    public bool SetCanvas(ExportCanvas canvas) => Enum.IsDefined(canvas) && Commit(_edit with { Canvas = canvas });
    public bool ReuseSource(int index)
    {
        if ((uint)index >= _edit.Sources.Length) return false;
        var original = _edit.Sources[index];
        return Commit(_edit with { Clips = _edit.Clips.Add(new Clip(0, original.Duration, SourceIndex: index)) });
    }
    public int Width => _edit.Sources[0].Width;
    public int Height => _edit.Sources[0].Height;
    public bool HasAudio => _edit.Clips.Any(c => !c.IsFreeze && _edit.Sources[c.SourceIndex].HasAudio);
    public double Duration => _edit.Sources[0].Duration;
    public double TimelineDuration => _edit.Clips.Sum(c => c.Duration);
    public IReadOnlyList<Clip> Clips => _edit.Clips;
    public IReadOnlyList<PointerSample> Samples => _edit.Sources[0].Samples;
    public IReadOnlyList<PointerSample> ManualFocus => _edit.ManualFocus;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public bool AutoZoom
    {
        get => _edit.AutoZoom;
        set => Commit(_edit with { AutoZoom = value });
    }

    public double ZoomScale
    {
        get => _edit.ZoomScale;
        set => Commit(_edit with { ZoomScale = Limit(value, 1, 3) });
    }

    public double TransitionDuration
    {
        get => _edit.TransitionDuration;
        set => Commit(_edit with { TransitionDuration = Limit(value, 0.1, 2) });
    }

    private static double Limit(double value, double min, double max) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : throw new ArgumentOutOfRangeException(nameof(value));

    private Project(string projectFile, Edit edit)
    {
        ProjectFile = ProjectFiles.ProjectPath(projectFile);
        _edit = edit;
        ValidateMix(edit.Mix);
        if (edit.Sources.IsDefaultOrEmpty || ZoomScale is not (>= 1 and <= 3) ||
            TransitionDuration is not (>= 0.1 and <= 2))
            throw new InvalidDataException("工程中的视频或镜头参数无效。");
        ValidateTimeline(edit.Sources, edit.Clips, edit.ManualFocus);
        if (!Enum.IsDefined(edit.Canvas) || (edit.Name != null && !ValidName(edit.Name)))
            throw new InvalidDataException("工程名称或画布设置无效。");
        if (edit.CaptionStyle == null || !edit.CaptionStyle.IsValid || edit.Captions.IsDefault ||
            !CaptionTrack.TryNormalize(edit.Captions, TimelineDuration, out var captions))
            throw new InvalidDataException("工程中的字幕样式、文本或时间范围无效。");
        _edit = edit with { Captions = captions };
        var length = TimelineDuration;
        if (edit.Titles.IsDefault || edit.Titles.Any(c => c == null || !c.Valid(length)))
            throw new InvalidDataException("工程中的标题或按键提示无效。");
    }

    private static bool ValidPoint(PointerSample sample, double duration) =>
        sample.Time >= 0 && sample.Time <= duration &&
        sample.X is >= 0 and <= 1 && sample.Y is >= 0 and <= 1;

    private static VideoSource PrepareSource(string projectFile, VideoSource source, int index, bool fromDisk)
    {
        if (source == null || source.Width is <= 0 or > 32768 || source.Height is <= 0 or > 32768 ||
            source.Duration is not (> 0 and <= 86400) || source.Samples.IsDefault ||
            string.IsNullOrWhiteSpace(source.VideoFile))
            throw new InvalidDataException("工程中的视频参数无效。");
        var name = fromDisk ? source.VideoFile :
            Path.GetRelativePath(Path.GetDirectoryName(projectFile)!, Path.GetFullPath(source.VideoFile));
        var video = ProjectFiles.VideoPath(projectFile, name);
        if (source.Visuals == null) throw new InvalidDataException("工程中缺少画面设置。");
        source.Visuals.Validate(source.Duration, source.Overlay != null);
        var overlay = source.Overlay;
        if (overlay != null)
        {
            if (string.IsNullOrWhiteSpace(overlay.VideoFile) || overlay.Width is <= 0 or > 32768 ||
                overlay.Height is <= 0 or > 32768 || overlay.Duration is not (> 0 and <= 86400) ||
                overlay.Offset is not (>= -86400 and <= 86400))
                throw new InvalidDataException("画中画素材信息无效。");
            var relative = fromDisk ? overlay.VideoFile :
                Path.GetRelativePath(Path.GetDirectoryName(projectFile)!, Path.GetFullPath(overlay.VideoFile));
            overlay = overlay with { VideoFile = ProjectFiles.VideoPath(projectFile, relative) };
            if (!File.Exists(overlay.VideoFile)) throw new FileNotFoundException($"缺少画中画素材「{relative}」。");
        }
        var previous = 0d;
        var samples = source.Samples;
        var remap = false;
        foreach (var sample in samples)
        {
            if (sample == null || !ValidPoint(sample, source.Duration) || sample.Time < previous)
                throw new InvalidDataException("工程中的指针轨迹无效。");
            previous = sample.Time;
            remap |= sample.SourceIndex != index;
        }
        var markers = source.Markers.IsDefault ? [] : source.Markers;
        if (markers.Any(t => !(t >= 0 && t <= source.Duration)))
            throw new InvalidDataException("工程中的录制标记无效。");
        return source with
        {
            VideoFile = video, Markers = markers, Overlay = overlay,
            Samples = remap ? samples.Select(s => s with { SourceIndex = index }).ToImmutableArray() : samples
        };
    }

    private static bool ValidFreeze(double seconds) => seconds >= Frame - Epsilon && seconds <= 3600;

    private static bool ValidView(Viewport view) =>
        view.Scale is >= 1 and <= 3 + Epsilon &&
        view.OffsetX >= -Epsilon && view.OffsetX <= view.Scale - 1 + Epsilon &&
        view.OffsetY >= -Epsilon && view.OffsetY <= view.Scale - 1 + Epsilon;

    private static bool ValidClip(Clip clip, double duration)
    {
        if (!(clip.Start >= 0 && clip.End <= duration)) return false;
        if (!clip.IsFreeze)
            return clip.Start < clip.End && clip.Speed is >= 0.5 and <= 100 &&
                   clip.FreezeDuration == 0 && clip.FrozenView == null;
        return ValidFreeze(clip.FreezeDuration) && clip.Start == clip.End && clip.Start < duration &&
               clip.Speed == 1 && (clip.FrozenView == null || ValidView(clip.FrozenView.Value));
    }

    private static void ValidateTimeline(ImmutableArray<VideoSource> sources, ImmutableArray<Clip> clips,
        ImmutableArray<PointerSample> focus)
    {
        if (clips.IsDefaultOrEmpty || focus.IsDefault)
            throw new InvalidDataException("工程中没有有效的时间线。");
        // Timeline order is independent of source order. Each source range owns its focus points.
        var total = 0d;
        foreach (var clip in clips)
        {
            if (clip == null || (uint)clip.SourceIndex >= sources.Length ||
                !ValidClip(clip, sources[clip.SourceIndex].Duration))
                throw new InvalidDataException("工程中的剪辑范围、定格或速度无效。");
            total += clip.Duration;
        }
        if (total * Fps > int.MaxValue - 1)
            throw new InvalidDataException("时间线过长。");
        var lastEnd = new double[sources.Length];
        foreach (var clip in clips.Where(c => !c.IsFreeze).OrderBy(c => c.Start))
        {
            if (clip.Start < lastEnd[clip.SourceIndex])
                throw new InvalidDataException("同一素材的剪辑范围有重叠。");
            lastEnd[clip.SourceIndex] = clip.End;
        }
        PointerSample? previous = null;
        foreach (var point in focus)
        {
            if (point == null || (uint)point.SourceIndex >= sources.Length ||
                !ValidPoint(point, sources[point.SourceIndex].Duration) || point.Click ||
                (previous != null && (point.SourceIndex < previous.SourceIndex ||
                 (point.SourceIndex == previous.SourceIndex && point.Time < previous.Time))))
                throw new InvalidDataException("工程中的手动焦点无效。");
            previous = point;
        }
    }

    public static Project Create(string projectFile, string videoFile, double duration, int width, int height,
        bool hasAudio, IEnumerable<PointerSample> samples)
    {
        projectFile = ProjectFiles.ProjectPath(projectFile);
        var track = samples.Where(s => s.Time >= 0 && s.Time <= duration &&
                                       double.IsFinite(s.X) && double.IsFinite(s.Y))
                           .OrderBy(s => s.Time)
                           .Select(s => s with { X = Math.Clamp(s.X, 0, 1), Y = Math.Clamp(s.Y, 0, 1) })
                           .ToImmutableArray();
        var source = PrepareSource(projectFile, new VideoSource(videoFile, duration, width, height,
            hasAudio, track), 0, fromDisk: false);
        return new Project(projectFile, new Edit([new Clip(0, duration)], [], Sources: [source])
        {
            CaptionStyle = CaptionStyle.Default
        });
    }

    public static Project Load(string projectFile)
    {
        projectFile = ProjectFiles.ProjectPath(projectFile);
        using var input = File.OpenRead(projectFile);
        var document = JsonSerializer.Deserialize<Document>(input)
                       ?? throw new InvalidDataException("没有找到工程内容。");
        ImmutableArray<VideoSource> sources = document.Version switch
        {
            1 => [new VideoSource(document.Video ?? "", document.Duration, document.Width,
                                  document.Height, document.HasAudio, document.Samples)],
            >= 2 and <= CurrentVersion => document.Sources,
            _ => throw new InvalidDataException("不支持这个工程版本。")
        };
        if (sources.IsDefaultOrEmpty || document.Edit == null)
            throw new InvalidDataException("工程缺少素材或剪辑记录。");
        sources = sources.Select((s, i) => PrepareSource(projectFile, s, i, fromDisk: true)).ToImmutableArray();
        var project = new Project(projectFile, document.Edit with { Sources = sources })
        {
            _legacyVersion = document.Version < CurrentVersion ? document.Version : 0
        };
        foreach (var source in sources)
            if (!File.Exists(source.VideoFile))
                throw new FileNotFoundException($"找不到素材 {Path.GetFileName(source.VideoFile)}，请将它放回工程目录。",
                    source.VideoFile);
        return project;
    }

    public void Save()
    {
        ProjectFiles.ProjectPath(ProjectFile);
        var edit = _edit;
        var sources = edit.Sources.Select(s =>
        {
            var name = Path.GetFileName(s.VideoFile);
            ProjectFiles.VideoPath(ProjectFile, name);
            var overlay = s.Overlay;
            if (overlay != null)
            {
                var filename = Path.GetFileName(overlay.VideoFile);
                ProjectFiles.VideoPath(ProjectFile, filename);
                overlay = overlay with { VideoFile = filename };
            }
            return s with { VideoFile = name, Overlay = overlay };
        }).ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(ProjectFile)!);
        var temp = ProjectFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Create(temp))
            {
                JsonSerializer.Serialize(stream, new { Version = CurrentVersion, Sources = sources, Edit = edit });
                stream.Flush(flushToDisk: true);
            }
            if (_legacyVersion > 0 && File.Exists(ProjectFile))
            {
                // Older Windows builds can still use the original edits and shared video.
                var backup = Path.ChangeExtension(ProjectFile, $"v0.{_legacyVersion}.json");
                if (File.Exists(backup)) backup = Path.ChangeExtension(ProjectFile, $"v0.{_legacyVersion}-{Guid.NewGuid():N}.json");
                File.Copy(ProjectFile, backup, overwrite: false);
                _legacyVersion = 0;
            }
            File.Move(temp, ProjectFile, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    public int ClipIndexAt(double timelineTime) => Locate(timelineTime).Index;
    public double SourceTimeAt(double timelineTime) => Locate(timelineTime).Source;
    public Viewport ViewportAt(double timelineTime) => Camera.At(timelineTime);
    internal CameraPlan Camera => _camera ??= CameraPlan.Build(this);

    private (int Index, double Source, double Offset) Locate(double time)
    {
        var remaining = Math.Max(0, time);
        for (var i = 0; i < _edit.Clips.Length; i++)
        {
            var clip = _edit.Clips[i];
            if (remaining < clip.Duration - Epsilon || i == _edit.Clips.Length - 1)
                return (i, Math.Clamp(clip.Start + remaining * clip.Speed, clip.Start, clip.End),
                        Math.Min(remaining, clip.Duration));
            remaining -= clip.Duration;
        }
        throw new InvalidOperationException();
    }

    // Also protect originals referenced only by the redo stack after undoing an import.
    internal IEnumerable<string> SourceFiles => _undo.Append(_edit).Concat(_redo)
        .SelectMany(e => e.Sources).SelectMany(s => s.Overlay is { } o
            ? new[] { s.VideoFile, o.VideoFile } : new[] { s.VideoFile })
        .Concat(_undo.Append(_edit).Concat(_redo).Select(e => e.Mix.MusicFile).OfType<string>()
            .Select(name => Path.Combine(Path.GetDirectoryName(ProjectFile)!, name)))
        .Distinct(StringComparer.OrdinalIgnoreCase);

    public void ClearHistory()
    {
        _undo.Clear();
        _redo.Clear();
    }

    public bool SetVisuals(int sourceIndex, VisualSettings settings)
    {
        if ((uint)sourceIndex >= _edit.Sources.Length) return false;
        var source = _edit.Sources[sourceIndex];
        if (source.Visuals == settings) return false;
        settings.Validate(source.Duration, source.Overlay != null);
        return Commit(_edit with { Sources = _edit.Sources.SetItem(sourceIndex, source with { Visuals = settings }) });
    }

    public bool SetOverlay(int sourceIndex, OverlayMedia? media)
    {
        if ((uint)sourceIndex >= _edit.Sources.Length) return false;
        var source = _edit.Sources[sourceIndex];
        var next = source with { Overlay = media, Visuals = source.Visuals with { ShowOverlay = media != null } };
        if (source == next) return false;
        next = PrepareSource(ProjectFile, next, sourceIndex, fromDisk: false);
        return Commit(_edit with { Sources = _edit.Sources.SetItem(sourceIndex, next) });
    }

    public bool ApplyScene(int from)
    {
        if ((uint)from >= _edit.Sources.Length) return false;
        var scene = _edit.Sources[from].Visuals;
        var sources = _edit.Sources;
        for (int i = 0; i < sources.Length; i++)
        {
            var source = sources[i];
            var next = source.Visuals with
            {
                Background = scene.Background, Padding = scene.Padding, Radius = scene.Radius,
                Shadow = scene.Shadow, Tilt = scene.Tilt, Pitch = scene.Pitch, Motion = scene.Motion,
                Cursor = scene.Cursor, CursorScale = scene.CursorScale, ClickPulse = scene.ClickPulse
            };
            if (source.Visuals != next) sources = sources.SetItem(i, source with { Visuals = next });
        }
        return Commit(_edit with { Sources = sources });
    }

    /// <summary>Sources must already be copied beside the project. Imported indices start at zero.</summary>
    public bool Append(IReadOnlyList<VideoSource> sources, IReadOnlyList<Clip>? clips = null,
        IReadOnlyList<PointerSample>? focus = null, IReadOnlyList<Caption>? captions = null,
        IReadOnlyList<TitleCue>? titles = null)
    {
        if (sources.Count == 0 || clips?.Count == 0) return false;
        var offset = _edit.Sources.Length;
        var imported = sources.Select((source, i) =>
            PrepareSource(ProjectFile, source, i + offset, fromDisk: false)).ToImmutableArray();
        foreach (var source in imported)
            if (!File.Exists(source.VideoFile))
                throw new FileNotFoundException("找不到要添加的素材。", source.VideoFile);
        var segments = clips?.ToImmutableArray() ??
            imported.Select((s, i) => new Clip(0, s.Duration, SourceIndex: i)).ToImmutableArray();
        var points = focus?.ToImmutableArray() ?? [];
        ValidateTimeline(imported, segments, points);
        var length = segments.Sum(c => c.Duration);
        if (titles?.Any(c => c == null || !c.Valid(length)) == true ||
            !CaptionTrack.TryNormalize(captions ?? [], length, out var incoming))
            return false;
        var start = TimelineDuration;
        return Commit(_edit with
        {
            Sources = _edit.Sources.AddRange(imported),
            Clips = _edit.Clips.AddRange(segments.Select(c => c with { SourceIndex = c.SourceIndex + offset })),
            ManualFocus = _edit.ManualFocus.AddRange(points.Select(p => p with { SourceIndex = p.SourceIndex + offset })),
            Captions = _edit.Captions.AddRange(incoming.Select(c => c.Shift(start))),
            Titles = _edit.Titles.AddRange((titles ?? []).Select(t => t.Shift(start)))
        });
    }

    public bool MoveClip(int from, int to)
    {
        if (from == to || !HasClip(from) || !HasClip(to)) return false;
        var clips = _edit.Clips;
        var spans = new List<CaptionSpan>(clips.Length);
        double time = 0;
        foreach (var clip in clips)
        {
            spans.Add(new CaptionSpan(time, time + clip.Duration, clip.Duration));
            time += clip.Duration;
        }
        var moved = spans[from];
        spans.RemoveAt(from);
        spans.Insert(to, moved);
        return Commit(_edit with
        {
            Clips = clips.RemoveAt(from).Insert(to, clips[from]),
            Captions = CaptionTrack.Remap(_edit.Captions, spans),
            Titles = RemapTitles(spans)
        });
    }

    public bool Freeze(double timelineTime, double seconds = 2)
    {
        if (!(timelineTime >= 0 && timelineTime <= TimelineDuration) || !ValidFreeze(seconds)) return false;
        var (index, source, _) = Locate(timelineTime);
        var clip = _edit.Clips[index];
        if (clip.IsFreeze) return false;
        // At the end of a recording the playhead points just past the last visible frame.
        var frame = Math.Min(Math.Floor(source * Fps + Epsilon), Math.Ceiling(clip.End * Fps - Epsilon) - 1);
        var held = Math.Max(0, frame) / Fps;
        var still = new Clip(held, held, 1, clip.SourceIndex, seconds, ViewportAt(timelineTime));
        var clips = _edit.Clips;
        var min = Frame * Math.Max(1, clip.Speed) - Epsilon;
        var insertion = clips.Take(index).Sum(c => c.Duration);
        if (source - clip.Start < min && source < clip.End)
            clips = clips.Insert(index, still);
        else if (clip.End - source < min)
        {
            insertion += clip.Duration;
            clips = clips.Insert(index + 1, still);
        }
        else
        {
            insertion = timelineTime;
            clips = clips.SetItem(index, clip with { End = source })
                         .Insert(index + 1, still)
                         .Insert(index + 2, clip with { Start = source });
        }
        return Commit(_edit with { Clips = clips, Captions = CaptionTrack.InsertHold(_edit.Captions, insertion, seconds),
            Titles = HoldTitles(insertion, seconds) });
    }

    public bool SetFreezeDuration(int index, double seconds)
    {
        if (!HasClip(index) || !ValidFreeze(seconds)) return false;
        var clip = _edit.Clips[index];
        if (!clip.IsFreeze || clip.FreezeDuration == seconds) return false;
        return Retime(index, clip with { FreezeDuration = seconds });
    }

    public bool Split(double timelineTime)
    {
        if (!double.IsFinite(timelineTime)) return false;
        var (index, source, offset) = Locate(timelineTime);
        var clip = _edit.Clips[index];
        if (clip.IsFreeze)
        {
            if (!ValidFreeze(offset) || !ValidFreeze(clip.Duration - offset)) return false;
            var halves = _edit.Clips.SetItem(index, clip with { FreezeDuration = offset })
                .Insert(index + 1, clip with { FreezeDuration = clip.Duration - offset });
            return Commit(_edit with { Clips = halves });
        }
        var min = Frame * Math.Max(1, clip.Speed) - Epsilon;
        if (source - clip.Start < min || clip.End - source < min) return false;
        var clips = _edit.Clips.SetItem(index, clip with { End = source })
                               .Insert(index + 1, clip with { Start = source });
        return Commit(_edit with { Clips = clips });
    }

    public bool Delete(int clipIndex)
    {
        if (_edit.Clips.Length == 1 || !HasClip(clipIndex)) return false;
        var start = _edit.Clips.Take(clipIndex).Sum(c => c.Duration);
        return ApplyCuts([new CutRange(start, start + _edit.Clips[clipIndex].Duration)]);
    }

    public bool SetSpeed(int clipIndex, double speed)
    {
        if (!HasClip(clipIndex) || _edit.Clips[clipIndex].IsFreeze || !(speed >= 0.5 && speed <= 100)) return false;
        var clip = _edit.Clips[clipIndex] with { Speed = speed };
        if (clip.Duration < Frame - Epsilon || clip == _edit.Clips[clipIndex]) return false;
        return Retime(clipIndex, clip);
    }

    private bool HasClip(int index) => index >= 0 && index < _edit.Clips.Length;

    public bool AddFocus(double timelineTime, double x, double y)
    {
        if (!(timelineTime >= 0 && timelineTime <= TimelineDuration)) return false;
        var (index, source, _) = Locate(timelineTime);
        var clip = _edit.Clips[index];
        if (clip.IsFreeze) return false;
        source = Math.Min(source, Math.BitDecrement(clip.End));
        var points = _edit.ManualFocus;
        var pos = 0;
        while (pos < points.Length && (points[pos].SourceIndex < clip.SourceIndex ||
            (points[pos].SourceIndex == clip.SourceIndex &&
             points[pos].Time < Math.Max(clip.Start, source - Epsilon)))) pos++;
        if (pos < points.Length && points[pos].SourceIndex == clip.SourceIndex &&
            points[pos].Time < clip.End && Math.Abs(points[pos].Time - source) <= Epsilon)
            return MoveFocus(pos, x, y);
        return Commit(_edit with
        {
            ManualFocus = points.Insert(pos, new PointerSample(source, Limit(x, 0, 1), Limit(y, 0, 1),
                false, clip.SourceIndex))
        });
    }

    public bool RemoveFocus(int index) => index >= 0 && index < _edit.ManualFocus.Length &&
        Commit(_edit with { ManualFocus = _edit.ManualFocus.RemoveAt(index) });

    public bool MoveFocus(int index, double x, double y)
    {
        if (index < 0 || index >= _edit.ManualFocus.Length) return false;
        var focus = _edit.ManualFocus[index] with { X = Limit(x, 0, 1), Y = Limit(y, 0, 1) };
        if (focus == _edit.ManualFocus[index]) return false;
        return Commit(_edit with { ManualFocus = _edit.ManualFocus.SetItem(index, focus) });
    }

    private bool Commit(Edit next)
    {
        if (next == _edit) return false;
        if (next.Clips != _edit.Clips && next.Clips.Sum(c => c.Duration) * Fps > int.MaxValue - 1) return false;
        if (_undo.Count == MaxHistory) _undo.RemoveAt(0);
        _undo.Add(_edit);
        _redo.Clear();
        _edit = next;
        _camera = null;
        return true;
    }

    public bool Undo()
    {
        if (!CanUndo) return false;
        _redo.Push(_edit);
        _edit = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _camera = null;
        return true;
    }

    public bool Redo()
    {
        if (!_redo.TryPop(out var next)) return false;
        _undo.Add(_edit);
        _edit = next;
        _camera = null;
        return true;
    }
}
