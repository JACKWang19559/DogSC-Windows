using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;

namespace DogSC;

// Keep the Latin face first: Inter has no Han glyphs, MiSans includes Latin.
internal static class AppFonts
{
    public const string Regular = "ms-appx:///Fonts/Inter-Regular.ttf#Inter, ms-appx:///Fonts/MiSans-Regular.otf#MiSans, Microsoft YaHei UI, Segoe UI Emoji";
    public const string Strong = "ms-appx:///Fonts/Inter-SemiBold.ttf#Inter, ms-appx:///Fonts/MiSans-Semibold.otf#MiSans, Microsoft YaHei UI, Segoe UI Emoji";
    public static readonly FontFamily Text = new(Regular);
    public static readonly FontFamily Emphasis = new(Strong);
    public static FontFamily For(bool strong) => strong ? Emphasis : Text;
    public static double Size(double value) => value <= 16 ? value + 2 : value;

    // The area selector draws dimensions using GDI, which cannot resolve XAML URIs.
    [DllImport("gdi32", CharSet = CharSet.Unicode)]
    private static extern int AddFontResourceEx(string file, uint flags, nint reserved);
    public static readonly Lazy<string> Dimensions = new(() =>
        AddFontResourceEx(Path.Combine(AppContext.BaseDirectory, "Fonts", "Inter-SemiBold.ttf"), 0x10, 0) > 0
            ? "Inter SemiBold" : "Segoe UI");
}
