using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using DogSC.Capture;

internal sealed class ClockTest : Form
{
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint zOrder, int x, int y, int w, int h, uint flags);
    private readonly Stopwatch _time = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 25 };
    private readonly Font _font = new("Consolas", 80, FontStyle.Bold);
    protected override bool ShowWithoutActivation => true;

    public ClockTest(string[] args)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        ClientSize = new Size(1920, 1080);
        // Stop invalidating completely. Repainting identical pixels would
        // still submit new surfaces and defeat the idle-window test.
        bool idle = args.Contains("--idle");
        _timer.Tick += (_, _) =>
        {
            if (!idle || _time.Elapsed.TotalSeconds is < 10 or >= 210) Invalidate();
        };
        Shown += async (_, _) =>
        {
            SetWindowPos(Handle, 1, 0, 0, 1920, 1080, 0x0010);
            _timer.Start();
            try
            {
                var folder = Path.GetFullPath(args[1]);
                Directory.CreateDirectory(folder);
                int seconds = int.Parse(args[2]);
                int stallMs = int.Parse(args[3]);
                using var frames = new StreamWriter(Path.Combine(folder, "frames.csv")) { AutoFlush = true };
                await using var session = new RecorderSession
                {
                    FrameObserver = (index, elapsed) =>
                    {
                        frames.WriteLine(FormattableString.Invariant($"{index},{elapsed:F6}"));
                        // Model a slow encoder every 3 seconds without loading other apps.
                        if (index > 0 && index % 90 == 0 && stallMs > 0) Thread.Sleep(stallMs);
                    }
                };
                string? failure = null;
                session.Failed += e => Interlocked.Exchange(ref failure, e);
                await session.StartAsync(new CaptureRequest(CaptureKind.Window, Handle, 0, 0, 0, 0, 0,
                    false, false, Path.Combine(folder, "video.mp4"), ""));
                _time.Start();
                while (session.Elapsed < seconds && Volatile.Read(ref failure) == null) await Task.Delay(20);
                _time.Stop();
                await session.StopAsync();
                Console.WriteLine($"Wall {_time.Elapsed.TotalSeconds:F3}, session {session.Elapsed:F3}, failure {failure}");
            }
            catch (Exception e) { Console.Error.WriteLine(e); Environment.ExitCode = 1; }
            finally { _timer.Stop(); Close(); }
        };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        int ms = (int)_time.ElapsedMilliseconds;
        e.Graphics.Clear(Color.FromArgb(24, 31, 49));
        e.Graphics.DrawString((ms / 1000.0).ToString("F3", CultureInfo.InvariantCulture),
            _font, Brushes.White, 90, 100);
        // Read back the actual clock from the encoded pixels without OCR.
        for (int bit = 0; bit < 24; ++bit)
            e.Graphics.FillRectangle((ms & (1 << bit)) != 0 ? Brushes.White : Brushes.Black, bit * 80, 400, 80, 100);
        e.Graphics.FillRectangle(Brushes.Coral, (ms / 3) % 1880, 850, 40, 50);
    }
}
