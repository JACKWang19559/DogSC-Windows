using SkiaSharp;

namespace DogSC.Core;

public sealed partial class FrameCompositor
{
    private SKPicture? _illustration;
    private SKPaint? _pointerShadow;
    private CursorStyle _illustratedStyle;
    private SKPoint _hotspot;

    private void DrawIllustration(SKCanvas canvas, CursorStyle style, float x, float y, float size)
    {
        if (_illustration == null || _illustratedStyle != style)
        {
            _illustration?.Dispose();
            _illustration = MakeCursor(style, out _hotspot);
            _illustratedStyle = style;
        }
        using var restore = new SKAutoCanvasRestore(canvas, true);
        canvas.Translate(x, y);
        canvas.Scale(size / 94f);
        canvas.Translate(-_hotspot.X, -_hotspot.Y);
        if (_pointerShadow == null)
        {
            using var shadow = SKImageFilter.CreateDropShadow(0, 3, 4, 4, new SKColor(0x46000000));
            _pointerShadow = new SKPaint { ImageFilter = shadow };
        }
        canvas.DrawPicture(_illustration, _pointerShadow);
    }

    // Same 112-point drawing grid, silhouettes and hotspots as CursorIllustrations.swift
    // and RoundedPointerOutline in CursorAssetLibrary.swift. Cache paths, not pointer positions.
    private static SKPicture MakeCursor(CursorStyle style, out SKPoint hotspot)
    {
        using var recorder = new SKPictureRecorder();
        var canvas = recorder.BeginRecording(new SKRect(-12, -12, 124, 124));
        using var paint = new SKPaint { IsAntialias = true, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        const uint milk = 0xffffff, navy = 0x142444;
        void Shape(string data, uint? fill, uint? outline = null, float stroke = 0)
        {
            using var path = SKPath.ParseSvgPathData(data);
            if (fill.HasValue)
            {
                path.Close();
                paint.Style = SKPaintStyle.Fill;
                paint.Color = new SKColor(0xff000000 | fill.Value);
                canvas.DrawPath(path, paint);
            }
            if (outline.HasValue)
            {
                paint.Style = SKPaintStyle.Stroke;
                paint.Color = new SKColor(0xff000000 | outline.Value);
                paint.StrokeWidth = stroke;
                canvas.DrawPath(path, paint);
            }
        }
        void Oval(float x, float y, float rx, float ry, uint fill, uint? edge = null)
        {
            paint.Style = SKPaintStyle.Fill;
            paint.Color = new SKColor(0xff000000 | fill);
            canvas.DrawOval(x, y, rx, ry, paint);
            if (!edge.HasValue) return;
            paint.Style = SKPaintStyle.Stroke;
            paint.Color = new SKColor(0xff000000 | edge.Value);
            paint.StrokeWidth = 4;
            canvas.DrawOval(x, y, rx, ry, paint);
        }
        switch (style)
        {
            case CursorStyle.RoundedArrow or CursorStyle.RoundedArrowWhite:
                hotspot = new SKPoint(24, 16);
                canvas.Translate(hotspot);
                canvas.RotateDegrees(-34);
                const string arrow = "M-5 3 Q0 -4 5 3 L29 56 Q35 70 22 66 L6 58 Q0 55 -6 58 L-22 66 Q-35 70 -29 56 Z";
                var white = style == CursorStyle.RoundedArrowWhite;
                Shape(arrow, null, white ? 0x0b1424u : milk, 7);
                Shape(arrow, white ? milk : 0x0b1424u);
                break;
            case CursorStyle.PaperPlane:
                hotspot = new SKPoint(17, 17);
                Shape("M16 20 Q13 13 21 16 L94 44 Q100 48 92 51 L59 59 49 91 Q45 99 41 90", 0x3273ff, milk, 7);
                Shape("M17 17 L92 47 55 53", 0x76d7ff);
                Shape("M55 53 L45 92 59 59 92 48", 0x1741b1);
                Shape("M22 21 L55 53", null, milk, 3);
                break;
            case CursorStyle.Puppy:
                hotspot = new SKPoint(22, 15);
                Shape("M45 38 Q75 17 74 29 L73 54", 0x72b4ff, navy, 4);
                Shape("M23 48 Q14 10 24 15 Q46 22 52 33 Q72 33 78 51 Q98 53 94 61 Q89 78 68 78 " +
                      "Q59 94 35 94 Q10 90 15 80 Q24 69 23 48", milk, navy, 4.5f);
                Shape("M17 82 Q46 85 68 72 Q56 95 31 91 Q20 89 17 82", 0x287df4);
                Shape("M27 26 Q38 31 41 37 L30 43", 0xa1d5ff);
                Oval(62, 51, 5, 5, navy);
                Oval(89, 59, 6, 5, navy);
                Oval(49, 61, 7, 4, 0xffc2b4);
                break;
            case CursorStyle.Glove:
                hotspot = new SKPoint(33, 14);
                Shape("M41 82 Q16 60 22 53 Q26 47 39 55 L26 25 Q22 13 33 13 Q38 13 42 23 L50 41 " +
                      "Q53 29 65 37 Q73 30 80 42 Q89 38 93 56 Q96 71 81 85 L49 89", milk, navy, 4.5f);
                Shape("M50 40 L54 49 M65 37 L68 46 M80 42 L81 47", null, navy, 3.5f);
                Shape("M44 80 L82 76 Q88 76 88 88 Q88 93 80 93 L46 96 Q39 96 39 86 Q39 81 44 80", 0x4368eb, navy, 4);
                Oval(77, 85, 3, 3, milk);
                break;
            case CursorStyle.Rabbit:
                hotspot = new SKPoint(27, 14);
                Shape("M32 47 Q11 15 27 14 Q39 12 49 43 Q53 5 70 17 Q79 24 67 45 Q97 53 91 76 " +
                      "Q86 96 54 95 Q17 97 15 74 Q12 56 32 47", 0xfffaf2, navy, 4);
                Shape("M28 26 L35 38 M64 26 L60 38", null, 0xffadc3, 6);
                Oval(37, 65, 4.4f, 5.5f, navy);
                Oval(68, 65, 4.4f, 5.5f, navy);
                Oval(27, 75, 7, 4, 0xffb3bf);
                Oval(79, 75, 7, 4, 0xffb3bf);
                Oval(52, 69, 4, 3, 0xf0648d);
                Shape("M45 75 Q48 79 52 73 Q56 79 60 75", null, navy, 3);
                break;
            case CursorStyle.Lantern:
                hotspot = new SKPoint(23, 16);
                canvas.Translate(hotspot);
                canvas.RotateRadians(-.65f);
                const uint gold = 0xffcf55;
                Shape("M0 1 L0 87", null, milk, 10);
                Shape("M0 1 L0 87", null, 0xb81625, 6);
                Shape("M-13 11 L13 11 13 71 -13 71", gold, 0xb32827, 3);
                Oval(0, 41, 36, 27, 0xd61d29, milk);
                Oval(0, 41, 25, 27, 0xf03d36, gold);
                Oval(0, 41, 11, 26, 0xf03d36);
                Shape("M0 24 L5 36 17 41 5 46 0 58 -5 46 -17 41 -5 36", gold);
                Oval(0, 79, 6, 6, gold);
                Oval(0, 1, 5, 5, 0xbc1e29);
                break;
            case CursorStyle.Fir:
                hotspot = new SKPoint(47, 14);
                canvas.Translate(hotspot);
                canvas.RotateRadians(-.19f);
                Shape("M0 2 L26 34 15 34 33 55 22 55 39 74 8 74 8 83 -8 83 -8 74 -39 74 -22 55 -33 55 -15 34 -26 34",
                    0x086854, milk, 5);
                Shape("M0 4 L26 34 14 34 29 52 0 57 -28 51 -14 34 -26 34", 0x18a67a);
                Shape("M0 3 L24 33 0 37 -24 33", 0x65d6a6);
                Shape("M0 -5 L5 4 15 6 8 13 9 23 0 18 -9 23 -8 13 -15 6 -5 4", 0xffd24c, milk, 2);
                Oval(-11, 42, 5, 5, milk);
                Oval(10, 54, 6, 6, 0xff554e);
                Oval(-14, 66, 5, 5, gold);
                break;
            case CursorStyle.Pencil:
                hotspot = new SKPoint(15, 15);
                Shape("M15 15 L43 22 94 73 Q94 81 80 93 Q74 96 69 91 L22 43", 0xffce4a, navy, 4);
                Shape("M15 15 L43 22 22 43", 0xffe5b9, navy, 3);
                Shape("M14 14 L29 17 18 29", navy);
                Shape("M44 32 L75 63", null, 0xfff4ad, 6);
                Shape("M56 78 L78 56 93 71 Q97 76 86 87 Q76 98 70 92", 0xff887b, navy, 3);
                Shape("M54 76 L76 54 83 61 61 83", milk, navy, 3);
                break;
            case CursorStyle.Pixel:
                hotspot = new SKPoint(20, 14);
                paint.StrokeJoin = SKStrokeJoin.Miter;
                Shape("M20 14 L32 14 32 24 44 24 44 34 56 34 56 44 68 44 68 54 80 54 80 64 60 64 60 76 " +
                      "70 76 70 94 50 94 50 83 42 83 42 69 33 69 33 80 20 80", 0xd3c7ff, navy, 5);
                Shape("M25 53 L74 57 74 61 57 61 57 79 67 79 67 91 53 91 53 80 45 80 45 66 30 66 30 77 25 77", 0x8554f7);
                Shape("M24 18 L29 18 29 28 39 28 39 34 24 34", milk);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(style));
        }
        return recorder.EndRecording();
    }
}
