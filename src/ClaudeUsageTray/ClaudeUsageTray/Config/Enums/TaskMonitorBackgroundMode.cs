namespace ClaudeUsageTray.Config.Enums;

/// <summary>Where the task monitor card gets its background color from.</summary>
public enum TaskMonitorBackgroundMode
{
    /// <summary>Follows the light/dark theme.</summary>
    Theme,

    /// <summary>Uses <c>TaskMonitorBackgroundColor</c>.</summary>
    Custom,
}
