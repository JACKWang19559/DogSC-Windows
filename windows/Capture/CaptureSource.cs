using System.Runtime.InteropServices;
using ScreenRecorderLib;

namespace DogSC.Capture;

public enum CaptureKind { Screen, Window, Region }

/// <summary>Desktop coordinates are physical pixels. A region belongs to one monitor.</summary>
public sealed record CaptureRequest(
    CaptureKind Kind, nint Window, nint Monitor, int X, int Y, int Width, int Height,
    bool SystemAudio, bool Microphone, string FilePath, string FFmpegPath);

internal static class CaptureSource
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor, WorkArea;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out Rect rect, int size);

    public static (int X, int Y, int Width, int Height) WindowBounds(nint hwnd)
    {
        // DWMWA_EXTENDED_FRAME_BOUNDS omits the invisible resize handles
        // present in GetWindowRect, and is already in physical pixels.
        if (hwnd == 0 || !IsWindowVisible(hwnd) || IsIconic(hwnd) ||
            DwmGetWindowAttribute(hwnd, 9, out var r, Marshal.SizeOf<Rect>()) != 0)
            return default;
        return (r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    public static (int X, int Y, int Width, int Height) Configure(CaptureRequest request, RecorderOptions options)
    {
        RecordingSourceBase source;
        (int X, int Y, int Width, int Height) bounds;
        if (request.Kind == CaptureKind.Window)
        {
            bounds = WindowBounds(request.Window);
            if (bounds.Width < 2 || bounds.Height < 2)
                throw new InvalidOperationException("请先还原要录制的窗口，再重新选择。");
            source = new WindowRecordingSource(request.Window) { IsCursorCaptureEnabled = false };
        }
        else if (request.Kind is CaptureKind.Screen or CaptureKind.Region)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (request.Monitor == 0 || !GetMonitorInfoW(request.Monitor, ref info))
                throw new InvalidOperationException("找不到所选显示器，请重新选择。");
            var m = info.Monitor;
            source = new DisplayRecordingSource(info.Device)
            {
                RecorderApi = RecorderApi.WindowsGraphicsCapture,
                IsCursorCaptureEnabled = false
            };
            bounds = (m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top);
            if (request.Kind == CaptureKind.Region)
            {
                if (request.X < m.Left || request.Y < m.Top ||
                    (long)request.X + request.Width > m.Right || (long)request.Y + request.Height > m.Bottom ||
                    request.Width < 2 || request.Height < 2)
                    throw new ArgumentException("请在同一台显示器内框选一个有效区域。");
                bounds = (request.X, request.Y, request.Width & ~1, request.Height & ~1);
                // The recorder crops the selected monitor, not the whole virtual desktop.
                options.OutputOptions.SourceRect = new ScreenRect(
                    bounds.X - m.Left, bounds.Y - m.Top, bounds.Width, bounds.Height);
            }
        }
        else throw new ArgumentOutOfRangeException(nameof(request.Kind));

        options.SourceOptions.RecordingSources.Add(source);
        // With a single source, ScreenRecorderLib applies OutputFrameSize before
        // SourceRect. Keep the complete monitor at native resolution until cropped.
        if (request.Kind != CaptureKind.Region)
            options.OutputOptions.OutputFrameSize = new ScreenSize(bounds.Width & ~1, bounds.Height & ~1);
        options.OutputOptions.Stretch = StretchMode.Fill;
        return bounds;
    }
}
