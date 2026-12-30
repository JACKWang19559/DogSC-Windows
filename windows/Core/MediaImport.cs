using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DogSC.Core;

/// <summary>Make a project self-contained before committing a single import to its timeline.</summary>
public static class MediaImport
{
    public static async Task<Project> OpenAsync(string path, string ffmpeg, CancellationToken cancel = default)
    {
        var project = await Task.Run(() => Project.Load(path), cancel);
        foreach (var source in project.Sources)
        {
            var (length, width, height, audio) = await ProbeAsync(source.VideoFile, ffmpeg, cancel);
            if (width != source.Width || height != source.Height || audio != source.HasAudio ||
                Math.Abs(length - source.Duration) > .1)
                throw new InvalidDataException($"工程与素材「{Path.GetFileName(source.VideoFile)}」的尺寸、时长或声音不符，请放回原片。");
            if (source.Overlay is { } overlay)
            {
                var other = await ProbeAsync(overlay.VideoFile, ffmpeg, cancel);
                if (other.Width != overlay.Width || other.Height != overlay.Height ||
                    Math.Abs(other.Length - overlay.Duration) > .1)
                    throw new InvalidDataException($"画中画素材「{Path.GetFileName(overlay.VideoFile)}」与工程记录不符。");
            }
        }
        return project;
    }

