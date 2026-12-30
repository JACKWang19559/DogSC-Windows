using SkiaSharp;

namespace DogSC.Core;

/// <summary>Use the same files for previews, measuring, and encoded frames. The faces live for the process lifetime.</summary>
internal static class StudioFonts
{
    private static SKTypeface Load(string name, string fallback, SKFontStyle style)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fonts", name);
        return (File.Exists(path) ? SKTypeface.FromFile(path) : null)
            ?? SKTypeface.FromFamilyName(fallback, style) ?? SKTypeface.Default;
    }

    public static readonly SKTypeface Normal = Load("MiSans-Regular.otf", "Microsoft YaHei UI", SKFontStyle.Normal);
    public static readonly SKTypeface Bold = Load("MiSans-Semibold.otf", "Microsoft YaHei UI", SKFontStyle.Bold);
    private static readonly SKTypeface Latin = Load("Inter-Regular.ttf", "Segoe UI", SKFontStyle.Normal);
    private static readonly SKTypeface LatinBold = Load("Inter-SemiBold.ttf", "Segoe UI", SKFontStyle.Bold);

    public static float Width(this SKFont font, string text) => Layout(font, text, null, 0, 0, null);

    public static void Render(this SKFont font, SKCanvas canvas, string text, float x, float y, SKPaint paint,
        bool centered = false) => Layout(font, text, canvas, centered ? x - font.Width(text) / 2 : x, y, paint);

    // Explicit creative typefaces (serif, black, mono) are intentionally left alone.
    private static float Layout(SKFont font, string text, SKCanvas? canvas, float x, float y, SKPaint? paint)
    {
        var face = font.Typeface;
        bool mix = face == Normal || face == Bold;
        float width = 0;
        try
        {
            int start = 0;
            while (start < text.Length)
            {
                bool latin = char.IsAscii(text[start]);
                int end = start + 1;
                while (end < text.Length && (!mix || char.IsAscii(text[end]) == latin)) end++;
                if (mix) font.Typeface = latin ? (face == Bold ? LatinBold : Latin) : face;
                var part = start == 0 && end == text.Length ? text : text[start..end];
                canvas?.DrawText(part, x + width, y, SKTextAlign.Left, font, paint!);
                width += font.MeasureText(part);
                start = end;
            }
            return width;
        }
        finally { if (mix) font.Typeface = face; }
    }
}
