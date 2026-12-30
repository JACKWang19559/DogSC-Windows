using SkiaSharp;

namespace DogSC.Core;

/// <summary>One renderer for preview and export. Input/output buffers are packed BGRA, top row first.</summary>
public sealed partial class FrameCompositor : IDisposable
{
    private readonly int _width, _height;
    private CaptionPainter? _subtitles;
    private readonly SKPaint _paint = new() { IsAntialias = true };
    private static readonly SKSamplingOptions Smooth = new(SKFilterMode.Linear, SKMipmapMode.None);
    private static readonly SKColor White = new(255, 255, 255);
    private static readonly SKColor Dark = new(16, 20, 30);

    public FrameCompositor(int width, int height)
    {
        _width = width;
        _height = height;
    }

    private static SKImageInfo Info(byte[] buffer, int w, int h)
    {
        if (w <= 0 || h <= 0 || checked(w * h * 4) > buffer.Length)
            throw new ArgumentException("画面像素缓冲区尺寸不正确。");
        return new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
    }

    public unsafe void Render(VideoSource source, double sourceTime, Viewport viewport, byte[] input,
        int inputWidth, int inputHeight, byte[]? overlay, int overlayWidth, int overlayHeight, byte[] output,
        Caption? caption = null, CaptionStyle? captionStyle = null,
        IReadOnlyList<TitleCue>? titles = null, double timelineTime = 0)
    {
        var style = source.Visuals;
        var inputInfo = Info(input, inputWidth, inputHeight);
        var outputInfo = Info(output, _width, _height);
        fixed (byte* main = input, pip = overlay, destination = output)
        {
            using var surface = SKSurface.Create(outputInfo, (nint)destination);
            using var image = SKImage.FromPixels(inputInfo, (nint)main);
            var canvas = surface.Canvas;
            Background(canvas, style, sourceTime);
            canvas.Save();
            var chrome = style.WindowFrame ? Math.Min(source.Width, source.Height) * .052f : 0;
            var fit = Math.Min(_width / (float)source.Width, _height / (source.Height + chrome));
            fit *= 1 - 2 * (float)style.Padding;
            var w = source.Width * fit;
            var h = source.Height * fit;
            var bar = chrome * fit;
            canvas.Translate(_width / 2f, _height / 2f);
            var normal = ProjectScreen(canvas, w, h + bar, style, sourceTime);
            canvas.Translate(-w / 2, -(h + bar) / 2);
            var radius = (float)style.Radius * Math.Min(w, h);
            using var frame = new SKRoundRect(SKRect.Create(w, h + bar), radius);
            if (style.Shadow) Shadow(canvas, frame, Math.Min(w, h) * .032f);
            canvas.ClipRoundRect(frame, SKClipOperation.Intersect, radius > 0);
            // Mask in the raw image before interpolation, perspective, zoom or cursor overlays.
            // An opaque fill must never be smoothed together with hidden pixels at a moved edge.
            using var redacted = Redact(image, style, sourceTime);
            var screen = redacted ?? image;
            DrawScreen(canvas, screen, style, viewport, w, h, bar);
            if (style.DepthOfField > 0 && (normal.X != 0 || normal.Y != 0))
                DrawDepth(canvas, screen, style, viewport, w, h, bar, normal);
            canvas.ClipRect(SKRect.Create(0, bar, w, h));
            canvas.Translate((float)-viewport.OffsetX * w, bar - (float)viewport.OffsetY * h);
            canvas.Scale((float)viewport.Scale * w / source.Width, (float)viewport.Scale * h / source.Height);
            DrawPointer(canvas, source, sourceTime);
            canvas.Restore();
            if (overlay != null && style.ShowOverlay && source.Overlay is { } media && media.IsActive(sourceTime))
            {
                using var camera = SKImage.FromPixels(Info(overlay, overlayWidth, overlayHeight), (nint)pip);
                DrawOverlay(canvas, camera, media, style);
            }
            if (titles is { Count: > 0 }) TitlePainter.Draw(canvas, _width, _height, titles, timelineTime);
            if (caption != null && captionStyle is not { Visible: false })
                (_subtitles ??= new CaptionPainter(_width, _height)).Draw(canvas, caption, captionStyle ?? new(), timelineTime);
            canvas.Flush();
        }
    }

