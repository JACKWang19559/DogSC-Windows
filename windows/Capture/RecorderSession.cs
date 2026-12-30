using System.Diagnostics;
using System.Globalization;
using ScreenRecorderLib;

namespace DogSC.Capture;

/// <summary>One take. Start completes at the first encoded frame, not at source selection.</summary>
public sealed class RecorderSession : IAsyncDisposable
{
    private readonly Stopwatch _clock = new();
    private readonly object _gate = new();
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string?> _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CaptureRequest? _request;
    private Recorder? _recorder;
    private AudioSidecars? _tracks;
    private AudioPacketData? _pendingAudio;
    private string? _systemId;
    private string? _micId;
    private Task? _stop;
    private (int X, int Y, int Width, int Height) _bounds;
    private volatile bool _paused;
    private volatile bool _stopping;
    private bool _checkSilentClock;
    // Native submissions are not one-to-one with the frames written by the
    // encoder. This diagnostic hook reports submissions, not movie time.
    internal Action<int, double>? FrameObserver { get; init; }
    public event Action<string>? Failed;

    public double Elapsed { get { lock (_gate) return _clock.Elapsed.TotalSeconds; } }
    public (int X, int Y, int Width, int Height) Bounds =>
        _request is { Kind: CaptureKind.Window } window ? CaptureSource.WindowBounds(window.Window) : _bounds;

    public static int TargetBitrate(int width, int height, int frameRate) =>
        (int)Math.Clamp((long)width * height * frameRate / 5, 4_000_000, 60_000_000);

    public async Task StartAsync(CaptureRequest request, int frameRate = 30)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (frameRate is not (30 or 60)) throw new ArgumentOutOfRangeException(nameof(frameRate));
        if (_request != null || _stopping)
            throw new InvalidOperationException("请为新录制创建独立会话。");
        _request = request with { FilePath = Path.GetFullPath(request.FilePath) };
        if (File.Exists(_request.FilePath))
            throw new IOException("录制文件已存在，请使用新的文件名。");
        Directory.CreateDirectory(Path.GetDirectoryName(_request.FilePath)!);

        var options = RecorderOptions.Default;
        _bounds = CaptureSource.Configure(request, options);
        // Above 1600p at 60 fps the software MFT can write a shortened video
        // even with variable-rate capture. Prefer native GPU timestamps there.
        bool demanding = frameRate == 60 && (long)_bounds.Width * _bounds.Height > 2560 * 1600;
        _checkSilentClock = demanding && !request.Microphone && !request.SystemAudio;
        options.VideoEncoderOptions = new VideoEncoderOptions
        {
            Encoder = new H264VideoEncoder { EncoderProfile = H264Profile.High, BitrateMode = H264BitrateControlMode.CBR },
            // The Intel hardware MFT on the reference machine can exhaust its
            // sample allocator (0xc00d4a3e) part-way through a long recording.
            // Keep software H.264 for ordinary captures, including 4K30.
            IsHardwareEncodingEnabled = demanding,
            IsLowLatencyEnabled = demanding,
            // Fragmented recording preserves completed sections if a session
            // ends unexpectedly. Only successful takes are remuxed afterwards.
            IsFragmentedMp4Enabled = true,
            IsMp4FastStartEnabled = false,
            // Native timing preserves the duration of slow or idle sources.
            // Forced submissions can shorten a take under encoder load.
            IsFixedFramerate = false,
            Framerate = frameRate,
            Bitrate = TargetBitrate(_bounds.Width, _bounds.Height, frameRate)
        };
        // The editor draws an editable pointer from the separate mouse track.
        options.MouseOptions.IsMousePointerEnabled = false;
        // Click feedback is authored later. Never paint the dots into the source.
        options.MouseOptions.IsMouseClicksDetected = false;
        var audio = options.AudioOptions;
        audio.IsAudioEnabled = request.Microphone || request.SystemAudio;
        audio.Channels = AudioChannels.Stereo;
        audio.Bitrate = AudioBitrate.bitrate_192kbps;
        if (request.SystemAudio)
            audio.AudioSources.Add(LoopbackAudioSource.Default ??
                throw new InvalidOperationException("未找到声音输出设备，请连接扬声器或耳机，或关闭系统声音。"));
        if (request.Microphone)
            audio.AudioSources.Add(CaptureAudioSource.Default ??
                throw new InvalidOperationException("未找到麦克风，请连接麦克风或关闭麦克风录制。"));
        bool separate = request.SystemAudio && request.Microphone && File.Exists(request.FFmpegPath);
        audio.IsAudioPacketPreviewEnabled = separate;

