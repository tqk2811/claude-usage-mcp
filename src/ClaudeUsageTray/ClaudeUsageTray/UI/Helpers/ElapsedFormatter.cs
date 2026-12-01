using System.Globalization;

namespace ClaudeUsageTray.UI.Helpers;

/// <summary>Running time as <c>45s</c>, <c>3:05</c> or <c>1:02:03</c>.</summary>
public static class ElapsedFormatter
{
    public static string Format(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;
        if (elapsed.TotalMinutes < 1)
            return ((int)elapsed.TotalSeconds).ToString(CultureInfo.InvariantCulture) + "s";
        if (elapsed.TotalHours < 1)
            return elapsed.ToString(@"m\:ss", CultureInfo.InvariantCulture);
        return string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalHours}:{elapsed:mm\\:ss}");
    }
}