    private void Background(SKCanvas canvas, VisualSettings style, double time)
    {
        var backdrop = style.Background;
        if (backdrop == Backdrop.Black) { canvas.Clear(SKColors.Black); return; }
        if (backdrop == Backdrop.Fluid) { DrawFluid(canvas, time); return; }
        if (backdrop >= Backdrop.DarkGrid) { DrawPattern(canvas, backdrop, style.PatternScale); return; }
        var (a, b, c) = backdrop switch
        {
            Backdrop.Ocean => (0xff153269u, 0xff306fcau, 0xff51d5c4u),
            Backdrop.Aurora => (0xff231547u, 0xff7952c7u, 0xffe5a2ceu),
            Backdrop.Sunset => (0xff61244cu, 0xffdb596bu, 0xffffbb77u),
            Backdrop.Paper => (0xfff1f1e9u, 0xffd9e7f2u, 0xffb8cbe2u),
            _ => (0xff101625u, 0xff303e59u, 0xff12192cu)
        };
        using var gradient = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(_width, _height),
            [new SKColor(a), new SKColor(b), new SKColor(c)], [0f, .52f, 1f], SKShaderTileMode.Clamp);
        // The output buffer is reused. Never blend a new background with an earlier
        // frame, including after a translucent shadow, click ring, or picture border.
        using var fill = new SKPaint { Shader = gradient, BlendMode = SKBlendMode.Src };
        canvas.DrawPaint(fill);
    }

    // Rotate a planar screen in 3D about its centre, then project it through a pinhole camera.
    // The homogeneous denominator is the distance to the plane at each point.
    private static SKPoint ProjectScreen(SKCanvas canvas, float w, float h, VisualSettings style, double t)
    {
        if (style.Tilt == 0 && style.Pitch == 0 && !style.Motion) return default;
        double phase = t * Math.PI / 5;
        var yaw = (style.Tilt + (style.Motion ? 9 * Math.Sin(phase) : 0)) * Math.PI / 180;
        var pitch = (style.Pitch + (style.Motion ? 4 * Math.Cos(phase) : 0)) * Math.PI / 180;
        var (sy, cy) = Math.SinCos(yaw);
        var (sx, cx) = Math.SinCos(pitch);
        double d = 1.75 * Math.Max(w, h);
        double px = sy / d, py = -cy * sx / d;
        double fit = 1;
        for (var i = 0; i < 4; i++)
        {
            double x = ((i & 1) == 0 ? -w : w) / 2, y = ((i & 2) == 0 ? -h : h) / 2;
            var z = 1 + px * x + py * y;
            fit = Math.Max(fit, Math.Max(Math.Abs(cy * x + sy * sx * y) * 2 / w, Math.Abs(cx * y) * 2 / h) / z);
        }
        var size = (style.Motion ? .965 - .035 * Math.Cos(phase) : 1) / fit;
        var projection = new SKMatrix((float)(cy * size), (float)(sy * sx * size), 0,
            0, (float)(cx * size), 0, (float)px, (float)py, 1);
        canvas.Concat(in projection);
        return new SKPoint((float)sy, (float)(-cy * sx));
    }

    private void Shadow(SKCanvas canvas, SKRoundRect frame, float sigma)
    {
        using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Max(.1f, sigma));
        canvas.Save();
        canvas.Translate(0, sigma * .6f);
        _paint.Color = new SKColor(0, 0, 0, 145);
        _paint.MaskFilter = blur;
        canvas.DrawRoundRect(frame, _paint);
        _paint.MaskFilter = null;
        canvas.Restore();
    }

    private static SKImage? Redact(SKImage input, VisualSettings style, double time)
    {
        if (style.Masks.IsDefaultOrEmpty || !style.Masks.Any(m => m.IsActive(time))) return null;
        int w = input.Width, h = input.Height;
        using var buffer = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
        var canvas = buffer.Canvas;
        canvas.DrawImage(input, 0, 0);
        using var paint = new SKPaint { Color = Dark };
        // Weak treatments go first so a solid mask can never be undone by an overlap.
        foreach (var m in style.Masks.OrderByDescending(m => m.Style))
        {
            if (!m.IsActive(time)) continue;
            var area = new SKRect(Math.Max(0, (float)Math.Floor(w * m.Left) - 1),
                                  Math.Max(0, (float)Math.Floor(h * m.Top) - 1),
                                  Math.Min(w, (float)Math.Ceiling(w * (m.Left + m.Width)) + 1),
                                  Math.Min(h, (float)Math.Ceiling(h * (m.Top + m.Height)) + 1));
            if (m.Style == MaskStyle.Solid) { canvas.DrawRect(area, paint); continue; }
            float block = Math.Max(4, Math.Min(w, h) * .026f);
            int cols = Math.Max(1, (int)(area.Width / block)), rows = Math.Max(1, (int)(area.Height / block));
            using var small = SKSurface.Create(new SKImageInfo(cols, rows, SKColorType.Bgra8888, SKAlphaType.Opaque));
            small.Canvas.DrawImage(input, area, SKRect.Create(cols, rows), Smooth);
            using var tiles = small.Snapshot();
            if (m.Style == MaskStyle.Pixelate)
                canvas.DrawImage(tiles, area, new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None));
            else
            {
                canvas.DrawRect(area, paint);
                using var blur = SKImageFilter.CreateBlur(block * .45f, block * .45f, SKShaderTileMode.Clamp);
                using var soft = new SKPaint { ImageFilter = blur };
                canvas.Save();
                canvas.ClipRect(area);
                canvas.DrawImage(tiles, area, Smooth, soft);
                canvas.Restore();
            }
        }
        return buffer.Snapshot();
    }

    private void DrawPointer(SKCanvas canvas, VideoSource source, double time)
    {
        var style = source.Visuals;
        var points = source.Samples;
        if (points.IsDefaultOrEmpty || (!style.ClickPulse && style.Cursor == CursorStyle.Off)) return;
        int lo = 0, hi = points.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (points[mid].Time <= time + 1e-8) lo = mid + 1;
            else hi = mid;
        }
        var size = Math.Min(source.Width, source.Height) * (float)style.CursorScale / 27;
        if (style.ClickPulse)
        {
            for (int i = lo - 1; i >= 0 && time - points[i].Time < .55; i--)
            {
                var click = points[i];
                if (!click.Click || !click.Visible) continue;
                var age = (float)Math.Clamp((time - click.Time) / .55, 0, 1);
                _paint.Style = SKPaintStyle.Stroke;
                _paint.StrokeWidth = size * .13f;
                _paint.Color = new SKColor(255, 178, 62, (byte)(255 * (1 - age)));
                canvas.DrawCircle((float)click.X * source.Width, (float)click.Y * source.Height,
                    size * (.45f + 1.4f * age), _paint);
                _paint.Style = SKPaintStyle.Fill;
            }
        }
        if (lo == 0 || !points[lo - 1].Visible || style.Cursor == CursorStyle.Off) return;
        var sample = points[lo - 1];
        double x = sample.X, y = sample.Y;
        if (lo < points.Length && points[lo].Visible && points[lo].Time - sample.Time is > 0 and < .15)
        {
            var next = points[lo];
            var f = (time - sample.Time) / (next.Time - sample.Time);
            x += (next.X - x) * f;
            y += (next.Y - y) * f;
        }
        float cx = (float)x * source.Width, cy = (float)y * source.Height;
        if (style.Cursor >= CursorStyle.PaperPlane)
        {
            DrawIllustration(canvas, style.Cursor, cx, cy, size);
            return;
        }
        if (style.Cursor == CursorStyle.Spotlight)
        {
            using var cutout = new SKPath { FillType = SKPathFillType.EvenOdd };
            cutout.AddRect(SKRect.Create(source.Width, source.Height));
            cutout.AddCircle(cx, cy, size * 2.6f);
            _paint.Color = new SKColor(0, 0, 10, 125);
            canvas.DrawPath(cutout, _paint);
        }
        if (style.Cursor is CursorStyle.Halo or CursorStyle.HaloOnly)
        {
            _paint.Color = new SKColor(255, 212, 53, 137);
            canvas.DrawCircle(cx, cy, size * .85f, _paint);
            if (style.Cursor == CursorStyle.HaloOnly) return;
        }
        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.Scale(size / 24);
        using var arrow = new SKPath();
        arrow.MoveTo(0, 0);
        arrow.LineTo(18, 13);
        arrow.LineTo(10.5f, 14);
        arrow.LineTo(15, 22);
        arrow.LineTo(10.5f, 24);
        arrow.LineTo(6.5f, 16);
        arrow.LineTo(1, 21);
        arrow.Close();
        _paint.Style = SKPaintStyle.Stroke;
        _paint.StrokeJoin = SKStrokeJoin.Round;
        _paint.StrokeWidth = 2.8f;
        _paint.Color = Dark;
        canvas.DrawPath(arrow, _paint);
        _paint.Style = SKPaintStyle.Fill;
        _paint.Color = White;
        canvas.DrawPath(arrow, _paint);
        canvas.Restore();
    }

    private void DrawOverlay(SKCanvas canvas, SKImage image, OverlayMedia media, VisualSettings style)
    {
        var (x, y, width, height, edge) = style.OverlayBounds(media, _width, _height);
        var frame = SKRect.Create(x, y, width, height);
        var radius = style.Shape switch
        {
            OverlayShape.Circle => width / 2,
            OverlayShape.Rounded => Math.Min(width, height) * .12f,
            _ => 0
        };
        using var rounded = new SKRoundRect(frame, radius);
        Shadow(canvas, rounded, edge * .4f);
        canvas.Save();
        canvas.ClipRoundRect(rounded, SKClipOperation.Intersect, true);
        if (style.Mirror) { canvas.Translate(2 * frame.MidX, 0); canvas.Scale(-1, 1); }
        float cover = Math.Max(width / image.Width, height / image.Height);
        float sw = image.Width * cover, sh = image.Height * cover;
        canvas.DrawImage(image, SKRect.Create(frame.MidX - sw / 2, frame.MidY - sh / 2, sw, sh), Smooth);
        canvas.Restore();
        _paint.Color = new SKColor(255, 255, 255, 220);
        _paint.StrokeWidth = Math.Max(1, edge * .075f);
        _paint.Style = SKPaintStyle.Stroke;
        canvas.DrawRoundRect(rounded, _paint);
        _paint.Style = SKPaintStyle.Fill;
    }

    public void Dispose()
    {
        _pattern?.Dispose();
        _fluid?.Dispose();
        _windowFont?.Dispose();
        _depthSource?.Dispose();
        _depthLayer?.Dispose();
        _illustration?.Dispose();
        _pointerShadow?.Dispose();
        _subtitles?.Dispose();
        _paint.Dispose();
    }
}
