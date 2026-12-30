using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace DogSC.Core;

public enum Backdrop { Black, Ocean, Aurora, Sunset, Paper, Ink, DarkGrid, LightGrid, DarkDots, Fluid, LightDots, Isometric }
public enum CursorStyle
{
    Off, Arrow, Halo, Spotlight, HaloOnly, PaperPlane, RoundedArrow, Puppy, RoundedArrowWhite,
    Glove, Rabbit, Lantern, Fir, Pencil, Pixel
}
public enum OverlayShape { Rounded, Circle, Rectangle }
public enum MaskStyle { Solid, Pixelate, Blur }

/// <summary>Geometry is relative to the original uncropped screen. Times are on its clock.</summary>
public sealed record PrivacyMask(double Left, double Top, double Width, double Height,
    double Start, double End, MaskStyle Style = MaskStyle.Solid)
{
    public bool IsActive(double sourceTime) => sourceTime >= Start && sourceTime < End;
}

public sealed record OverlayMedia(string VideoFile, double Duration, int Width, int Height,
    double Offset = 0, bool Still = false)
{
    public bool IsActive(double sourceTime) => Still || sourceTime >= Offset && sourceTime - Offset < Duration;
}

/// <summary>One immutable style per recording. Splits, cuts and freezes keep their attachment to that recording.</summary>
public sealed record VisualSettings
{
    public Backdrop Background { get; init; }
    public double PatternScale { get; init; } = 1;
    public double Padding { get; init; }
    public double Radius { get; init; }
    public bool Shadow { get; init; }
    public bool WindowFrame { get; init; }
    public string WindowTitle { get; init; } = "";
    public double DepthOfField { get; init; }
    public double Tilt { get; init; }
    public double Pitch { get; init; }
    public bool Motion { get; init; }
    public CursorStyle Cursor { get; init; }
    public double CursorScale { get; init; } = 1;
    public bool ClickPulse { get; init; }
    public bool ShowOverlay { get; init; }
    public double OverlayX { get; init; } = 1;
    public double OverlayY { get; init; } = 1;
    public double OverlayScale { get; init; } = .25;
    public OverlayShape Shape { get; init; }
    public bool Mirror { get; init; }
    public ImmutableArray<PrivacyMask> Masks { get; init; } = [];

    [JsonIgnore]
    public bool HasEffects => Background != Backdrop.Black || Padding != 0 || Radius != 0 ||
        Shadow || WindowFrame || Tilt != 0 || Pitch != 0 || Motion || Cursor != CursorStyle.Off ||
        ClickPulse || ShowOverlay || !Masks.IsDefaultOrEmpty;

    // Shared by drawing and drag hit-testing. X/Y are fractions of the space
    // left over after fitting the PiP within the canvas's safe margins.
    public (float X, float Y, float Width, float Height, float Margin) OverlayBounds(
        OverlayMedia media, float canvasWidth, float canvasHeight)
    {
        float edge = Math.Min(canvasWidth, canvasHeight) * .035f;
        float width = canvasWidth * (float)OverlayScale;
        float height = Shape == OverlayShape.Circle ? width : width * media.Height / media.Width;
        var scale = Math.Min(1, .8f * canvasHeight / height);
        width *= scale;
        height *= scale;
        return (edge + (canvasWidth - width - 2 * edge) * (float)OverlayX,
                edge + (canvasHeight - height - 2 * edge) * (float)OverlayY, width, height, edge);
    }

    internal void Validate(double duration, bool hasOverlay)
    {
        if (!Enum.IsDefined(Background) || !Enum.IsDefined(Cursor) || !Enum.IsDefined(Shape) ||
            PatternScale is not (>= .5 and <= 3) || DepthOfField is not (>= 0 and <= 1) ||
            WindowTitle == null || WindowTitle.Length > 120 || WindowTitle.Any(char.IsControl) ||
            Padding is not (>= 0 and <= .35) || Radius is not (>= 0 and <= .5) ||
            Tilt is not (>= -45 and <= 45) || Pitch is not (>= -45 and <= 45) ||
            CursorScale is not (>= .5 and <= 4) || OverlayScale is not (>= .08 and <= .8) ||
            OverlayX is not (>= 0 and <= 1) || OverlayY is not (>= 0 and <= 1) ||
            (ShowOverlay && !hasOverlay) || Masks.IsDefault)
            throw new InvalidDataException("工程中的画面设置无效。");
        foreach (var m in Masks)
            if (m == null || !Enum.IsDefined(m.Style) ||
                !(m.Left >= 0 && m.Top >= 0 && m.Width > 0 && m.Height > 0 &&
                  m.Left + m.Width <= 1.0000001 && m.Top + m.Height <= 1.0000001 &&
                  m.Start >= 0 && m.Start < m.End && m.End <= duration))
                throw new InvalidDataException("遮挡范围或时长超出原画面。");
    }
}
