using System.Diagnostics;
using System.Globalization;

namespace DogSC.Core;

public enum ExportResolution { Original, HD720, FullHD1080, UHD4K }
public enum ExportQuality { Compact, Balanced, High }
public enum ExportEncoder { Software, Nvidia, Intel, Amd }
public enum ExportCanvas { Source, Landscape16x9, Portrait9x16, Square1x1, Portrait4x5, Classic4x3 }

/// <summary>Per-export settings. A preset bounds the long and short edges without changing aspect.</summary>
public sealed record ExportOptions(int Fps = 30, ExportResolution Resolution = ExportResolution.Original,
    ExportQuality Quality = ExportQuality.High, ExportEncoder Encoder = ExportEncoder.Software,
    ExportCanvas Canvas = ExportCanvas.Source)
{
    public (int Width, int Height) GetSize(int width, int height)
    {
        if (Fps is not (30 or 60) || !Enum.IsDefined(Quality) || !Enum.IsDefined(Encoder))
            throw new ArgumentException("请选择支持的帧率、画质和编码器。");
        if (width is <= 0 or > 32768 || height is <= 0 or > 32768)
            throw new ArgumentOutOfRangeException(nameof(width), "原片分辨率无效。");
        var shortEdge = Resolution switch
        {
            ExportResolution.Original => Math.Min(width, height) + Math.Min(width, height) % 2,
            ExportResolution.HD720 => 720,
            ExportResolution.FullHD1080 => 1080,
            ExportResolution.UHD4K => 2160,
            _ => throw new ArgumentOutOfRangeException(nameof(Resolution))
        };
        static int Even(double value) => Math.Max(2, 2 * (int)Math.Round(value / 2, MidpointRounding.AwayFromZero));
        var longEdge = Even(shortEdge * 16d / 9);
        if (Canvas != ExportCanvas.Source)
            return Canvas switch
            {
                ExportCanvas.Landscape16x9 => (longEdge, shortEdge),
                ExportCanvas.Portrait9x16 => (shortEdge, longEdge),
                ExportCanvas.Square1x1 => (shortEdge, shortEdge),
                ExportCanvas.Portrait4x5 => (shortEdge, Even(shortEdge * 5d / 4)),
                ExportCanvas.Classic4x3 => (Even(shortEdge * 4d / 3), shortEdge),
                _ => throw new ArgumentOutOfRangeException(nameof(Canvas))
            };
        if (Resolution == ExportResolution.Original) return (Even(width), Even(height));
        var scale = Math.Min(shortEdge / (double)Math.Min(width, height), longEdge / (double)Math.Max(width, height));
        return (Even(width * scale), Even(height * scale));
    }
}

public static partial class Exporter
{
    private static void AddVideoEncoder(List<string> args, ExportOptions options)
    {
        string quality = options.Quality switch
        {
            ExportQuality.High => "17",
            ExportQuality.Balanced => "21",
            ExportQuality.Compact => "26",
            _ => throw new ArgumentOutOfRangeException(nameof(options))
        };
        switch (options.Encoder)
        {
            case ExportEncoder.Software:
                args.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-crf", quality, "-pix_fmt", "yuv420p"]);
                break;
            case ExportEncoder.Nvidia:
                args.AddRange(["-c:v", "h264_nvenc", "-preset", "p4", "-rc", "vbr", "-cq", quality,
                    "-b:v", "0", "-pix_fmt", "yuv420p"]);
                break;
            case ExportEncoder.Intel:
                args.AddRange(["-c:v", "h264_qsv", "-preset", "medium", "-global_quality", quality,
                    "-async_depth", "2", "-pix_fmt", "nv12"]);
                break;
            case ExportEncoder.Amd:
                args.AddRange(["-c:v", "h264_amf", "-quality", "balanced", "-rc", "cqp",
                    "-qp_i", quality, "-qp_p", quality, "-pix_fmt", "nv12"]);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(options));
        }
        if (options.Encoder != ExportEncoder.Software) args.AddRange(["-bf", "0"]);
        args.AddRange(["-r", options.Fps.ToString(CultureInfo.InvariantCulture), "-threads:v", "4"]);
    }

    // The encoder may be compiled into FFmpeg while the device or driver is unavailable.
    // Exercise the actual requested output dimensions and rate using only a synthetic source.
    public static async Task<bool> ProbeEncoderAsync(string ffmpegPath, ExportEncoder encoder,
        int width, int height, int fps, CancellationToken token) =>
        await ProbeAsync(ffmpegPath, new ExportOptions(Fps: fps, Encoder: encoder), width, height, token)
            .ConfigureAwait(false) == null;

    private static async Task<string?> ProbeAsync(string ffmpegPath, ExportOptions options,
        int width, int height, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (options.Fps is not (30 or 60) || width is < 2 or > 32768 || height is < 2 or > 32768 ||
            width % 2 != 0 || height % 2 != 0) return "分辨率或帧率无效。";
        List<string> args = ["-nostdin", "-hide_banner", "-loglevel", "error", "-nostats", "-progress", "pipe:1",
            "-threads", "2", "-filter_threads", "2", "-f", "lavfi", "-i", $"color=s={width}x{height}:r={options.Fps}",
            "-frames:v", "6"];
        AddVideoEncoder(args, options);
        args.AddRange(["-f", "null", "-"]);
        var start = new ProcessStartInfo(ffmpegPath)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("无法启动 FFmpeg。");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        using var stop = deadline.Token.Register(() => Stop(process));
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().ConfigureAwait(false);
        var report = await output.ConfigureAwait(false);
        var error = await errors.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (deadline.IsCancellationRequested) return "编码器响应超时。";
        if (process.ExitCode == 0 && report.ReplaceLineEndings("\n").Split('\n').Contains("frame=6")) return null;
        return error.Contains("Driver does not support", StringComparison.OrdinalIgnoreCase)
            ? "当前显卡驱动版本过低。" : "请检查显卡及驱动是否支持此分辨率和帧率。";
    }
}
