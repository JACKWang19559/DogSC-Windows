using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using DogSC.Capture;

// A private GDI window is the only source. Never substitute a desktop capture, camera or audio device.
internal sealed class RateTest : Form
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 12 };
    private readonly Stopwatch _elapsed = new();
    private readonly Size _requested;
    protected override bool ShowWithoutActivation => true;
    [DllImport("user32")] private static extern bool SetWindowPos(nint window,nint after,int x,int y,int w,int h,uint flags);

    public RateTest(int width, int height)
    {
        Text = "DogSC · 帧率验证";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        // Force a redirected backing bitmap. Otherwise GDI paints only the
        // small part of the test window intersecting the physical monitor.
        Opacity = .996;
        _requested = new Size(width, height);
        Bounds = new Rectangle(-160, -160, 192, 192);
        _timer.Tick += (_, _) => Invalidate();
        _timer.Start();
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == 0x24 && m.LParam != 0)
        {
            // WinForms normally caps the test surface at the current desktop's bounds.
            Marshal.WriteInt32(m.LParam, 32, 8192);
            Marshal.WriteInt32(m.LParam, 36, 8192);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        int tick = (int)_elapsed.ElapsedMilliseconds;
        e.Graphics.Clear(Color.FromArgb(12, 25, 44));
        e.Graphics.FillRectangle(Brushes.Aquamarine, tick % (Width - 100), Height / 2, 100, 120);
        for (var i = 0; i < 16; i++)
            if ((tick & (1 << i)) != 0) e.Graphics.FillRectangle(Brushes.White, i * 32, 100, 25, 25);
    }

    public async Task RunAsync(string directory, int fps, string ffmpeg, string ffprobe)
    {
        var (w,h) = (_requested.Width,_requested.Height);
        if (!SetWindowPos(Handle,0,32-w,32-h,w,h,0x14) || Size != _requested)
            throw new InvalidOperationException($"Requested {_requested}, got {Size}.");
        var file = Path.Combine(directory, $"test-{Width}x{Height}-{fps}-{Guid.NewGuid():N}.mp4");
        await Task.Delay(350);
        await using var recorder = new RecorderSession();
        await recorder.StartAsync(new CaptureRequest(CaptureKind.Window, Handle, 0, 0, 0, Width, Height,
            false, false, file, ffmpeg), fps);
        // RecorderSession signals its first frame after the encoder has warmed
        // up. Mark only the time the user actually sees on the live clock.
        _elapsed.Start();
        await Task.Delay(1500);
        recorder.Pause();
        _elapsed.Stop();
        await Task.Delay(500);
        recorder.Resume();
        _elapsed.Start();
        await Task.Delay(1500);
        _elapsed.Stop();
        await recorder.StopAsync();
        _timer.Stop();
        var info = new ProcessStartInfo(ffprobe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            ArgumentList = { "-v","error","-count_frames","-show_entries",
                "stream=codec_name,width,height,avg_frame_rate,duration,nb_read_frames","-of","json",file }
        };
        using var probe = Process.Start(info)!;
        var result = await probe.StandardOutput.ReadToEndAsync();
        await probe.WaitForExitAsync();
        using var json = JsonDocument.Parse(result);
        var streams = json.RootElement.GetProperty("streams");
        var v = streams[0];
        var duration = double.Parse(v.GetProperty("duration").GetString()!, CultureInfo.InvariantCulture);
        var frames = int.Parse(v.GetProperty("nb_read_frames").GetString()!, CultureInfo.InvariantCulture);
        Console.WriteLine($"{file} wall={recorder.Elapsed:F3}s video={duration:F3}s decoded={frames} avg={frames/duration:F2}");
        // The 4K60 hardware path produces variable-rate samples. Check actual
        // changes against the source clock below rather than requiring repeats.
        bool variable = fps == 60 && (long)Width * Height > 2560 * 1600;
        if (streams.GetArrayLength() != 1 || v.GetProperty("codec_name").GetString() != "h264" ||
            v.GetProperty("width").GetInt32() != Width || v.GetProperty("height").GetInt32() != Height ||
            Math.Abs(duration - recorder.Elapsed) > .25 || frames / duration > fps + .8 ||
            !variable && frames / duration < fps - .8)
            throw new InvalidDataException(result);

        var decode = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            ArgumentList = { "-nostdin", "-loglevel", "error", "-i", file, "-vf", "crop=512:2:0:112",
                "-fps_mode", "passthrough", "-pix_fmt", "gray", "-f", "rawvideo", "-" }
        };
        using var reader = Process.Start(decode)!;
        using var strip = new MemoryStream();
        await reader.StandardOutput.BaseStream.CopyToAsync(strip);
        await reader.WaitForExitAsync();
        if (reader.ExitCode != 0 || strip.Length != frames * 1024) throw new InvalidDataException("Clock decode failed");
        var pixels = strip.GetBuffer();
        int Clock(int frame)
        {
            int ms = 0;
            for (int bit = 0; bit < 16; bit++)
                if (pixels[frame * 1024 + bit * 32 + 10] > 150) ms |= 1 << bit;
            return ms;
        }
        int changes = Enumerable.Range(1, frames - 1).Count(i => Clock(i) != Clock(i - 1));
        double visible = (Clock(frames - 1) - Clock(0)) / 1000d;
        Console.WriteLine($"Visible clock {visible:F3}s, changed on {changes} frames.");
        if (changes < 20 || Math.Abs(visible - duration) > .35)
            throw new InvalidDataException("Missing or stalled synthetic clock");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}
