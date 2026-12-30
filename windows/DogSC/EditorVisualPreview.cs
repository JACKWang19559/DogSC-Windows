using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace DogSC;

public sealed partial class EditorView
{
    private readonly Grid _visualLayer = new()
    {
        Background = Brush(0), Visibility = Visibility.Collapsed, IsHitTestVisible = false
    };
    private readonly Image _visualImage = new() { Stretch = Stretch.Fill };
    private readonly TextBlock _visualError = Label("", 14, Muted);
    private XamlRoot? _visualRoot;
    private WriteableBitmap? _visualBitmap;
    private PreviewRenderer? _renderer;
    private PreviewFrame? _requested;
    private long _visualSeek;
    private bool _protectPreview;

    private void SetUpVisualPreview()
    {
        _visualLayer.Children.Add(_visualImage);
        _visualError.HorizontalAlignment = HorizontalAlignment.Center;
        _visualError.VerticalAlignment = VerticalAlignment.Center;
        _visualError.TextWrapping = TextWrapping.Wrap;
        _visualLayer.Children.Add(_visualError);
        _outputFrame.Children.Add(_visualLayer);
        _outputFrame.Loaded += (_, _) =>
        {
            if (_disposed) return;
            _visualRoot = _outputFrame.XamlRoot;
            _visualRoot.Changed += VisualHostChanged;
            RenderViewport();
        };
        _outputFrame.Unloaded += (_, _) =>
        {
            DetachVisualHost();
            StopVisualPreview();
        };
    }

    private void DetachVisualHost()
    {
        if (_visualRoot != null) _visualRoot.Changed -= VisualHostChanged;
        _visualRoot = null;
    }

