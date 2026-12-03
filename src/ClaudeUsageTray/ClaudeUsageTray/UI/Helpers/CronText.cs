using System.Globalization;
using System.Text.RegularExpressions;

namespace ClaudeUsageTray.UI.Helpers;

/// <summary>Text of a cron row: next run in local time and the prompt on one line.</summary>
public static partial class CronText
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    /// <summary>Longest prompt kept (tooltip included); the row itself trims to its width.</summary>
    public const int MaxPromptLength = 300;

    /// <summary>
    /// <c>HH:mm</c> when <paramref name="next"/> falls on today's local date, <c>dd/MM HH:mm</c> otherwise;
    /// empty once it has passed (the tray does not compute the following run).
    /// </summary>
    public static string FormatNextRun(DateTimeOffset next, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (next <= now)
            return "";
        DateTimeOffset localNext = TimeZoneInfo.ConvertTime(next, zone);
        DateTimeOffset localNow = TimeZoneInfo.ConvertTime(now, zone);
        return localNext.ToString(localNext.Date == localNow.Date ? "HH:mm" : "dd/MM HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>Whitespace runs (line breaks included) become one space; cut to <see cref="MaxPromptLength"/> with an ellipsis.</summary>
    public static string OneLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";
        string line = WhitespaceRegex().Replace(text, " ").Trim();
        return line.Length <= MaxPromptLength ? line : line[..MaxPromptLength] + "…";
    }
}
