using ClaudeUsageTray.Config.Models;

namespace ClaudeUsageTray.UI.Helpers;

/// <summary>Sizes in the task monitor derived from its base font size, keeping the ratios of the default 12.</summary>
public static class TaskMonitorFontSizes
{
    private const double SmallRatio = 11.0 / ConfigData.DefaultTaskMonitorFontSize;
    private const double KindColumnRatio = 72.0 / ConfigData.DefaultTaskMonitorFontSize;

    /// <summary>The base size within the allowed range; the default when not a number.</summary>
    public static double Base(double size) => double.IsFinite(size)
        ? Math.Clamp(size, ConfigData.MinTaskMonitorFontSize, ConfigData.MaxTaskMonitorFontSize)
        : ConfigData.DefaultTaskMonitorFontSize;

    /// <summary>Secondary texts (model, context size, cron header).</summary>
    public static double Small(double size) => Base(size) * SmallRatio;

    /// <summary>Width of the task kind column (Shell, Agent...).</summary>
    public static double KindColumnWidth(double size) => Base(size) * KindColumnRatio;
}
