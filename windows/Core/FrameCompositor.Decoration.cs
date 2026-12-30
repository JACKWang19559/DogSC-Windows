using SkiaSharp;

namespace DogSC.Core;

public sealed partial class FrameCompositor
{
    private SKShader? _pattern;
    private (Backdrop Style, int Size) _tile;
    private SKSurface? _fluid, _depthSource, _depthLayer;
    private (int Width, int Height) _depthSize;
    private SKFont? _windowFont;

    // Match the palettes and short-edge sizing in SharedFrameBackgroundRenderer.swift.
    // A tiny repeating tile also keeps the cost independent of the number of grid cells.
    private void DrawPattern(SKCanvas canvas, Backdrop style, double scale)
    {
        var (bg, fg, fraction) = style switch
        {
            Backdrop.DarkGrid => (0xff0f0f0fu, 0xff3d3d3du, .0425),
            Backdrop.LightGrid => (0xfff7f7f7u, 0xffcacacau, .04),
            Backdrop.DarkDots => (0xff111111u, 0xe5c2ad8au, .032),
            Backdrop.LightDots => (0xfff9f9f9u, 0xbf949494u, .03),
            _ => (0xff131313u, 0xff4f4a42u, .05)
        };
        var size = Math.Max(5, (int)Math.Round(Math.Min(_width, _height) * fraction * scale));
        if (_pattern == null || _tile != (style, size))
        {
            var s = style == Backdrop.Isometric ? size * 2 : size;
            using var bitmap = new SKBitmap(s, s, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var tile = new SKCanvas(bitmap);
            tile.Clear(new SKColor(bg));
            using var ink = new SKPaint { Color = new SKColor(fg), IsAntialias = true, StrokeWidth = Math.Max(.65f, s / 38f) };
            if (style is Backdrop.DarkDots or Backdrop.LightDots)
                tile.DrawCircle(s / 2f, s / 2f, Math.Max(.8f, s * .07f), ink);
            else if (style == Backdrop.Isometric)
            {
                for (int i = -1; i < 2; i++)
                {
                    tile.DrawLine(i * s, 0, (i + 1) * s, s, ink);
                    tile.DrawLine(i * s, s, (i + 1) * s, 0, ink);
                }
            }
            else
            {
                var middle = s / 2 + .5f;
                tile.DrawLine(0, middle, s, middle, ink);
                tile.DrawLine(middle, 0, middle, s, ink);
            }
            tile.Flush();
            _pattern?.Dispose();
            _pattern = SKShader.CreateBitmap(bitmap, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat);
            _tile = (style, size);
        }
        using var fill = new SKPaint { Shader = _pattern, BlendMode = SKBlendMode.Src };
        canvas.DrawPaint(fill);
    }

    // A low-frequency animated gradient needs only a small texture, even at 4K.
    private void DrawFluid(SKCanvas canvas, double time)
    {
        var ratio = Math.Min(1, 480f / Math.Max(_width, _height));
        int w = Math.Max(1, (int)(_width * ratio)), h = Math.Max(1, (int)(_height * ratio));
        _fluid ??= SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
        var field = _fluid.Canvas;
        field.Clear(new SKColor(0xff050c20));
        void Glow(double x, double y, float radius, uint color)
        {
            var center = new SKPoint((float)x * w, (float)y * h);
            var light = new SKColor(color);
            using var shader = SKShader.CreateRadialGradient(center, Math.Max(w, h) * radius,
                [light, light.WithAlpha(140), light.WithAlpha(0)], [0, .45f, 1], SKShaderTileMode.Clamp);
            using var fill = new SKPaint { Shader = shader };
            field.DrawPaint(fill);
        }
        var t = time * .46;
        Glow(.25 + .23 * Math.Sin(t), .23 + .23 * Math.Cos(t * 1.43), .38f, 0xff40c6ce);
        Glow(.86 + .09 * Math.Cos(t), .42 + .32 * Math.Sin(t), .36f, 0xff325ef5);
        Glow(.55 + .25 * Math.Cos(t * 1.1), .97 + .1 * Math.Sin(t), .29f, 0xb15c31b8);
        using var wallpaper = _fluid.Snapshot();
        canvas.DrawImage(wallpaper, SKRect.Create(_width, _height), Smooth);
    }

    private void DrawScreen(SKCanvas canvas, SKImage image, VisualSettings style, Viewport view,
        float w, float h, float bar)
    {
        using var restore = new SKAutoCanvasRestore(canvas, true);
        if (bar > 0)
        {
            using var gradient = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, bar),
                [new SKColor(0xfffcfbfe), new SKColor(0xffe4e3e9)], SKShaderTileMode.Clamp);
            using var paint = new SKPaint { Shader = gradient, IsAntialias = true };
            canvas.DrawRect(0, 0, w, bar, paint);
            paint.Shader = null;
            // Keep the traffic lights clear of the corner arc at large radius settings.
            var radius = (float)style.Radius * Math.Min(w, h);
            var inset = Math.Max(0, radius - bar * .34f);
            var left = Math.Max(bar * .58f, radius - MathF.Sqrt(radius * radius - inset * inset) + bar * .23f);
            for (var i = 0; i < 3; i++)
            {
                paint.Color = new SKColor(i switch { 0 => 0xffff5f57u, 1 => 0xffffbd2eu, _ => 0xff28c840u });
                canvas.DrawCircle(left + bar * .44f * i, bar * .5f, bar * .151f, paint);
            }
            var titleWidth = Math.Min(w * .66f, w - 2 * (left + bar * 1.4f));
            if (style.WindowTitle.Length > 0 && titleWidth > 0)
            {
                _windowFont ??= new SKFont(StudioFonts.Normal);
                _windowFont.Size = bar * .39f;
                var width = _windowFont.Width(style.WindowTitle);
                if (width > titleWidth) _windowFont.Size *= titleWidth / width;
                paint.Color = new SKColor(0xff444550);
                var baseline = bar * .5f - (_windowFont.Metrics.Ascent + _windowFont.Metrics.Descent) * .5f;
                _windowFont.Render(canvas, style.WindowTitle, w / 2, baseline, paint, true);
            }
            canvas.ClipRect(SKRect.Create(0, bar, w, h));
        }
        canvas.DrawImage(image, SKRect.Create((float)-view.OffsetX * w, bar - (float)view.OffsetY * h,
            (float)view.Scale * w, (float)view.Scale * h), Smooth);
    }

    private void DrawDepth(SKCanvas canvas, SKImage image, VisualSettings style, Viewport view,
        float w, float h, float bar, SKPoint normal)
    {
        var length = MathF.Sqrt(normal.X * normal.X + normal.Y * normal.Y);
        var strength = (float)style.DepthOfField * Math.Min(1, length * 3);
        if (strength < .005f) return;
        // Blur only the already-redacted screen. The foreground remains full resolution;
        // a bounded, reusable texture supplies the softer, receding edge of the plane.
        var scale = Math.Min(1, 640 / Math.Max(w, h + bar));
        int sw = Math.Max(1, (int)Math.Ceiling(w * scale)), sh = Math.Max(1, (int)Math.Ceiling((h + bar) * scale));
        if (_depthSource == null || _depthLayer == null || _depthSize != (sw, sh))
        {
            _depthSource?.Dispose();
            _depthLayer?.Dispose();
            _depthSource = SKSurface.Create(new SKImageInfo(sw, sh, SKColorType.Bgra8888, SKAlphaType.Opaque));
            _depthLayer = SKSurface.Create(new SKImageInfo(sw, sh, SKColorType.Bgra8888, SKAlphaType.Premul));
            _depthSize = (sw, sh);
        }
        var src = _depthSource.Canvas;
        src.Clear(SKColors.Black);
        src.Save();
        src.Scale(sw / w, sh / (h + bar));
        DrawScreen(src, image, style, view, w, h, bar);
        src.Restore();
        using var front = _depthSource.Snapshot();
        var layer = _depthLayer.Canvas;
        var sigma = Math.Max(.25f, .022f * Math.Min(sw, sh) * strength);
        using var blur = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { ImageFilter = blur, BlendMode = SKBlendMode.Src };
        layer.DrawImage(front, 0, 0, paint);
        var extent = (Math.Abs(normal.X) * sw + Math.Abs(normal.Y) * sh) * .5f / (length * length);
        var offset = new SKPoint(normal.X * extent, normal.Y * extent);
        var center = new SKPoint(sw / 2f, sh / 2f);
        var opacity = Math.Min(1, strength * 3);
        using var ramp = SKShader.CreateLinearGradient(center - offset, center + offset,
            [SKColors.Transparent, White.WithAlpha((byte)(opacity * 45)), White.WithAlpha((byte)(opacity * 200)),
             White.WithAlpha((byte)(opacity * 255))], [.32f, .51f, .75f, .92f], SKShaderTileMode.Clamp);
        using var mask = new SKPaint { Shader = ramp, BlendMode = SKBlendMode.DstIn };
        layer.DrawPaint(mask);
        using var result = _depthLayer.Snapshot();
        canvas.DrawImage(result, SKRect.Create(w, h + bar), Smooth);
    }
}
