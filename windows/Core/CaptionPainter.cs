using System.Globalization;
using SkiaSharp;

namespace DogSC.Core;

/// <summary>Layout is cached for one cue. Draw after the zoom, privacy masks and picture-in-picture.</summary>
internal sealed class CaptionPainter(int width, int height) : IDisposable
{
    private readonly SKPaint _paint = new() { IsAntialias = true, StrokeJoin = SKStrokeJoin.Round };
    private readonly List<(string Text, bool Translated)> _lines = [];
    private Caption? _cue;
    private CaptionStyle? _style;
    private SKFont? _main, _translation;
    private float _blockWidth, _blockHeight;

    private void Wrap(string value, SKFont font, bool translated)
    {
        var max = width * .88f;
        foreach (var raw in value.Replace('\t', ' ').Split('\n'))
        {
            var text = raw.Trim();
            if (text.Length == 0) continue;
            var starts = StringInfo.ParseCombiningCharacters(text).Append(text.Length).ToArray();
            for (var i = 0; i < starts.Length - 1;)
            {
                int left = i + 1, right = starts.Length - 1;
                while (left < right)
                {
                    int mid = (left + right + 1) / 2;
                    if (font.Width(text[starts[i]..starts[mid]]) <= max) left = mid;
                    else right = mid - 1;
                }
                if (left < starts.Length - 1)
                {
                    for (int j = left; j > i + (left - i) / 2; j--)
                        if (char.IsWhiteSpace(text[starts[j]])) { left = j; break; }
                }
                var line = text[starts[i]..starts[left]].Trim();
                if (line.Length > 0)
                {
                    _lines.Add((line, translated));
                    _blockWidth = Math.Max(_blockWidth, font.Width(line));
                    _blockHeight += font.Size * 1.38f;
                }
                i = left;
                while (i < starts.Length - 1 && char.IsWhiteSpace(text[starts[i]])) i++;
            }
        }
    }

    private void Layout(Caption cue, CaptionStyle style)
    {
        var face = style.Bold ? StudioFonts.Bold : StudioFonts.Normal;
        _main ??= new SKFont(face);
        _translation ??= new SKFont(face);
        _main.Typeface = _translation.Typeface = face;
        _translation.Subpixel = style.SoftPanel;
        float size = height * style.Size / 100f;
        do
        {
            _lines.Clear();
            _blockHeight = _blockWidth = 0;
            _main.Size = size;
            _translation.Size = size * (style.SoftPanel ? .75f : .8f);
            Wrap(cue.Text, _main, false);
            if (style.Bilingual) Wrap(cue.Translation, _translation, true);
            if (_blockHeight + size <= height * .94f || size < 2) break;
            size *= .8f;
        } while (true);
        _cue = cue;
        _style = style;
    }

    public void Draw(SKCanvas canvas, Caption cue, CaptionStyle style, double timelineTime)
    {
        double progress = style.Progress(cue, timelineTime);
        if (style.Motion == 4 && progress < 1)
            cue = cue with
            {
                Text = CaptionStyle.Reveal(cue.Text, progress),
                Translation = CaptionStyle.Reveal(cue.Translation, progress)
            };
        if (_cue != cue || _style != style) Layout(cue, style);
        if (_lines.Count == 0) return;
        float size = _main!.Size, cx = width / 2f, pad = size * (style.SoftPanel ? .3f : .26f);
        float y = Math.Max(pad, height * (1 - style.Bottom / 100f) - _blockHeight - pad);
        var opacity = style.Motion is 1 or 2 or 3 ? progress : 1;
        if (opacity <= 0) return;
        byte Alpha(int alpha) => (byte)Math.Round(alpha * opacity);
        using var restore = new SKAutoCanvasRestore(canvas, opacity < 1 && style.Motion is 2 or 3);
        if (opacity < 1 && style.Motion == 2)
            canvas.Translate(0, size * .55f * (float)(1 - progress));
        if (opacity < 1 && style.Motion == 3)
        {
            var t = (float)progress - 1;
            var scale = 1 + t * t * (2.4f * t + 1.4f);
            canvas.Scale(scale, scale, cx, y + _blockHeight / 2);
        }
        if (style.Box)
        {
            _paint.Style = SKPaintStyle.Fill;
            _paint.Color = style.SoftPanel ? new SKColor(18, 18, 19, Alpha(style.PanelAlpha)) :
                new SKColor(8, 12, 20, Alpha(style.PanelAlpha));
            var half = Math.Min(cx, _blockWidth / 2 + size * (style.SoftPanel ? .66f : .55f));
            float radius = style.SoftPanel ? size * .36f : pad;
            canvas.DrawRoundRect(new SKRect(cx - half, y - pad, cx + half, y + _blockHeight + pad), radius, radius, _paint);
        }
        foreach (var (text, translated) in _lines)
        {
            var font = translated ? _translation! : _main;
            var baseline = y + font.Size * .69f - (font.Metrics.Ascent + font.Metrics.Descent) / 2;
            if (!style.Box)
            {
                _paint.Style = SKPaintStyle.Stroke;
                _paint.StrokeWidth = font.Size * .14f;
                _paint.Color = new SKColor(0, 0, 0, Alpha(235));
                font.Render(canvas, text, cx, baseline, _paint, true);
            }
            _paint.Style = SKPaintStyle.Fill;
            _paint.Color = translated && !style.SoftPanel ? new SKColor(166, 249, 232, Alpha(255)) :
                new SKColor(0xff000000u | style.TextColor).WithAlpha(Alpha(255));
            font.Render(canvas, text, cx, baseline, _paint, true);
            y += font.Size * 1.38f;
        }
    }

    public void Dispose()
    {
        _main?.Dispose();
        _translation?.Dispose();
        _paint.Dispose();
    }
}