    private void VisualHostChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (!sender.IsHostVisible) StopVisualPreview();
        else if (!_disposed && _renderer == null) RenderViewport();
    }

    private void StopVisualPreview()
    {
        if (_disposed) DetachVisualHost();
        _renderer?.Dispose();
        _renderer = null;
        _requested = null;
        ClearVisualFrame();
    }

    private void ClearVisualFrame()
    {
        _visualImage.Source = _visualBitmap = null;
        _visualError.Text = "";
    }

    private void UpdateVisualPreview(Viewport view, bool aiming)
    {
        var clip = _project.Clips[_runningClip];
        var source = _project.Sources[clip.SourceIndex];
        if (_draftVisuals != null) source = source with { Visuals = _draftVisuals };
        // A native surface may retain the last frame even after its player has been
        // replaced. After a protected clip, composite subsequent plain clips too.
        _protectPreview |= !source.Visuals.Masks.IsDefaultOrEmpty;
        var style = _captionPreview ?? _project.CaptionStyle;
        var titles = PreviewTitles();
        var subtitled = style.Visible && _project.Captions.Count > 0;
        if (aiming || (!_protectPreview && !source.Visuals.HasEffects && !subtitled && titles.Count==0 && _project.Canvas==ExportCanvas.Source))
        {
            if (_visualLayer.Visibility == Visibility.Visible)
            {
                StopVisualPreview();
                _visualLayer.Visibility = Visibility.Collapsed;
                _screen.Visibility = Visibility.Visible;
            }
            return;
        }

        // Never fall back to the underlying media player on a seek, failure, or
        // mask transition. Only explicit source-coordinate editing reveals it.
        _visualLayer.Visibility = Visibility.Visible;
        _screen.Visibility = Visibility.Collapsed;
        if (!_initialized || _visualRoot is not { IsHostVisible: true }) return;

        var time = _project.SourceTimeAt(_time);
        if (!clip.IsFreeze) time = Math.Min(time, Math.Max(clip.Start, clip.End - .000001));
        var rate = _playing && !clip.IsFreeze ? clip.Speed : 0;
        var frame = new PreviewFrame(source, time, view, rate, _visualSeek,
            subtitled ? _project.CaptionAt(_time) : null, style, titles, _time);
        if (_requested is { } last)
        {
            if (!frame.SameProtection(last)) ClearVisualFrame();
            else if (frame.SameImage(last)) return;
        }
        _requested = frame;
        if (_renderer == null)
        {
            var (width, height) = FitPreview(CanvasSize.Width, CanvasSize.Height, _sharp ? 1600 : 960, _sharp ? 900 : 540);
            _renderer = new PreviewRenderer(_ffmpegPath, width, height, PresentVisualFrame);
        }
        _renderer.Request(frame);
    }

    private void PresentVisualFrame(PreviewFrame frame, byte[]? pixels, int width, int height)
    {
        if (_disposed || _requested is not { } latest || !frame.CanDisplayFor(latest)) return;
        if (pixels == null)
        {
            ClearVisualFrame();
            _visualError.Text = "画面预览失败，请检查素材或重新定位播放头。";
            _requested = null;
            return;
        }
        var bitmap = _visualBitmap ?? new WriteableBitmap(width, height);
        using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels);
        bitmap.Invalidate();
        if (_visualBitmap == null) _visualImage.Source = _visualBitmap = bitmap;
        _visualError.Text = "";
    }

    private static (int Width, int Height) FitPreview(int width, int height, int maxWidth, int maxHeight)
    {
        var fit = Math.Min(1, Math.Min(maxWidth / (double)width, maxHeight / (double)height));
        return (Math.Max(2, (int)Math.Round(width * fit / 2) * 2),
                Math.Max(2, (int)Math.Round(height * fit / 2) * 2));
    }

    private static int PreviewIndex(double time, double duration) =>
        Math.Clamp((int)Math.Floor(time * 30 + 1e-8), 0, Math.Max(0, (int)Math.Ceiling(duration * 30 - 1e-8) - 1));

    private sealed record PreviewFrame(VideoSource Source, double Time, Viewport View, double Rate, long Seek,
        Caption? Cue, CaptionStyle Style, IReadOnlyList<TitleCue> Titles, double Timeline)
    {
        public int Index => PreviewIndex(Time, Source.Duration);
        public int OverlayIndex => Source.Visuals.ShowOverlay && Source.Overlay is { } overlay && overlay.IsActive(Time)
            ? overlay.Still ? 0 : PreviewIndex(Time - overlay.Offset, overlay.Duration)
            : -1;

        public bool SameProtection(PreviewFrame other)
        {
            if (Source.VideoFile != other.Source.VideoFile || Source.Visuals.Masks != other.Source.Visuals.Masks ||
                (OverlayIndex >= 0) != (other.OverlayIndex >= 0) ||
                Source.Overlay?.VideoFile != other.Source.Overlay?.VideoFile)
                return false;
            foreach (var mask in Source.Visuals.Masks)
                if (mask.IsActive(Time) != mask.IsActive(other.Time)) return false;
            return true;
        }

        public bool SameImage(PreviewFrame other) =>
            Cue == other.Cue && Style == other.Style && Titles.SequenceEqual(other.Titles) &&
            (Timeline == other.Timeline || (Titles.Count == 0 && (Cue == null || Style.Motion == 0))) &&
            Source == other.Source && Index == other.Index && OverlayIndex == other.OverlayIndex &&
            Rate == other.Rate && Seek == other.Seek && (Rate > 0 || View == other.View);

        // Never show a stale scrub, old slider setting, or the previous mask set.
        // During playback allow a recently decoded image to follow the native clock.
        public bool CanDisplayFor(PreviewFrame latest) => ReferenceEquals(this, latest) ||
            (Rate > 0 && Rate == latest.Rate && Seek == latest.Seek && Source == latest.Source &&
             Cue == latest.Cue && Style == latest.Style && Titles.SequenceEqual(latest.Titles) &&
             latest.Time >= Time && latest.Time - Time <= Rate * .5 && SameProtection(latest));
    }

    // One job owns the mutable compositor and the two raw image caches. While it
    // works, keep only the latest request. Present on the captured XAML context
    // before reusing the output buffer, so no BGRA arrays queue up on the UI.
    private sealed class PreviewRenderer : IDisposable
    {
        private readonly int _width, _height;
        private readonly Action<PreviewFrame, byte[]?, int, int> _present;
        private readonly CancellationTokenSource _lifetime = new();
        private readonly PreviewInput _main, _overlay;
        private readonly byte[] _pixels;
        private FrameCompositor? _compositor;
        private PreviewFrame? _pending, _working;
        private CancellationTokenSource? _read;
        private bool _closed;

        public PreviewRenderer(string ffmpeg, int width, int height, Action<PreviewFrame, byte[]?, int, int> present)
        {
            _width = width;
            _height = height;
            _present = present;
            _main = new PreviewInput(ffmpeg, _lifetime.Token);
            _overlay = new PreviewInput(ffmpeg, _lifetime.Token);
            _pixels = new byte[width * height * 4];
        }

        public void Request(PreviewFrame next)
        {
            _pending = next;
            if (_working is not { } current) _ = PumpAsync();
            else if (current.Source.VideoFile != next.Source.VideoFile || current.Index > next.Index ||
                     (next.Seek != current.Seek && next.Index - current.Index > 12) ||
                     current.Source.Overlay?.VideoFile != next.Source.Overlay?.VideoFile)
                _read?.Cancel();
        }

        private async Task PumpAsync()
        {
            try
            {
                while (!_closed && _pending is { } frame)
                {
                    _pending = null;
                    _working = frame;
                    using var read = new CancellationTokenSource();
                    _read = read;
                    try
                    {
                        await Task.Run(() => Render(frame, read.Token));
                        if (!_closed && !read.IsCancellationRequested) _present(frame, _pixels, _width, _height);
                    }
                    catch (Exception)
                    {
                        if (!_closed && !read.IsCancellationRequested) _present(frame, null, _width, _height);
                    }
                    finally { _read = null; }
                }
            }
            finally
            {
                _working = null;
                if (_closed) Release();
            }
        }

        private void Render(PreviewFrame frame, CancellationToken stop)
        {
            var source = frame.Source;
            var fast = frame.Rate > 2;
            var still = frame.Rate == 0 || frame.Rate >= 12;
            var (w, h) = FitPreview(source.Width, source.Height, fast ? 640 : 960, fast ? 360 : 540);
            var raw = _main.Read(source.VideoFile, frame.Index, w, h, still, stop);
            int ow = 0, oh = 0;
            byte[]? pip = null;
            if (frame.OverlayIndex >= 0 && source.Overlay is { } overlay)
            {
                (ow, oh) = FitPreview(overlay.Width, overlay.Height, 640, 360);
                pip = _overlay.Read(overlay.VideoFile, frame.OverlayIndex, ow, oh, still || overlay.Still, stop);
            }
            else _overlay.StopPipe();
            stop.ThrowIfCancellationRequested();
            _compositor ??= new FrameCompositor(_width, _height);
            _compositor.Render(source, frame.Time, frame.View, raw, w, h, pip, ow, oh, _pixels, frame.Cue, frame.Style, frame.Titles, frame.Timeline);
        }

        public void Dispose()
        {
            if (_closed) return;
            _closed = true;
            _pending = null;
            _lifetime.Cancel();
            _read?.Cancel();
            if (_working == null) Release();
        }

        private void Release()
        {
            _main.StopPipe();
            _overlay.StopPipe();
            _compositor?.Dispose();
            _lifetime.Dispose();
        }
    }

    // Normalize to the project's 30 Hz source clock before scaling. Seeking to
    // whole seconds and trimming in frames avoids fractional -ss rounding at cuts.
    private sealed class PreviewInput(string ffmpeg, CancellationToken lifetime)
    {
        private string? _file;
        private int _width, _height, _index = -1;
        private byte[] _buffer = [];
        private Process? _process;
        private CancellationTokenRegistration _onClose;

        public byte[] Read(string file, int index, int width, int height, bool single, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            if (_file != file || _width != width || _height != height)
            {
                StopPipe();
                _file = file;
                _width = width;
                _height = height;
                _index = -1;
                if (_buffer.Length != width * height * 4) _buffer = new byte[width * height * 4];
            }
            if (_index == index)
            {
                if (single) StopPipe();
                return _buffer;
            }

            try
            {
                if (_process == null || index < _index || index - _index > 18)
                {
                    StopPipe();
                    _process = Start(file, index, width, height, single);
                    _onClose = lifetime.Register(Kill, _process);
                    _index = index - 1;
                }
                using (stop.Register(Kill, _process))
                {
                    while (_index < index)
                    {
                        stop.ThrowIfCancellationRequested();
                        _process.StandardOutput.BaseStream.ReadExactly(_buffer);
                        _index++;
                    }
                }
                stop.ThrowIfCancellationRequested();
                if (single) StopPipe();
                return _buffer;
            }
            catch
            {
                _index = -1;
                StopPipe();
                throw;
            }
        }

        private Process Start(string file, int index, int width, int height, bool single)
        {
            var start = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
            };
            var seek = Math.Max(0, index / 30 - 1);
            var filter = "fps=30:start_time=0,tpad=stop_mode=clone:stop=2," +
                         $"trim=start_frame={index - 30 * seek},setpts=PTS-STARTPTS," +
                         $"scale={width}:{height}:flags=bilinear,format=bgra";
            string[] args = ["-nostdin", "-loglevel", "error", "-xerror", "-filter_threads", "1", "-threads", "2",
                "-protocol_whitelist", "file", "-ss", seek.ToString(CultureInfo.InvariantCulture),
                "-f", "mov", "-i", file, "-map", "0:v:0", "-an", "-sn", "-dn", "-vf", filter,
                "-fps_mode", "passthrough", "-threads", "1", "-c:v", "rawvideo", "-pix_fmt", "bgra", "-f", "rawvideo"];
            foreach (var arg in args) start.ArgumentList.Add(arg);
            if (single) { start.ArgumentList.Add("-frames:v"); start.ArgumentList.Add("1"); }
            start.ArgumentList.Add("pipe:1");
            return Process.Start(start) ?? throw new IOException("无法打开预览素材。");
        }

        private static void Kill(object? state)
        {
            try { ((Process)state!).Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        public void StopPipe()
        {
            if (_process == null) return;
            _onClose.Dispose();
            Kill(_process);
            _process.Dispose();
            _process = null;
        }
    }
}
