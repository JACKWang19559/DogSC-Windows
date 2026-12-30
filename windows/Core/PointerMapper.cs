namespace DogSC.Core;

/// <summary>Both the Win32 mouse hook and the capture bounds use physical desktop pixels.</summary>
public static class PointerMapper
{
    public static PointerSample? Map(double time, int mouseX, int mouseY, bool click,
        (int X, int Y, int Width, int Height) frame, bool overToolbar, bool targetVisible)
    {
        if (overToolbar || !targetVisible || frame.Width <= 0 || frame.Height <= 0) return null;
        long x = (long)mouseX - frame.X;
        long y = (long)mouseY - frame.Y;
        if (x < 0 || y < 0 || x >= frame.Width || y >= frame.Height) return null;
        return new PointerSample(Math.Max(0, time), x / (double)frame.Width, y / (double)frame.Height, click);
    }
}
