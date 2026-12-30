using System.Diagnostics;

namespace DogSC.Core;

public static partial class Exporter
{
    // Feed the encoder from a worker thread. Blocking pipes provide backpressure, so memory
    // stays at one source, one optional overlay and one output buffer regardless of duration.
    private static void RenderFrames(string exe, Stream sink, Part part, VideoSource source, CameraPlan camera,
        int width, int height, Caption[] captions, CaptionStyle style, TitleCue[] titles, CancellationToken token)
    {
        var clip = part.Clip;
        // End is exclusive. Rounding at a cut must never expose a final frame
        // from a mask whose range runs right up to that boundary.
        var last = Math.BitDecrement(clip.End);
        double SourceTime(int frame) => clip.IsFreeze ? clip.Start :
            Math.Min(last, clip.Start + frame / (double)part.Fps * clip.Speed);

        using var primary = new FrameReader(exe, source.VideoFile, source.Duration, source.Width, source.Height,
            clip, part.Count, part.Fps, token);
        var overlay = source.Visuals.ShowOverlay ? source.Overlay : null;
        var begin = 0;
        var end = part.Count;
        Clip? interval = null;
        if (overlay != null)
        {
            // One source interval maps to a contiguous range of visible overlay frames.
            // Test on the original recording clock, including negative capture offsets.
            while (begin < end && !overlay.IsActive(SourceTime(begin))) begin++;
            while (end > begin && !overlay.IsActive(SourceTime(end - 1))) end--;
            if (begin < end)
            {
                var start = overlay.Still ? 0 : Math.Max(0, SourceTime(begin) - overlay.Offset);
                interval = overlay.Still || clip.IsFreeze
                    ? new Clip(start, start, FreezeDuration: clip.Duration)
                    : new Clip(start, Math.Min(overlay.Duration, clip.End - overlay.Offset), clip.Speed);
            }
        }
        using var secondary = interval == null || overlay == null ? null :
            new FrameReader(exe, overlay.VideoFile, overlay.Duration, overlay.Width, overlay.Height,
                interval, end - begin, part.Fps, token);
        using var compositor = new FrameCompositor(width, height);
        var output = new byte[checked(width * height * 4)];
        var cue = 0;
        for (var frame = 0; frame < part.Count; frame++)
        {
            token.ThrowIfCancellationRequested();
            var input = primary.ReadFrame();
            var picture = frame >= begin && frame < end ? secondary?.ReadFrame() : null;
            var time = (part.First + frame) / (double)part.Fps;
            while (cue < captions.Length && captions[cue].End <= time) cue++;
            compositor.Render(source, SourceTime(frame), camera.At(time),
                input, source.Width, source.Height, picture, overlay?.Width ?? 0, overlay?.Height ?? 0, output,
                cue < captions.Length && captions[cue].Start <= time ? captions[cue] : null, style, titles, time);
            sink.Write(output);
        }
        primary.Complete();
        secondary?.Complete();
    }

    private static void Stop(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { /* Already closed. */ }
        catch (System.ComponentModel.Win32Exception) when (process.HasExited) { }
    }

    private sealed class FrameReader : IDisposable
    {
        private readonly Process _process;
        private readonly Task<string> _errors;
        private readonly CancellationTokenRegistration _stop;
        private readonly byte[] _pixels;
        private readonly bool _hold;
        private bool _hasFrame;

        public FrameReader(string exe, string path, double duration, int width, int height,
            Clip clip, int count, int fps, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            _pixels = new byte[checked(width * height * 4)];
            _hold = clip.IsFreeze;
            var seek = Math.Max(0, (int)clip.Start - 1);
            var filter = VideoFilter(clip, duration, seek, _hold ? 1 : count, fps, raw: true);
            var start = new ProcessStartInfo(exe)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var arg in new[] { "-nostdin", "-hide_banner", "-loglevel", "error", "-xerror",
                "-protocol_whitelist", "file", "-threads:v", "2", "-filter_threads", "2",
                "-ss", Number(seek), "-f", "mov", "-i", path,
                "-map", "0:v:0", "-vf", filter, "-pix_fmt", "bgra", "-fps_mode", "passthrough",
                "-c:v", "rawvideo", "-threads:v", "1", "-f", "rawvideo", "pipe:1" })
                start.ArgumentList.Add(arg);
            _process = Process.Start(start) ?? throw new IOException("启动视频解码器失败。");
            _stop = token.Register(() => Stop(_process));
            _errors = _process.StandardError.ReadToEndAsync();
        }

        public byte[] ReadFrame()
        {
            if (_hold && _hasFrame) return _pixels;
            try { _process.StandardOutput.BaseStream.ReadExactly(_pixels); }
            catch (EndOfStreamException)
            {
                Complete();
                throw new IOException("素材画面不完整，请检查原片和画中画文件。");
            }
            _hasFrame = true;
            return _pixels;
        }

        public void Complete()
        {
            if (_process.StandardOutput.BaseStream.ReadByte() != -1)
                throw new IOException("素材实际分辨率与工程记录不一致，请重新导入。");
            _process.WaitForExit();
            if (_process.ExitCode == 0) return;
            var message = _errors.GetAwaiter().GetResult().Trim();
            throw new IOException("视频解码失败。" + (message.Length > 900 ? message[^900..] : message));
        }

        public void Dispose()
        {
            _stop.Dispose();
            Stop(_process);
            _process.WaitForExit();
            _process.Dispose();
        }
    }
}
