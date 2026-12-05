namespace ClaudeUsageTray.Config.Enums;

/// <summary>What the task monitor shows as the latest activity of a subagent.</summary>
public enum AgentActivitySource
{
    /// <summary>The last content block of its transcript: a text or a tool call.</summary>
    TextOrTool,

    /// <summary>Only the most recent text; tool calls keep the previous text shown.</summary>
    TextOnly,
}