        var recorder = Recorder.CreateRecorder(options);
        _recorder = recorder;
        if (separate)
        {
            _systemId = audio.AudioSources[0].ID;
            _micId = audio.AudioSources[1].ID;
            _tracks = new AudioSidecars(_request.FilePath, request.FFmpegPath);
            recorder.OnAudioPacketRecorded += (_, args) => _pendingAudio = args.AudioData;
        }
        recorder.OnFrameRecorded += OnFrame;
        recorder.OnRecordingFailed += (_, args) => Finish("录制失败，" + args.Error);
        recorder.OnRecordingComplete += (_, _) => Finish(null);
        try
        {
            recorder.Record(_request.FilePath);
            await _started.Task.WaitAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        }
        catch
        {
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private void OnFrame(object? sender, FrameRecordedEventArgs args)
    {
        FrameObserver?.Invoke(args.FrameNumber, Elapsed);
        // Native audio callbacks also run while paused. Only the packet paired
        // with a committed video frame belongs in the editable tracks.
        if (_tracks != null && _pendingAudio is { } audio)
        {
            _pendingAudio = null;
            byte[]? system = null, mic = null;
            foreach (var source in audio.Sources)
            {
                if (source.Id == _systemId) system = source.Data;
                if (source.Id == _micId) mic = source.Data;
            }
            _tracks.Offer(system, mic);
        }
        if (_started.Task.IsCompleted) return;
        lock (_gate)
        {
            if (_started.Task.IsCompleted || _stopping) return;
            _clock.Start();
            _started.TrySetResult();
        }
    }

    private void Finish(string? error)
    {
        lock (_gate) _clock.Stop();
        var interrupted = !_stopping && _started.Task.IsCompletedSuccessfully;
        _started.TrySetException(new InvalidOperationException(error ?? "录制在第一帧写入前已结束。"));
        if (!_finished.TrySetResult(error) || !interrupted) return;
        // Never dispose the C++/CLI recorder on its own callback thread.
        _ = Task.Run(() => Failed?.Invoke(error ?? "录制源已关闭。"));
    }

    public void Pause()
    {
        lock (_gate)
        {
            if (_paused || _stopping || !_started.Task.IsCompletedSuccessfully || _finished.Task.IsCompleted) return;
            _recorder!.Pause();
            _clock.Stop();
            _paused = true;
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            if (!_paused || _stopping || _finished.Task.IsCompleted) return;
            _recorder!.Resume();
            _clock.Start();
            _paused = false;
        }
    }

    public Task StopAsync()
    {
        lock (_gate)
        {
            _stopping = true;
            _clock.Stop();
            return _stop ??= _recorder == null ? Task.CompletedTask : Task.Run(FinalizeAsync);
        }
    }

    private async Task FinalizeAsync()
    {
        var recorder = _recorder!;
        bool completed = false;
        try
        {
            if (!_finished.Task.IsCompleted) recorder.Stop();
            var error = await _finished.Task.WaitAsync(TimeSpan.FromSeconds(60)).ConfigureAwait(false);
            if (error != null) throw new InvalidOperationException(error);
            if (!File.Exists(_request!.FilePath) || new FileInfo(_request.FilePath).Length == 0)
                throw new IOException("未生成录屏文件，请检查目标磁盘的剩余空间。");
            completed = true;
        }
        finally
        {
            recorder.Dispose();
            _recorder = null;
            if (_tracks != null) await _tracks.FinishAsync(completed).ConfigureAwait(false);
        }
        if (_checkSilentClock && Elapsed > 1 && !string.IsNullOrWhiteSpace(_request.FFmpegPath) &&
            await TryAlignSilentVideoAsync(_request, Elapsed).ConfigureAwait(false)) return;
        await RecordingContainer.FinalizeAsync(_request.FilePath, _request.FFmpegPath).ConfigureAwait(false);
    }

    // A saturated hardware encoder can advance a silent 4K60 stream more slowly
    // than the pointer and marker clock. Preserve all samples and their relative
    // spacing. Never retime audio, normal-rate captures, or partial recordings.
    private static async Task<bool> TryAlignSilentVideoAsync(CaptureRequest request, double elapsed)
    {
        string file = request.FilePath;
        string temp = Path.Combine(Path.GetDirectoryName(file)!, $".timing-{Guid.NewGuid():N}.mp4");
        async Task<(long Frames, double Seconds)> Copy(double? factor)
        {
            var info = new ProcessStartInfo(request.FFmpegPath)
            {
                CreateNoWindow = true, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { "-nostdin", "-loglevel", "error", "-xerror", "-n", "-progress", "pipe:1", "-nostats" }
            };
            if (factor.HasValue)
            {
                info.ArgumentList.Add("-itsscale:v:0");
                info.ArgumentList.Add(factor.Value.ToString("R", CultureInfo.InvariantCulture));
            }
            foreach (var arg in new[] { "-protocol_whitelist", "file", "-f", "mov", "-i", file,
                "-map", "0:v:0", "-c", "copy" }) info.ArgumentList.Add(arg);
            foreach (var arg in factor.HasValue ? new[] { "-movflags", "+faststart", "-f", "mp4", temp } :
                         new[] { "-f", "null", "-" }) info.ArgumentList.Add(arg);
            using var process = Process.Start(info) ?? throw new IOException("无法检查录制时间。");
            var errors = process.StandardError.ReadToEndAsync();
            long frames = 0, us = 0;
            while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (line.StartsWith("frame=", StringComparison.Ordinal)) long.TryParse(line.AsSpan(6), out frames);
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal)) long.TryParse(line.AsSpan(12), out us);
            }
            await process.WaitForExitAsync().ConfigureAwait(false);
            string error = await errors.ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException(error);
            return (frames, us / 1_000_000d);
        }
        try
        {
            var source = new FileInfo(file);
            long length = source.Length;
            var modified = source.LastWriteTimeUtc;
            var (frames, duration) = await Copy(null).ConfigureAwait(false);
            if (frames < 2 || duration < elapsed * .7 || duration >= elapsed - .12) return false;
            var adjusted = await Copy(elapsed / duration).ConfigureAwait(false);
            source.Refresh();
            if (adjusted.Frames != frames || Math.Abs(adjusted.Seconds - elapsed) > .08 ||
                source.Length != length || source.LastWriteTimeUtc != modified || new FileInfo(temp).Length <= 0) return false;
            File.Move(temp, file, overwrite: true);
            return true;
        }
        catch (Exception e) { Trace.TraceWarning("保留原始时间戳。" + e.Message); return false; }
        finally
        {
            try { File.Delete(temp); }
            catch (IOException e) { Trace.TraceWarning(e.Message); }
            catch (UnauthorizedAccessException e) { Trace.TraceWarning(e.Message); }
        }
    }

    public async ValueTask DisposeAsync()
    {
        // StartAsync/StopAsync surface encoder errors. Cleanup should not mask them.
        try { await StopAsync().ConfigureAwait(false); }
        catch (Exception e) { Trace.TraceWarning(e.Message); }
    }
}
