using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace DogSC.Core;

/// <summary>MusicFile is an imported sibling filename. Offset is measured on the finished timeline.</summary>
public sealed record AudioMix(double MainVolume = 1, string? MusicFile = null, double MusicDuration = 0,
    double MusicVolume = .25, double Offset = 0, double FadeIn = .5, double FadeOut = .5);

public sealed partial class Project
{
    public AudioMix Mix => _edit.Mix;
    public string? MusicPath => Mix.MusicFile is { } file
        ? Path.Combine(Path.GetDirectoryName(ProjectFile)!, file) : null;

    public bool SetMix(AudioMix mix)
    {
        ValidateMix(mix);
        return Commit(_edit with { Mix = mix });
    }

    public bool RemoveMusic() => Mix.MusicFile != null &&
        SetMix(Mix with { MusicFile = null, MusicDuration = 0, Offset = 0 });

    public async Task ImportMusicAsync(string file, string ffmpeg, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        file = Path.GetFullPath(file);
        if (!File.Exists(file) || file.StartsWith(@"\\", StringComparison.Ordinal) ||
            (OperatingSystem.IsWindows() && (file.AsSpan(2).Contains(':') ||
                new DriveInfo(Path.GetPathRoot(file)!).DriveType == DriveType.Network)) ||
            (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("请选择本地音频文件。");
        var demuxer = Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".mp3" => "mp3", ".m4a" or ".mp4" => "mov", ".aac" => "aac",
            ".wav" => "wav", ".flac" => "flac", ".ogg" => "ogg",
            _ => throw new InvalidDataException("请选择 MP3、M4A、AAC、WAV、FLAC、OGG 或 MP4。")
        };
        var dir = Path.GetDirectoryName(ProjectFiles.ProjectPath(ProjectFile))!;
        Directory.CreateDirectory(dir);
        var name = $"sound-{Guid.NewGuid():N}.m4a";
        var destination = Path.Combine(dir, name);
        var keep = false;
        try
        {
            var start = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
            };
            foreach (var arg in new[] { "-nostdin", "-n", "-hide_banner", "-nostats", "-loglevel", "error",
                "-progress", "pipe:1", "-protocol_whitelist", "file", "-f", demuxer, "-i", file,
                "-map", "0:a:0", "-map_metadata", "-1", "-map_chapters", "-1", "-af", "aresample=48000,asetpts=N/SR/TB",
                "-c:a", "aac", "-b:a", "192k", "-ac", "2", "-f", "ipod", destination })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new IOException("无法启动音频转换器。");
            using var stop = token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) when (process.HasExited) { }
            });
            var errors = process.StandardError.ReadToEndAsync();
            long micros = 0;
            while (await process.StandardOutput.ReadLineAsync() is { } line)
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                    long.TryParse(line.AsSpan(12), CultureInfo.InvariantCulture, out var position))
                    micros = Math.Max(position, micros);
            await process.WaitForExitAsync();
            await errors;
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0 || micros <= 0 || !File.Exists(destination))
                throw new IOException("无法读取这段音频，请检查文件及音轨。");
            if (micros > 86400000000) throw new InvalidDataException("配乐时长不能超过 24 小时。");
            keep = SetMix(Mix with { MusicFile = name, MusicDuration = micros / 1e6, Offset = 0 });
        }
        finally { if (!keep) File.Delete(destination); }
    }

    internal void ValidateMix(AudioMix mix)
    {
        if (mix == null || mix.MainVolume is not (>= 0 and <= 2) || mix.MusicVolume is not (>= 0 and <= 2) ||
            mix.FadeIn is not (>= 0 and <= 60) || mix.FadeOut is not (>= 0 and <= 60) ||
            mix.Offset is not (>= -86400 and <= 86400))
            throw new InvalidDataException("工程中的音量、偏移或淡入淡出时间无效。");
        if (mix.MusicFile == null)
        {
            if (mix.MusicDuration != 0) throw new InvalidDataException("没有配乐文件时，配乐时长应为零。");
            return;
        }
        if (!Regex.IsMatch(mix.MusicFile, @"\Asound-[a-f0-9]{32}\.m4a\z") ||
            mix.MusicDuration is not (> 0 and <= 86400))
            throw new InvalidDataException("工程中的配乐文件名或时长无效。");
        var path = Path.Combine(Path.GetDirectoryName(ProjectFile)!, mix.MusicFile);
        if (!File.Exists(path)) throw new FileNotFoundException("缺少工程配乐文件。", path);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("配乐不能使用链接文件。");
    }
}
