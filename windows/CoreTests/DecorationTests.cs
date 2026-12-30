using DogSC.Core;

internal static class DecorationTests
{
    public static void Run()
    {
        const int w = 640, h = 360;
        using var compositor = new FrameCompositor(w, h);
        var source = new VideoSource("fixture.mp4", 6, w, h, false, [new(0, .4, .4, false)]);
        var pixels = new byte[w * h * 4];
        var output = new byte[pixels.Length];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = pixels[i + 1] = pixels[i + 2] = (i / 4 % 12) < 6 ? (byte)25 : (byte)240;
            pixels[i + 3] = 255;
        }
        byte[] Draw(VisualSettings style, double time = 0)
        {
            compositor.Render(source with { Visuals = style }, time, new Viewport(1, 0, 0),
                pixels, w, h, null, 0, 0, output);
            return output.ToArray();
        }
        var plain = new VisualSettings { Padding = .1 };
        var backgrounds = new List<byte[]>();
        foreach (var background in Enum.GetValues<Backdrop>().Where(b => b >= Backdrop.DarkGrid))
        {
            var style = plain with { Background = background };
            var first = Draw(style);
            var strip = first[..(w * 30 * 4)];
            Check(!backgrounds.Any(b => b.SequenceEqual(strip)), $"Duplicate background: {background}");
            backgrounds.Add(strip);
            var alternate = background == Backdrop.Fluid ? Draw(style, 3) : Draw(style with { PatternScale = 1.7 });
            Check(!first.SequenceEqual(alternate) && first.SequenceEqual(Draw(style)), $"Background cache: {background}");
        }
        var icons = new List<byte[]>();
        foreach (var cursor in Enum.GetValues<CursorStyle>().Where(c => c >= CursorStyle.PaperPlane))
        {
            var graphic = Draw(plain with { Cursor = cursor, CursorScale = 4 });
            var strip = graphic[(w * 130 * 4)..(w * 220 * 4)];
            Check(!icons.Any(i => i.SequenceEqual(strip)) && !graphic.SequenceEqual(Draw(plain)), $"Missing cursor: {cursor}");
            icons.Add(strip);
        }
        var window = plain with { WindowFrame = true, WindowTitle = "DogSC", Radius = .05 };
        var frame = Draw(window);
        var colors = new HashSet<int>();
        for (var i = w * 36 * 4; i < w * 53 * 4; i += 4)
            colors.Add(frame[i] | (frame[i + 1] << 8) | (frame[i + 2] << 16));
        Check(colors.Contains(0xff5f57) && colors.Contains(0xffbd2e) && colors.Contains(0x28c840), "Window frame");
        foreach (int tilt in new[] { 25, -25 })
        {
            var sharp = Draw(window with { Tilt = tilt });
            var soft = Draw(window with { Tilt = tilt, DepthOfField = 1 });
            static int Detail(byte[] values, int x) => Enumerable.Range(x, 75)
                .Sum(col => Math.Abs(values[(w * 180 + col) * 4] - values[(w * 180 + col + 1) * 4]));
            var (near, far) = tilt > 0 ? (160, 405) : (405, 160);
            Check(Detail(soft, near) >= .9 * Detail(sharp, near) &&
                  Detail(soft, far) < .65 * Detail(sharp, far), $"Depth direction: {tilt}");
        }
        Console.WriteLine($"PASS {icons.Count} cursor illustrations, {backgrounds.Count} backdrops, " +
                          "window frame and bidirectional depth falloff");
    }

    private static void Check(bool valid, string label)
    {
        if (!valid) throw new Exception(label);
    }
}
