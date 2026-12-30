using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DogSC.Core;

/// <summary>Offline Whisper on retained audio only. No video, sidecar, or captions leave this machine.</summary>
public static class Transcription
{
    private const int Rate = 16000;
    private sealed record Span(int Index, double Start, double End, double Speed, double Timeline);

    private sealed class Phase(IProgress<double>? progress, double offset) : IProgress<double>
    {
        public void Report(double value) => progress?.Report(offset + value / 2);
    }

    public static async Task<IReadOnlyList<Caption>> BilingualAsync(Project project, string ffmpeg,
        string directory, string language, IProgress<double>? progress, CancellationToken token)
    {
        var original = await RunAsync(project, ffmpeg, directory, language, false, new Phase(progress, 0), token)
            .ConfigureAwait(false);
        if (original.Count == 0) { progress?.Report(1); return original; }
        var english = await RunAsync(project, ffmpeg, directory, language, true, new Phase(progress, .5), token)
            .ConfigureAwait(false);
        return AlignTranslations(original, english);
    }

    public static async Task<IReadOnlyList<Caption>> RunAsync(Project project, string ffmpeg,
        string speechDirectory, string language, bool translate, IProgress<double>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        language = language.Trim().ToLowerInvariant();
        if (!Regex.IsMatch(language, @"^(auto|[a-z]{2,3})$"))
            throw new ArgumentException("请选择输入语音的语言。", nameof(language));
        var sources = project.Sources;
        var parts = RetainedAudio(project.Clips, sources);
        var timeline = project.TimelineDuration;
        var total = parts.Sum(p => p.End - p.Start);
        progress?.Report(0);
        if (total <= 0) { progress?.Report(1); return []; }
        speechDirectory = Path.GetFullPath(speechDirectory);
        var cli = Path.Combine(speechDirectory, "whisper-cli.exe");
        var model = Path.Combine(speechDirectory, "ggml-base.bin");
        if (!File.Exists(cli) || !File.Exists(model))
            throw new FileNotFoundException("缺少离线语音组件，请完整解压 DogSC 的 speech 文件夹。");
        if (File.Exists(ffmpeg)) ffmpeg = Path.GetFullPath(ffmpeg);
        var result = new List<Caption>();
        var work = Directory.CreateTempSubdirectory("DogSC-Speech-");
        var wave = Path.Combine(work.FullName, "input.wav");
        var prefix = Path.Combine(work.FullName, "result");
        var json = prefix + ".json";
        try
        {
            // The native Windows CLI accepts narrow argv. Keep every filename it sees ASCII,
            // even when DogSC and the Windows profile are both installed under Chinese names.
            var cwd = speechDirectory;
            var input = wave;
            var output = prefix;
            var modelArg = Path.GetFileName(model);
            if (!wave.All(char.IsAscii))
            {
                cwd = work.FullName;
                input = Path.GetFileName(wave);
                output = Path.GetFileName(prefix);
                modelArg = Path.GetRelativePath(cwd, model);
                if (!modelArg.All(char.IsAscii))
                {
                    modelArg = Path.GetFileName(model);
                    await using var src = File.OpenRead(model);
                    await using var local = File.Create(Path.Combine(cwd, modelArg));
                    await src.CopyToAsync(local, token).ConfigureAwait(false);
                }
            }
            var done = 0d;
            foreach (var part in parts)
            {
                token.ThrowIfCancellationRequested();
                var source = sources[part.Index];
                var file = ProjectFiles.VideoPath(project.ProjectFile, Path.GetFileName(source.VideoFile));
                var duration = part.End - part.Start;
                void Report(double fraction) => progress?.Report(Math.Min(.999,
                    (done + duration * Math.Clamp(fraction, 0, 1)) / total));
                File.Delete(wave);
                File.Delete(json);
                // Decode speech at its natural tempo. Mapping each cue back to the edited
                // clock works even at 100×, where time-compressed words are indecipherable.
                var seek = Math.Max(0, (int)part.Start - 1);
                var first = (long)Math.Round((part.Start - seek) * Rate);
                var past = (long)Math.Round((part.End - seek) * Rate);
                var filter = $"aresample={Rate}:first_pts=0,atrim=start_sample={first}:end_sample={past}," +
                             "asetpts=PTS-STARTPTS,aformat=channel_layouts=mono,volumedetect";
                var silent = false;
                await Execute(ffmpeg, work.FullName,
                    ["-nostdin", "-hide_banner", "-nostats", "-progress", "pipe:2", "-protocol_whitelist", "file",
                     "-ss", seek.ToString(CultureInfo.InvariantCulture), "-f", "mov", "-i", file, "-map", "0:a:0",
                     "-af", filter, "-c:a", "pcm_s16le", "-ar", "16000", "-ac", "1", wave],
                    line =>
                    {
                        if (line.StartsWith("out_time_us=") && long.TryParse(line.AsSpan(12), out var micros))
                            Report(.12 * micros / (duration * 1e6));
                        if (line.Contains("Parsed_volumedetect") && Regex.IsMatch(line, @"max_volume: -(?:[89]\d|\d{3})\."))
                            silent = true;
                    }, token).ConfigureAwait(false);
                Report(.12);
                if (!silent && new FileInfo(wave).Length > 100)
                {
                    List<string> args = ["-m", modelArg, "-f", input, "-l", language, "-ng", "-sns", "-pp",
                        "-oj", "-of", output, "-t", Math.Clamp(Environment.ProcessorCount / 2, 1, 6).ToString()];
                    if (translate) args.Add("-tr");
                    await Execute(cli, cwd, args, line =>
                    {
                        var match = Regex.Match(line, @"progress\s*=\s*(\d+)%");
                        if (match.Success) Report(.12 + .87 * int.Parse(match.Groups[1].Value) / 100);
                    }, token).ConfigureAwait(false);
                    if (!File.Exists(json)) throw new IOException("离线识别没有返回结果，请检查语音语言。");
                    await using var stream = File.OpenRead(json);
                    using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
                    foreach (var item in doc.RootElement.GetProperty("transcription").EnumerateArray())
                    {
                        var text = item.GetProperty("text").GetString()?.Trim();
                        if (string.IsNullOrEmpty(text)) continue;
                        var offsets = item.GetProperty("offsets");
                        double At(string name) => part.Timeline +
                            Math.Clamp(offsets.GetProperty(name).GetDouble() / 1000, 0, duration) / part.Speed;
                        var start = Math.Max(At("from"), result.Count == 0 ? 0 : result[^1].End);
                        var end = Math.Min(timeline, At("to"));
                        if (end > start) result.Add(new Caption(start, end, text));
                    }
                }
                done += duration;
                Report(0);
            }
            token.ThrowIfCancellationRequested();
            progress?.Report(1);
            return result;
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    private static List<Span> RetainedAudio(IReadOnlyList<Clip> clips, IReadOnlyList<VideoSource> sources)
    {
        var parts = new List<Span>();
        var time = 0d;
        const int maxSeconds = 900; // Bound WAV space and native decoder memory on long recordings.
        for (var i = 0; i < clips.Count; i++)
        {
            var clip = clips[i];
            if (!clip.IsFreeze && sources[clip.SourceIndex].HasAudio)
            {
                // Keep the context of a sentence across an unedited split.
                while (i + 1 < clips.Count && clips[i + 1] is { IsFreeze: false } next &&
                       next.SourceIndex == clip.SourceIndex && next.Speed == clip.Speed && next.Start == clip.End)
                {
                    clip = clip with { End = next.End };
                    i++;
                }
                for (var start = clip.Start; start < clip.End; start += maxSeconds)
                    parts.Add(new Span(clip.SourceIndex, start, Math.Min(clip.End, start + maxSeconds),
                        clip.Speed, time + (start - clip.Start) / clip.Speed));
            }
            time += clip.Duration;
        }
        return parts;
    }

    /// <summary>Keep original cue boundaries. A translation can span several source lines or vice versa.</summary>
    public static IReadOnlyList<Caption> AlignTranslations(IReadOnlyList<Caption> original, IReadOnlyList<Caption> english)
    {
        var rows = new List<Caption>(original.Count);
        var first = 0;
        foreach (var cue in original)
        {
            while (first < english.Count && english[first].End <= cue.Start) first++;
            var matches = new List<string>();
            for (var i = first; i < english.Count && english[i].Start < cue.End; i++)
            {
                var e = english[i];
                var overlap = Math.Min(e.End, cue.End) - Math.Max(e.Start, cue.Start);
                if (overlap >= .5 * Math.Min(e.End - e.Start, cue.End - cue.Start)) matches.Add(e.Text);
            }
            var translated = string.Join(" ", matches);
            // Auto-detection may find a clip already in English in a multilingual project.
            rows.Add(translated.Length == 0 || string.Equals(translated, cue.Text, StringComparison.OrdinalIgnoreCase)
                ? cue : cue with { Translation = translated });
        }
        return rows;
    }

    private static async Task Execute(string exe, string cwd, List<string> args, Action<string> progress,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(exe)
        {
            WorkingDirectory = cwd, CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardError = true, RedirectStandardOutput = true, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("无法启动离线语音组件。");
        using var cancel = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) when (process.HasExited) { }
        });
        var output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        var last = "";
        while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            progress(line);
            if (line.Length != 0) last = line;
        }
        await process.WaitForExitAsync().ConfigureAwait(false);
        await output.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
            throw new IOException($"离线语音处理失败（{Path.GetFileName(exe)}，{process.ExitCode}）。" +
                                  (last.Length > 400 ? last[..400] : last));
    }
}
