using System.Diagnostics;
using Windows.Devices.Enumeration;
using Windows.Media.Capture;
using Windows.Media.Devices;
using Windows.Media.MediaProperties;
using Windows.Storage;

namespace DogSC;

internal sealed record CameraDevice(string Id, string Name)
{
    public override string ToString() => Name;

    // Discover names only after opt-in. Enumeration never opens a camera or a microphone.
    public static async Task<CameraDevice[]> ListAsync(CancellationToken token = default)
    {
        var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture)
            .AsTask(token).WaitAsync(TimeSpan.FromSeconds(10), token);
        return devices.Where(d => d.IsEnabled && !string.IsNullOrWhiteSpace(d.Id))
            .Select(d => new CameraDevice(d.Id, d.Name)).ToArray();
    }

    public static CameraDevice Require(CameraDevice? selected, IReadOnlyList<CameraDevice> available)
    {
        if (selected == null || string.IsNullOrWhiteSpace(selected.Id))
            throw new InvalidOperationException("请选择摄像头，或关闭摄像头后录制屏幕。");
        // Never fall back to the default device if the selected camera was disconnected.
        return available.FirstOrDefault(d => d.Id == selected.Id) ??
            throw new InvalidOperationException("所选摄像头已断开。请重新连接并刷新设备列表。");
    }
}

/// <summary>One native camera take. An accompanying camera never opens the microphone.</summary>
internal sealed class CameraRecording : IAsyncDisposable
{
    private readonly Stopwatch _elapsed = new();
    private MediaCapture? _capture;
    private LowLagMediaRecording? _record;
    private bool _started;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    public string? FilePath { get; private set; }
    public double Elapsed => _elapsed.Elapsed.TotalSeconds;
    public event Action<string>? Failed;

    // MediaCapture must be initialized from the UI thread for the Windows permission prompt.
    public async Task PrepareAsync(CameraDevice selected, string folder, bool cameraOnly, bool microphone,
        CancellationToken token)
    {
        var device = CameraDevice.Require(selected, await CameraDevice.ListAsync(token));
        var includeMic = cameraOnly && microphone;
        var capture = _capture = new MediaCapture();
        capture.Failed += CaptureFailed;
        capture.RecordLimitationExceeded += LimitReached;
        try
        {
            var settings = new MediaCaptureInitializationSettings
            {
                VideoDeviceId = device.Id,
                StreamingCaptureMode = includeMic ? StreamingCaptureMode.AudioAndVideo : StreamingCaptureMode.Video
            };
            await capture.InitializeAsync(settings).AsTask(token).WaitAsync(Timeout, token);
            token.ThrowIfCancellationRequested();
            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p);
            if (!includeMic) profile.Audio = null;
            // Preserve 4:3 / portrait webcams too. Never upscale a VGA input to a stretched 16:9.
            var controller = capture.VideoDeviceController;
            if (controller.GetMediaStreamProperties(MediaStreamType.VideoRecord) is VideoEncodingProperties video &&
                video.Width > 1 && video.Height > 1)
            {
                var scale = Math.Min(1, Math.Min(1280d / video.Width, 720d / video.Height));
                profile.Video.Width = (uint)Math.Max(2, Math.Round(video.Width * scale / 2) * 2);
                profile.Video.Height = (uint)Math.Max(2, Math.Round(video.Height * scale / 2) * 2);
            }
            var directory = await StorageFolder.GetFolderFromPathAsync(folder).AsTask(token);
            var output = await directory.CreateFileAsync(cameraOnly ? "video.mp4" : "camera.mp4",
                CreationCollisionOption.FailIfExists).AsTask(token);
            FilePath = output.Path;
            _record = await capture.PrepareLowLagRecordToStorageFileAsync(profile, output)
                .AsTask(token).WaitAsync(Timeout, token);
        }
        catch (UnauthorizedAccessException ex)
        {
            var devices = includeMic ? "摄像头和麦克风" : "摄像头";
            throw new InvalidOperationException($"请在 Windows「隐私和安全性」中允许桌面应用访问{devices}，并检查工程目录是否可写。", ex);
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            throw new InvalidOperationException($"无法启用摄像头。请检查设备连接、占用和系统权限。\n{ex.Message}", ex);
        }
    }

    public async Task StartAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await _record!.StartAsync().AsTask(token).WaitAsync(Timeout, token);
        _started = true;
        _elapsed.Start();
    }

    public async Task SetPausedAsync(bool paused)
    {
        if (paused)
        {
            _elapsed.Stop();
            await _record!.PauseAsync(MediaCapturePauseBehavior.RetainHardwareResources).AsTask().WaitAsync(Timeout);
        }
        else
        {
            _elapsed.Start();
            await _record!.ResumeAsync().AsTask().WaitAsync(Timeout);
        }
    }

    private void CaptureFailed(MediaCapture sender, MediaCaptureFailedEventArgs args) =>
        Failed?.Invoke($"摄像头录制中断（0x{args.Code:X8}）。{args.Message}");

    private void LimitReached(MediaCapture sender) => Failed?.Invoke("摄像头已达到设备录制时长限制。");

    // Release the device even when the encoder rejects Stop or the user cancels initialization.
    public async Task StopAsync()
    {
        _elapsed.Stop();
        var capture = _capture;
        if (capture == null) return;
        _capture = null;
        capture.Failed -= CaptureFailed;
        capture.RecordLimitationExceeded -= LimitReached;
        try
        {
            if (_record != null)
            {
                if (_started) await _record.StopAsync().AsTask().WaitAsync(Timeout);
                await _record.FinishAsync().AsTask().WaitAsync(Timeout);
            }
        }
        finally
        {
            _record = null;
            capture.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { await StopAsync(); }
        catch (Exception ex) { Workspace.Log(ex); }
    }
}
