using System.Diagnostics;
using DogSC.Capture;

// Only capture our own animated test window. Recording the desktop or any
// microphone/system audio would make the test unsuitable for unattended use.
internal sealed class TestWindow : Form
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 25 };
    private int _step;

    public TestWindow()
    {
        Text = "DogSC · 录制测试";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(640, 360);
        DoubleBuffered = true;
        _timer.Tick += (_, _) => { ++_step; Invalidate(); };
        _timer.Start();
    }

    protected override void OnPaint(PaintEventArgs args)
    {
        args.Graphics.Clear(Color.Navy);
        args.Graphics.FillRectangle(Brushes.Coral, 0, 0, Width / 2, Height);
        args.Graphics.FillEllipse(Brushes.White, _step * 4 % (Width - 40), 180, 40, 40);
        args.Graphics.DrawString("DogSC  •  Windows  •  " + _step, SystemFonts.CaptionFont!, Brushes.White, 30, 30);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--clock", ..])
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.Run(new ClockTest(args));
            return Environment.ExitCode;
        }
        if (args is ["--audio", string ffmpeg]) return TestAudio(ffmpeg).GetAwaiter().GetResult();
        if (args is ["--container", string executable, string video])
        {
            string copy = Path.Combine(AppContext.BaseDirectory, $"测试-{Guid.NewGuid():N}.mp4");
            File.Copy(video, copy);
            RecordingContainer.FinalizeAsync(copy, executable).GetAwaiter().GetResult();
            Console.WriteLine(copy);
            return 0;
        }
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        using var window = new TestWindow();
        var result = 1;
        window.Shown += async (_, _) =>
        {
            try
            {
                await Task.Delay(400);
                if (args is ["--crop",string ffmpegPath])
                {
                    await CropTest.Verify(window.Handle,ffmpegPath);
                    await CropTest.Verify(window.Handle,ffmpegPath,131);
                }
                else await Record(window.Handle);
                result = 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); }
            finally { window.Close(); }
        };
        Application.Run(window);
        return result;
    }

    private static async Task<int> TestAudio(string ffmpeg)
    {
        var file = Path.Combine(AppContext.BaseDirectory, $"音轨-{Guid.NewGuid():N}.mp4");
        var tracks = new AudioSidecars(file, ffmpeg);
        var system = new byte[19200];
        var mic = new byte[19200];
        for (int i = 0; i < 4800; i++)
        {
            var tone = (short)(Math.Sin(2 * Math.PI * 440 * i / 48000) * 10000);
            var other = (short)(Math.Sin(2 * Math.PI * 880 * i / 48000) * 10000);
            for (int channel = 0; channel < 2; channel++)
            {
                BitConverter.TryWriteBytes(system.AsSpan(i * 4 + channel * 2), tone);
                BitConverter.TryWriteBytes(mic.AsSpan(i * 4 + channel * 2), other);
            }
        }
        for (int i = 0; i < 10; ++i) tracks.Offer(system, mic);
        await tracks.FinishAsync(true);
        foreach (string suffix in new[] { "system.m4a", "mic.m4a" })
        {
            var output = Path.ChangeExtension(file, suffix);
            if (!File.Exists(output) || new FileInfo(output).Length == 0) return 1;
            Console.WriteLine(output);
        }
        return 0;
    }

    private static async Task Record(nint hwnd)
    {
        var file = Path.Combine(AppContext.BaseDirectory, $"测试-{Guid.NewGuid():N}.mp4");
        await using var recorder = new RecorderSession();
        recorder.Failed += message => Console.Error.WriteLine(message);
        var timer = Stopwatch.StartNew();
        await recorder.StartAsync(new CaptureRequest(CaptureKind.Window, hwnd, 0, 0, 0, 0, 0, false, false, file, ""));
        Console.WriteLine($"Started in {timer.ElapsedMilliseconds} ms, bounds {recorder.Bounds}");
        await Task.Delay(1300);
        recorder.Pause();
        double paused = recorder.Elapsed;
        await Task.Delay(700);
        if (recorder.Elapsed != paused) throw new InvalidOperationException("Pause changed the clock.");
        recorder.Resume();
        await Task.Delay(1700);
        await Task.WhenAll(recorder.StopAsync(), recorder.StopAsync());
        Console.WriteLine($"Recorded {recorder.Elapsed:F3} seconds, {new FileInfo(file).Length} bytes");
        Console.WriteLine(file);
    }
}
