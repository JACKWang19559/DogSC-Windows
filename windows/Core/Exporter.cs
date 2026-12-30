using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace DogSC.Core;

/// <summary>Frame-accurate export. FFmpeg 7+ reads the graph from disk, avoiding the Windows command line limit.</summary>
public static partial class Exporter
{
    private const int AudioRate = 48000;

    public static Task ExportAsync(Project project, string outputFile, string ffmpegPath,
        IProgress<double>? progress, CancellationToken cancellationToken) =>
        ExportAsync(project, outputFile, ffmpegPath, new ExportOptions(), progress, cancellationToken);

    public static async Task ExportAsync(Project project, string outputFile, string ffmpegPath, ExportOptions options,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (width, height) = options.GetSize(project.Width, project.Height);
        var output = Path.GetFullPath(outputFile);
        ProjectFiles.ProjectPath(project.ProjectFile);
        var parts = RenderParts(project.Clips, options.Fps);
        var sources = project.Sources;
        foreach (var index in parts.Select(p => p.Clip.SourceIndex).Distinct())
        {
            var path = sources[index].VideoFile;
            ProjectFiles.VideoPath(project.ProjectFile, Path.GetFileName(path));
            if (!File.Exists(path)) throw new FileNotFoundException("找不到录制原片。", path);
            if (sources[index] is { Visuals.ShowOverlay: true, Overlay: { } overlay })
            {
                ProjectFiles.VideoPath(project.ProjectFile, Path.GetFileName(overlay.VideoFile));
                if (!File.Exists(overlay.VideoFile)) throw new FileNotFoundException("找不到画中画素材。", overlay.VideoFile);
            }
        }
        ProjectFiles.CheckOutput(project, output);
        var camera = project.Camera;
        var style = project.CaptionStyle;
        var captions = style.Visible ? project.Captions.ToArray() : Array.Empty<Caption>();
        var titles = project.Titles.ToArray();
        var mix = project.Mix;
        project.ValidateMix(mix);
        var audio = project.HasAudio && mix.MainVolume > 0;
        var totalFrames = parts.Sum(p => p.Count);
        var samples = (long)totalFrames * (AudioRate / options.Fps);
        var music = MusicLayer.Create(project.MusicPath, mix, samples);
        var join = parts.Count > 1 || music != null || (audio && mix.MainVolume != 1);
        var scratch = Path.Combine(Path.GetDirectoryName(output)!, $".dogsc-{Guid.NewGuid():N}");
        var script = Path.Combine(scratch, "filters.txt");
        var manifest = Path.Combine(scratch, "clips.ffconcat");
        var temporary = Path.Combine(scratch, "output.mp4");
        var files = new List<string> { script, manifest, temporary };
        progress?.Report(0);
        if (options.Encoder != ExportEncoder.Software)
        {
            var error = await ProbeAsync(ffmpegPath, options, width, height, cancellationToken).ConfigureAwait(false);
            if (error != null)
                throw new IOException($"{options.Encoder} 硬件编码不可用。{error}可以改用软件编码导出。");
        }
        Directory.CreateDirectory(scratch);
        try
        {
            // Render in timeline order, one decoder at a time. A split/concat graph would buffer
            // every decoded frame of an early range while waiting for a later range moved ahead of it.
            var playlist = new StringBuilder("ffconcat version 1.0\n");
            for (var i = 0; i < parts.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var part = parts[i];
                var source = sources[part.Clip.SourceIndex];
                var path = join ? Path.Combine(scratch, $"clip-{i}.mov") : temporary;
                if (join)
                {
                    files.Add(path);
                    playlist.AppendLine($"file clip-{i}.mov");
                    playlist.AppendLine($"duration {Number(part.Count / (double)part.Fps)}");
                }
                // Whole seconds of preroll preserve the output frame grid across seeks.
                var seek = Math.Max(0, (int)part.Clip.Start - 1);
                var effects = options.Canvas != ExportCanvas.Source || source.Visuals.HasEffects ||
                    captions.Length > 0 || titles.Length > 0;
                var graph = BuildGraph(part, source, seek, width, height, audio, camera, effects);
                await File.WriteAllTextAsync(script, graph, Encoding.ASCII, cancellationToken).ConfigureAwait(false);
                var args = new List<string> { "-filter_complex_threads", "2" };
                if (effects)
                    args.AddRange(["-f", "rawvideo", "-pixel_format", "bgra", "-video_size", $"{width}x{height}",
                        "-framerate", part.Fps.ToString(CultureInfo.InvariantCulture), "-i", "pipe:0"]);
                if (!effects || (audio && source.HasAudio && !part.Clip.IsFreeze))
                    args.AddRange(["-protocol_whitelist", "file", "-threads:v", "2", "-ss", Number(seek),
                        "-f", "mov", "-i", source.VideoFile]);
                args.AddRange(["-/filter_complex", script, "-map", "[video]"]);
                AddVideoEncoder(args, options);
                if (audio) args.AddRange(["-map", "[audio]"]);
                if (join)
                {
                    // PCM avoids AAC encoder delays at every cut. No B-frame reorder delay
                    // across independently encoded segments, even for a one-frame clip.
                    if (audio) args.AddRange(["-c:a", "pcm_s16le"]);
                    if (options.Encoder == ExportEncoder.Software) args.AddRange(["-bf", "0"]);
                    args.AddRange(["-movie_timescale", "48000", "-f", "mov", path]);
                }
                else FinalOptions(args, audio, temporary);
                await Run(ffmpegPath, args, path, part.Count, frame =>
                    progress?.Report(Math.Min((part.First + Math.Min(frame, part.Count)) /
                        (double)totalFrames * (join ? 0.95 : 1), 0.99)), cancellationToken,
                    effects ? sink => RenderFrames(ffmpegPath, sink, part, source, camera, width, height,
                                                   captions, style, titles, cancellationToken)
                            : null).ConfigureAwait(false);
            }
            if (join)
            {
                await File.WriteAllTextAsync(manifest, playlist.ToString(), Encoding.ASCII, cancellationToken)
                          .ConfigureAwait(false);
                List<string> args = ["-protocol_whitelist", "file", "-f", "concat", "-safe", "1", "-i", manifest];
                var audioMap = AddAudioMix(args, audio, music, mix, samples);
                args.AddRange(["-map", "0:v:0", "-c:v", "copy"]);
                if (audioMap != null) args.AddRange(["-map", audioMap]);
                FinalOptions(args, audioMap != null, temporary);
                await Run(ffmpegPath, args, temporary, totalFrames,
                    frame => progress?.Report(Math.Min(0.95 + frame * 0.05 / totalFrames, 0.99)),
                    cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            ProjectFiles.CheckOutput(project, output);
            File.Move(temporary, output, overwrite: true);
            progress?.Report(1);
        }
        finally
        {
            foreach (var file in files) File.Delete(file);
            Directory.Delete(scratch);
        }
    }

    private static void FinalOptions(List<string> args, bool audio, string output)
    {
        if (audio) args.AddRange(["-c:a", "aac", "-b:a", "192k"]);
        args.AddRange(["-movflags", "+faststart", "-f", "mp4", output]);
    }

    private static async Task Run(string exe, List<string> args, string output, int expectedFrames, Action<int> onFrame,
        CancellationToken cancellationToken, Action<Stream>? feed = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = feed != null,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        foreach (var arg in new[] { "-nostdin", "-hide_banner", "-loglevel", "error", "-nostats",
                                    "-progress", "pipe:1" }.Concat(args)) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("启动 FFmpeg 失败。");
        using var stop = cancellationToken.Register(() => Stop(process));
        var errors = process.StandardError.ReadToEndAsync();
        var writer = feed == null ? Task.CompletedTask : Task.Run(() =>
        {
            try
            {
                using var input = process.StandardInput;
                feed(input.BaseStream);
            }
            catch
            {
                Stop(process);
                cancellationToken.ThrowIfCancellationRequested();
                throw;
            }
        });
        var rendered = 0;
        while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (line.StartsWith("frame=", StringComparison.Ordinal) && int.TryParse(line.AsSpan(6), out rendered))
                onFrame(rendered);
        }
        await process.WaitForExitAsync().ConfigureAwait(false);
        var message = (await errors.ConfigureAwait(false)).Trim();
        await writer.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (process.ExitCode != 0 || !File.Exists(output) || new FileInfo(output).Length == 0)
            throw new IOException("视频导出失败。" + (message.Length > 900 ? message[^900..] : message));
        // An empty decode can still leave a valid audio-only container and a successful exit code.
        if (rendered != expectedFrames)
            throw new IOException($"视频帧数不完整，预计 {expectedFrames} 帧，实际 {rendered} 帧。请检查录制原片。");
    }

    private static int Frames(double seconds, int fps) =>
        checked((int)Math.Round(seconds * fps, MidpointRounding.AwayFromZero));
    private static string Number(double value) => value.ToString("0.############", CultureInfo.InvariantCulture);
    private sealed record Part(Clip Clip, int First, int Count, int Fps);

    private static List<Part> RenderParts(IReadOnlyList<Clip> clips, int fps)
    {
        var parts = new List<Part>();
        var time = 0d;
        var first = 0;
        for (var i = 0; i < clips.Count; i++)
        {
            var clip = clips[i];
            while (!clip.IsFreeze && i + 1 < clips.Count && clips[i + 1] is { IsFreeze: false } next &&
                   clip.SourceIndex == next.SourceIndex && clip.End == next.Start && clip.Speed == next.Speed)
            {
                clip = clip with { End = next.End };
                i++;
            }
            // Round the cumulative endpoint to prevent timing drift after many fractional trims.
            var end = time + clip.Duration;
            var count = Math.Max(1, Frames(end, fps) - first);
            parts.Add(new Part(clip, first, count, fps));
            first += count;
            time = end;
        }
        return parts;
    }

    private static string VideoFilter(Clip clip, double duration, int seek, int count, int fps, bool raw)
    {
        var graph = new StringBuilder();
        var last = Math.Max(1, Frames(duration - seek, fps));
        var start = (clip.Start - seek) * fps;
        var first = Math.Min(last - 1, clip.IsFreeze || raw
            ? (int)Math.Floor(start + 1e-8)
            : Frames(clip.Start - seek, fps));
        var end = raw ? (int)Math.Ceiling((clip.End - seek) * fps - 1e-8) : Frames(clip.End - seek, fps);
        var past = clip.IsFreeze ? first + 1 : Math.Max(first + 1, end);
        graph.Append($"fps={fps}:start_time=0,");
        if (!raw) graph.Append("format=yuv420p,pad=ceil(iw/2)*2:ceil(ih/2)*2,");
        graph.Append($"tpad=stop_mode=clone:stop=-1,trim=start_frame={first}:end_frame={past},");
        if (clip.IsFreeze) graph.Append("setpts=PTS-STARTPTS,tpad=stop_mode=clone:stop=-1,");
        else
        {
            // Exact frame ticks and ceiling resampling select the visible frame at each timestamp.
            // Composited layers share the same subframe clock, even when the clip
            // starts between two source frames or the webcam has a fractional offset.
            var phase = raw ? "-" + Number(Math.Max(0, start - first) * 10000) : "";
            var origin = raw ? ":start_time=0" : "";
            graph.Append($"settb=1/{fps * 10000},setpts=(PTS-STARTPTS{phase})/{Number(clip.Speed)},")
                 .Append($"tpad=stop_mode=clone:stop=-1,fps={fps}{origin}:round=up,");
        }
        return graph.Append($"trim=end_frame={count},settb=1/{fps},setpts=N").ToString();
    }

    private static string BuildGraph(Part part, VideoSource source, int seek, int width, int height,
        bool audio, CameraPlan camera, bool effects)
    {
        var clip = part.Clip;
        var graph = new StringBuilder("[0:v:0]");
        if (!effects)
        {
            graph.Append(VideoFilter(clip, source.Duration, seek, part.Count, part.Fps, raw: false));
            if (camera.Moves.Count > 1)
                AppendCamera(graph, camera.Moves, part.First / (double)part.Fps, part.Count, part.Fps);
            graph.Append($",scale={width}:{height}:force_original_aspect_ratio=decrease:force_divisible_by=2,")
                 .Append($"pad={width}:{height}:(ow-iw)/2:(oh-ih)/2:black,");
        }
        graph.Append("setsar=1[video]");
        if (!audio) return graph.ToString();

        graph.AppendLine(";");
        var length = (long)part.Count * (AudioRate / part.Fps);
        if (!source.HasAudio || clip.IsFreeze)
            graph.Append($"anullsrc=r={AudioRate}:cl=stereo,");
        else
        {
            var firstSample = (long)Math.Round((clip.Start - seek) * AudioRate);
            var pastSample = (long)Math.Round((clip.End - seek) * AudioRate);
            graph.Append($"[{(effects ? 1 : 0)}:a:0]aresample={AudioRate}:first_pts=0,aformat=channel_layouts=stereo,")
                 .Append($"apad=whole_len={pastSample},atrim=start_sample={firstSample}:end_sample={pastSample},")
                 .Append("asetpts=PTS-STARTPTS,");
            // Above 2x, one atempo filter can skip audio samples. Chain smaller
            // pitch-preserving steps instead, including e.g. 2×2×2×1.5 for 12x.
            var tempo = clip.Speed;
            while (tempo > 2)
            {
                graph.Append("atempo=2,");
                tempo /= 2;
            }
            if (tempo != 1) graph.Append($"atempo={Number(tempo)},");
            graph.Append($"apad=whole_len={length},");
        }
        return graph.Append($"atrim=end_sample={length},asetpts=N/SR/TB[audio]").ToString();
    }

    private static void AppendCamera(StringBuilder graph, IReadOnlyList<Move> moves, double time, int totalFrames, int fps)
    {
        // perspective samples subpixel coordinates. Integer crop + resize produces a visible
        // one-pixel wobble on text. A balanced decision tree keeps FFmpeg evaluation logarithmic.
        string Edge(Func<Crop, double> edge, int begin, int end)
        {
            if (begin + 1 < end)
            {
                var mid = begin + (end - begin) / 2;
                var a = Edge(edge, begin, mid);
                var b = Edge(edge, mid, end);
                if (a == b) return a;
                // FFmpeg's perspective "on" starts at 1, whereas the first video PTS is zero.
                return $"if(lt(on,{Number(1 + (moves[mid].Start - time) * fps)}),{a},{b})";
            }
            var move = moves[begin];
            var from = edge(move.From);
            var to = edge(move.To);
            if (from == to || move.EaseStart == move.End) return Number(to);
            var t = $"clip((on-({Number(1 + (move.EaseStart - time) * fps)}))/{Number((move.End - move.EaseStart) * fps)},0,1)";
            return $"({Number(from)}+({Number((to - from) / 2)})*(1-cos(PI*{t})))";
        }
        // FFmpeg parses perspective expressions on every enabled frame. Keep them short on
        // long recordings, and bypass the resampler altogether while the view is at 100%.
        var batch = Math.Max(128, (moves.Count + 3) / 4);
        for (var begin = 0; begin < moves.Count; begin += batch)
        {
            var end = Math.Min(begin + batch, moves.Count);
            var active = new List<(int Start, int End)>();
            for (var i = begin; i < end; i++)
            {
                var move = moves[i];
                var first = Math.Max(0, (int)Math.Ceiling((move.Start - time) * fps - 1e-8));
                var past = i == moves.Count - 1 ? totalFrames : Math.Min(totalFrames,
                    (int)Math.Ceiling((moves[i + 1].Start - time) * fps - 1e-8));
                if (move.To == Crop.Full) past = Math.Min(past, (int)Math.Ceiling((move.End - time) * fps - 1e-8));
                if (first >= past) continue;
                if (active.Count > 0 && active[^1].End == first) active[^1] = (active[^1].Start, past);
                else active.Add((first, past));
            }
            if (active.Count == 0) continue;
            var enabled = string.Join("+", active.Select(r => $"between(n,{r.Start},{r.End - 1})"));
            var left = Edge(c => c.Left, begin, end);
            var right = Edge(c => c.Left + c.Size, begin, end);
            var top = Edge(c => c.Top, begin, end);
            var bottom = Edge(c => c.Top + c.Size, begin, end);
            graph.Append($",perspective=eval=frame:interpolation=cubic:enable='{enabled}'")
                 .Append($":x0='W*{left}':y0='H*{top}':x1='W*{right}':y1='H*{top}'")
                 .Append($":x2='W*{left}':y2='H*{bottom}':x3='W*{right}':y3='H*{bottom}'");
        }
    }
}
