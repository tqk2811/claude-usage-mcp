namespace ClaudeUsageTray.UI.Helpers;

/// <summary>Pure HSV/RGB conversion. Hue is degrees [0, 360), saturation and value are [0, 1].</summary>
public static class ColorSpace
{
    public static void RgbToHsv(byte r, byte g, byte b, double fallbackHue, out double h, out double s, out double v)
    {
        double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf));
        double min = Math.Min(rf, Math.Min(gf, bf));
        double delta = max - min;
        v = max;
        s = max <= 0 ? 0 : delta / max;
        if (delta <= 0)
        {
            // Gray or black has no hue: keep the caller's so the hue slider does not jump.
            h = fallbackHue;
            return;
        }
        double hue;
        if (max == rf)
            hue = 60 * (((gf - bf) / delta) % 6);
        else if (max == gf)
            hue = 60 * (((bf - rf) / delta) + 2);
        else
            hue = 60 * (((rf - gf) / delta) + 4);
        if (hue < 0)
            hue += 360;
        h = hue;
    }

    public static void HsvToRgb(double h, double s, double v, out byte r, out byte g, out byte b)
    {
        h = ((h % 360) + 360) % 360;
        s = Math.Clamp(s, 0, 1);
        v = Math.Clamp(v, 0, 1);
        double c = v * s;
        double x = c * (1 - Math.Abs((h / 60) % 2 - 1));
        double m = v - c;
        double rf, gf, bf;
        switch ((int)(h / 60))
        {
            case 0: rf = c; gf = x; bf = 0; break;
            case 1: rf = x; gf = c; bf = 0; break;
            case 2: rf = 0; gf = c; bf = x; break;
            case 3: rf = 0; gf = x; bf = c; break;
            case 4: rf = x; gf = 0; bf = c; break;
            default: rf = c; gf = 0; bf = x; break;
        }
        r = ToByte(rf + m);
        g = ToByte(gf + m);
        b = ToByte(bf + m);
    }

    private static byte ToByte(double channel) => (byte)Math.Round(Math.Clamp(channel, 0, 1) * 255);
}