    public static ImmutableArray<double> ReadMarkers(Project project, int index)
    {
        var source = project.Sources[index];
        if (!source.Markers.IsDefaultOrEmpty) return source.Markers;
        if (index != 0) return [];
        var file = Path.Combine(Path.GetDirectoryName(project.ProjectFile)!, "markers.json");
        if (!File.Exists(file) || (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) return [];
        using var stream = File.OpenRead(file);
        var times = JsonSerializer.Deserialize<double[]>(stream) ?? [];
        return [.. times.Where(t => t >= 0 && t <= source.Duration).Order()];
    }

    public static async Task<Project> CreateAsync(string projectFile, IReadOnlyList<string> videos,
        string ffmpeg, CancellationToken cancel = default)
    {
        projectFile = ProjectFiles.ProjectPath(projectFile);
        if (videos.Count == 0 || File.Exists(projectFile))
            throw new IOException("请在新目录创建视频工程。");
        var folder = Path.GetDirectoryName(projectFile)!;
        Directory.CreateDirectory(folder);
        var copied = new List<string>();
        try
        {
            var source = await CopyAsync(videos[0], folder, ffmpeg, copied, null, cancel);
            var project = Project.Create(projectFile, source.VideoFile, source.Duration, source.Width,
                source.Height, source.HasAudio, []);
            if (videos.Count > 1)
            {
                var others = new List<VideoSource>();
                foreach (var video in videos.Skip(1))
                    others.Add(await CopyAsync(video, folder, ffmpeg, copied, null, cancel));
                if (!project.Append(others)) throw new InvalidDataException("无法添加所选视频。");
            }
            cancel.ThrowIfCancellationRequested();
            await Task.Run(project.Save, cancel);
            return project;
        }
        catch
        {
            RemoveCopies(copied);
            throw;
        }
    }

    public static async Task AppendAsync(Project project, IReadOnlyList<string> files, string ffmpeg,
        IProgress<double>? progress, CancellationToken cancel)
    {
        if (files.Count == 0) throw new InvalidDataException("请选择 Windows 工程或 MP4 视频。");
        var folder = Path.GetDirectoryName(ProjectFiles.ProjectPath(project.ProjectFile))!;
        var copied = new List<string>();
        var sources = new List<VideoSource>();
        var clips = new List<Clip>();
        var focus = new List<PointerSample>();
        var captions = new List<Caption>();
        var titles = new List<TitleCue>();
        var duration = 0d;
        try
        {
            for (int i = 0; i < files.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var path = Path.GetFullPath(files[i]);
                int offset = sources.Count;
                if (Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
                {
                    if (path.Equals(project.ProjectFile, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("请选择另一个工程。");
                    var incoming = await OpenAsync(path, ffmpeg, cancel);
                    for (int j = 0; j < incoming.Sources.Count; j++)
                    {
                        var source = incoming.Sources[j];
                        var copy = await CopyFileAsync(source.VideoFile, folder, copied,
                            p => progress?.Report((i + (j + p) / incoming.Sources.Count) / files.Count), cancel);
                        var overlay = source.Overlay;
                        if (overlay != null)
                        {
                            var pip = await CopyFileAsync(overlay.VideoFile, folder, copied, null, cancel);
                            overlay = overlay with { VideoFile = pip };
                        }
                        sources.Add(source with { VideoFile = copy, Markers = ReadMarkers(incoming, j), Overlay = overlay });
                    }
                    clips.AddRange(incoming.Clips.Select(c => c with { SourceIndex = c.SourceIndex + offset }));
                    focus.AddRange(incoming.ManualFocus.Select(s => s with { SourceIndex = s.SourceIndex + offset }));
                    captions.AddRange(incoming.Captions.Select(c => c.Shift(duration)));
                    titles.AddRange(incoming.Titles.Select(t => t.Shift(duration)));
                    duration += incoming.TimelineDuration;
                }
                else
                {
                    var source = await CopyAsync(path, folder, ffmpeg, copied,
                        p => progress?.Report((i + p) / files.Count), cancel);
                    sources.Add(source);
                    clips.Add(new Clip(0, source.Duration, SourceIndex: offset));
                    duration += source.Duration;
                }
            }
            cancel.ThrowIfCancellationRequested();
            if (!project.Append(sources, clips, focus, captions, titles))
                throw new InvalidDataException("这些素材无法添加到当前时间线。");
        }
        catch
        {
            RemoveCopies(copied);
            throw;
        }
    }

    public static async Task AttachOverlayAsync(Project project, int index, string file, string ffmpeg,
        IProgress<double>? progress, CancellationToken cancel)
    {
        var folder = Path.GetDirectoryName(ProjectFiles.ProjectPath(project.ProjectFile))!;
        var copied = new List<string>();
        try
        {
            var extension = Path.GetExtension(file).ToLowerInvariant();
            bool still = extension is ".png" or ".jpg" or ".jpeg";
            string video;
            if (still)
            {
                video = Path.Combine(folder, $"画中画-{Guid.NewGuid():N}.mp4");
                var start = new ProcessStartInfo(ffmpeg)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
                    ArgumentList = { "-v", "error", "-nostdin", "-n", "-protocol_whitelist", "file", "-f", "image2",
                        "-pattern_type", "none", "-i", Path.GetFullPath(file), "-frames:v", "1", "-an",
                        "-vf", "scale=w='min(1920,iw)':h='min(1920,ih)':force_original_aspect_ratio=decrease:force_divisible_by=2,setsar=1",
                        "-c:v", "libx264", "-pix_fmt", "yuv420p", video }
                };
                cancel.ThrowIfCancellationRequested();
                using var child = Process.Start(start) ?? throw new IOException("无法启动图片转换。");
                copied.Add(video);
                var errors = child.StandardError.ReadToEndAsync();
                try { await child.WaitForExitAsync(cancel); }
                catch (OperationCanceledException)
                {
                    if (!child.HasExited) child.Kill(true);
                    await child.WaitForExitAsync();
                    throw;
                }
                if (child.ExitCode != 0) throw new InvalidDataException("无法解码图片。" + await errors);
            }
            else video = await CopyFileAsync(file, folder, copied, p => progress?.Report(p), cancel);
            var media = await ProbeAsync(video, ffmpeg, cancel);
            cancel.ThrowIfCancellationRequested();
            if (!project.SetOverlay(index, new OverlayMedia(video, media.Length, media.Width, media.Height, Still: still)))
                throw new InvalidDataException("找不到要添加画中画的素材。");
        }
        catch
        {
            RemoveCopies(copied);
            throw;
        }
    }

    private static void RemoveCopies(List<string> copied)
    {
        // Only files created by this batch. Completed imports stay available for Redo.
        foreach (var path in copied)
        {
            try { File.Delete(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { Debug.WriteLine(error); }
        }
    }

    private static async Task<VideoSource> CopyAsync(string video, string folder, string ffmpeg,
        List<string> copied, Action<double>? progress, CancellationToken cancel)
    {
        var copy = await CopyFileAsync(video, folder, copied, progress, cancel);
        var (duration, width, height, audio) = await ProbeAsync(copy, ffmpeg, cancel);
        return new VideoSource(copy, duration, width, height, audio, []);
    }

    private static async Task<string> CopyFileAsync(string path, string folder, List<string> copied,
        Action<double>? progress, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        path = Path.GetFullPath(path);
        if (!Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择本地 MP4 视频或 Windows 工程文件。");
        var name = Path.GetFileNameWithoutExtension(path);
        if (name.Equals("video", StringComparison.OrdinalIgnoreCase))
            name = Path.GetFileName(Path.GetDirectoryName(path)) ?? name;
        if (name.Length > 55) name = string.Concat(name.EnumerateRunes().Take(48));
        var unique = Guid.NewGuid().ToString("N")[..8];
        var target = Path.Combine(folder, $"{name} [{unique}].mp4");
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
        copied.Add(target);
        var buffer = new byte[1024 * 1024];
        int read;
        while ((read = await input.ReadAsync(buffer, cancel).ConfigureAwait(false)) != 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
            progress?.Invoke(input.Position / (double)input.Length);
        }
        return target;
    }

    public static async Task<(double Length, int Width, int Height, bool Audio)> ProbeAsync(
        string video, string ffmpeg, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (!File.Exists(video) || new FileInfo(video).Length == 0)
            throw new InvalidDataException("视频文件为空或不存在，请检查素材。");
        var start = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            ArgumentList = { "-hide_banner", "-nostdin", "-nostats", "-protocol_whitelist", "file", "-f", "mov",
                "-i", video, "-map", "0:v:0", "-frames:v", "1", "-f", "null", "-" }
        };
        using var proc = Process.Start(start) ?? throw new IOException("无法运行 FFmpeg。");
        var read = proc.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        try { await proc.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!proc.HasExited) proc.Kill(true);
            await proc.WaitForExitAsync();
            cancel.ThrowIfCancellationRequested();
            throw new TimeoutException("读取视频超时，请检查媒体文件。");
        }
        var report = await read;
        var duration = Regex.Match(report, @"(?m)^  Duration: (\d+):(\d+):(\d+(\.\d+)?)");
        var stream = Regex.Match(report, @"(?m)^\s*Stream #0:\d+[^:\r\n]*: Video: (\w+)[^\r\n]*?\b(\d{2,5})x(\d{2,5})\b");
        if (proc.ExitCode != 0 || !duration.Success || !stream.Success)
            throw new InvalidDataException($"视频「{Path.GetFileName(video)}」无法解码。");
        if (stream.Groups[1].Value != "h264")
            throw new InvalidDataException("请选择使用 H.264 编码的 MP4 录屏。");
        var seconds = int.Parse(duration.Groups[1].Value) * 3600 + int.Parse(duration.Groups[2].Value) * 60 +
                      double.Parse(duration.Groups[3].Value, CultureInfo.InvariantCulture);
        var width = int.Parse(stream.Groups[2].Value);
        var height = int.Parse(stream.Groups[3].Value);
        if (Regex.IsMatch(report, @"(?i)rotation of -?(90|270)(\.0+)? degrees")) (width, height) = (height, width);
        return (seconds, width, height, Regex.IsMatch(report, @"(?m)^\s*Stream #0:\d+[^:\r\n]*: Audio: "));
    }
}
