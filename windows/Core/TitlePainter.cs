using SkiaSharp;

namespace DogSC.Core;

/// <summary>Timeline graphics stay in the output canvas, outside the screen camera transform.</summary>
public static class TitlePainter
{
    private static readonly SKTypeface Normal = StudioFonts.Normal;
    private static readonly SKTypeface Bold = StudioFonts.Bold;
    private static readonly SKTypeface[] Alternatives =
        new[] { "SimHei", "SimSun", "Consolas" }.SelectMany(name => new[] {
            SKTypeface.FromFamilyName(name, SKFontStyle.Normal) ?? Normal,
            SKTypeface.FromFamilyName(name, SKFontStyle.Bold) ?? Bold
        }).ToArray();

    private static SKTypeface Face(TitleCue cue)
    {
        if (cue.Typeface == TitleFont.System || (cue.Typeface == TitleFont.Mono && cue.Text.Any(c => c > 127)))
            return cue.Bold ? Bold : Normal;
        return Alternatives[((int)cue.Typeface - 1) * 2 + (cue.Bold ? 1 : 0)];
    }

    public static void Draw(SKCanvas canvas, int width, int height, IReadOnlyList<TitleCue> titles, double timelineTime)
    {
        foreach (var title in titles)
        {
            if (title.Hidden || !title.IsActive(timelineTime) || title.Opacity <= 0) continue;
            DrawOne(canvas, width, height, title, timelineTime);
        }
    }

    public static SKRect Bounds(TitleCue cue, int width, int height, double time) =>
        DrawOne(null, width, height, cue, time);

    private static SKRect DrawOne(SKCanvas? canvas, int width, int height, TitleCue cue, double time)
    {
        // Keep a visible first frame, including when the editor seeks to the exact in-point.
        var duration = cue.End - cue.Start;
        var entry = Math.Min(1, (time - cue.Start + 1d / 30) / Math.Min(.32, duration * .35));
        var exit = Math.Min(1, (cue.End - time) / Math.Min(.18, duration * .3));
        var opacity = cue.Opacity * (cue.Motion == TitleMotion.None ? 1 : Math.Min(Math.Sqrt(entry), exit));
        var q = 1 - entry;
        float zoom = cue.Motion == TitleMotion.Pop ? (float)(1 + .44 * q * q - .68 * q * q * q) : 1;
        float dy = cue.Motion == TitleMotion.Rise ? (float)(42 * (q * q + 1 - exit)) : 0;

        using var paint = new SKPaint { IsAntialias = true, StrokeJoin = SKStrokeJoin.Round };
        var step = cue.Kind == TitleKind.Step;
        var heading = cue.Kind == TitleKind.Heading;
        var keys = cue.Kind == TitleKind.Keys;
        using var title = new SKFont(Face(cue), heading ? 57 : keys ? 32 : 30);
        using var detail = new SKFont(Normal, heading ? 24 : 17);
        bool subtitle = cue.Subtitle.Length > 0 && !keys;
        var keyNames = keys ? cue.Text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : [];
        if (keys && keyNames.Length == 0) keyNames = [cue.Text];
        else if (keys && cue.Text.TrimEnd().EndsWith("++")) keyNames = [..keyNames, "+"];
        var content = Math.Max(title.Width(cue.Text), subtitle ? detail.Width(cue.Subtitle) : 0);
        var w = keys ? keyNames.Sum(k => title.Width(k) + 44) + (keyNames.Length - 1) * 10 :
            content + (step ? 115 : 48);
        var h = heading ? (subtitle ? 124 : 94) : keys ? 76 : subtitle || step ? 96 : 70;
        var scale = Math.Min((float)cue.Scale * height / 720, Math.Min((width - 2f) * .96f / w, height * .93f / h));
        if (scale <= 0) return SKRect.Empty;
        var x = Math.Clamp((float)cue.X * width, scale * w / 2, width - scale * w / 2);
        var y = Math.Clamp((float)cue.Y * height, scale * h / 2, height - scale * h / 2);
        var halfW = w * scale * zoom / 2;
        var halfH = h * scale * zoom / 2;
        var bounds = SKRect.Create(x - halfW, y + dy * scale - halfH, halfW * 2, halfH * 2);
        if (canvas == null) return bounds;
        using var restore = new SKAutoCanvasRestore(canvas, true);
        canvas.Translate(x, y + dy * scale);
        canvas.Scale(scale * zoom);
        canvas.Translate(-w / 2, -h / 2f);
        var textColor = new SKColor(0xff000000u | cue.Color);
        var fill = new SKColor(0xff000000u | cue.Fill);
        SKColor Surface(SKColor color) => color.WithAlpha((byte)Math.Round(color.Alpha * cue.BackgroundOpacity));

        void Box(float left, float top, float wide, float tall, float radius, SKColor color)
        {
            paint.Color = color;
            canvas.DrawRoundRect(SKRect.Create(left, top, wide, tall), radius, radius, paint);
        }

        void Text(string text, float left, float center, SKFont font, SKColor color, bool centered = false)
        {
            paint.Color = color;
            var baseline = center - (font.Metrics.Ascent + font.Metrics.Descent) / 2;
            font.Render(canvas, text, left, baseline, paint, centered);
        }

        using var alpha = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(255 * opacity)) };
        canvas.SaveLayer(SKRect.Create(-8, -8, w + 16, h + 24), alpha);
        if (keys)
        {
            float left = 0;
            foreach (var key in keyNames)
            {
                var wide = title.Width(key) + 44;
                Box(left, 3, wide, 73, 15, Surface(new SKColor(0xff99a9c6)));
                Box(left, 0, wide, 69, 15, Surface(fill));
                Text(key, left + wide / 2, 34, title, textColor, true);
                left += wide + 10;
            }
        }
        else
        {
            if (!heading)
            {
                Box(0, 5, w, h, 17, Surface(new SKColor(0x3c071829)));
                Box(0, 0, w, h, 17, Surface(fill));
            }
            if (step)
            {
                Box(16, 18, 60, 60, 13, new SKColor(0xff285ac7));
                using var numeral = new SKFont(Bold, cue.Number > 99 ? 24 : 28);
                Text($"{cue.Number:00}", 46, 48, numeral, SKColors.White, true);
            }
            var left = step ? 92 : 24;
            var line = h / 2f - (subtitle ? (heading ? 18 : 12) : 0);
            if (heading)
            {
                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = 6;
                Text(cue.Text, left, line, title, new SKColor(0x70041224));
                paint.Style = SKPaintStyle.Fill;
            }
            Text(cue.Text, left, line, title, textColor);
            if (subtitle) Text(cue.Subtitle, left, h - (heading ? 28 : 26), detail, textColor.WithAlpha(208));
        }
        canvas.Restore();
        return bounds;
    }
}
