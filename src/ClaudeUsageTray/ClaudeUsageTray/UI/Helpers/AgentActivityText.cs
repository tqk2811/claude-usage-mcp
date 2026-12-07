using ClaudeUsageTray.Config.Enums;
using ClaudeUsageTray.Tasks.Models;

namespace ClaudeUsageTray.UI.Helpers;

/// <summary>Picks the activity line of a task row by the chosen <see cref="AgentActivitySource"/>.</summary>
public static class AgentActivityText
{
    public static string? Select(RunningTask task, AgentActivitySource source)
        => Select(task.LastActivity, task.LastText, source);

    public static string? Select(string? activity, string? text, AgentActivitySource source)
        => source == AgentActivitySource.TextOnly ? text : activity;
}
