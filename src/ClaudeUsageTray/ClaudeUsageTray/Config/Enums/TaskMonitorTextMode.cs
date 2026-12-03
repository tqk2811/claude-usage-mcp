namespace ClaudeUsageTray.Config.Enums;

/// <summary>Where the task monitor text color comes from.</summary>
public enum TaskMonitorTextMode
{
    /// <summary>Contrasts with the background (theme palette, or the luminance of a custom background).</summary>
    Auto,

    /// <summary>Uses <c>TaskMonitorTextColor</c>.</summary>
    Custom,
}
