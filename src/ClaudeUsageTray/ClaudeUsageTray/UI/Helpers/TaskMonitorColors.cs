using System.Globalization;

namespace ClaudeUsageTray.UI.Helpers;

/// <summary>Custom task monitor background color: <c>#RRGGBB</c> parsing, WCAG luminance, and the matching border color.</summary>
public static class TaskMonitorColors
{
    /// <summary>Relative luminance at which white and black text have the same contrast; at or below it the background counts as dark.</summary>
    public const double DarkLuminanceThreshold = 0.179;

    private const double BorderShift = 0.12;

    /// <summary>Accepts <c>#RRGGBB</c> or <c>RRGGBB</c> (any letter case, surrounding spaces ignored).</summary>
    public static bool TryParse(string? text, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        string s = text?.Trim() ?? "";
        if (s.StartsWith('#'))
            s = s[1..];
        if (s.Length != 6 || !int.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb))
            return false;
        r = (byte)(rgb >> 16);
        g = (byte)(rgb >> 8);
        b = (byte)rgb;
        return true;
    }

    /// <summary>Canonical <c>#RRGGBB</c> (upper case), or <c>null</c> when the text is not a color.</summary>
    public static string? Normalize(string? text)
        => TryParse(text, out byte r, out byte g, out byte b) ? ToHex(r, g, b) : null;

    /// <summary>WCAG 2.x relative luminance, 0 (black) to 1 (white).</summary>
    public static double RelativeLuminance(byte r, byte g, byte b)
        => 0.2126 * Linearize(r) + 0.7152 * Linearize(g) + 0.0722 * Linearize(b);

    /// <summary>True when light text reads better on this color.</summary>
    public static bool IsDark(byte r, byte g, byte b) => RelativeLuminance(r, g, b) <= DarkLuminanceThreshold;

    /// <summary>The color moved slightly toward white on a dark background and toward black on a light one.</summary>
    public static string BorderFor(byte r, byte g, byte b)
    {
        double target = IsDark(r, g, b) ? 255 : 0;
        return ToHex(Mix(r, target), Mix(g, target), Mix(b, target));
    }

    private static byte Mix(byte value, double target) => (byte)Math.Round(value + (target - value) * BorderShift);

    private static string ToHex(byte r, byte g, byte b) => string.Create(CultureInfo.InvariantCulture, $"#{r:X2}{g:X2}{b:X2}");

    private static double Linearize(byte channel)
    {
        double c = channel / 255.0;
        return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }
}
