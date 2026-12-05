using System.Globalization;

namespace ClaudeUsageTray.UI.Helpers;

/// <summary>Token count as <c>950</c>, <c>84.2k</c> or <c>1.2M</c> (invariant culture).</summary>
public static class TokenCountFormatter
{
    public static string Format(long tokens)
    {
        if (tokens < 0)
            tokens = 0;
        if (tokens < 1000)
            return tokens.ToString(CultureInfo.InvariantCulture);
        if (tokens < 999_950)
            return (tokens / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + "k";
        return (tokens / 1_000_000.0).ToString("0.0", CultureInfo.InvariantCulture) + "M";
    }

    /// <summary>Localized <c>84.2k tokens</c>; empty when unknown.</summary>
    public static string FormatText(long? tokens)
        => tokens is long count ? Localization.LocalizationManager.Instance.Format("TaskMonitorContextTokens", Format(count)) : "";
}
