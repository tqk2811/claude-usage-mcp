using ClaudeUsageTray.Tasks.Enums;

namespace ClaudeUsageTray.Tasks.Models;

/// <summary>A background task shown in the monitor; immutable snapshot.</summary>
public sealed record RunningTask
{
    public required string Id { get; init; }

    public required TaskKind Kind { get; init; }

    public required string Description { get; init; }

    /// <summary>Resolved model of a subagent; <c>null</c> for other kinds.</summary>
    public string? Model { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>Context window size of a subagent (usage of the last assistant message in its own transcript); <c>null</c> while unknown or for other kinds.</summary>
    public long? ContextTokens { get; init; }

    /// <summary>Latest activity of a subagent (last text or tool call in its own transcript); <c>null</c> while unknown or for other kinds.</summary>
    public string? LastActivity { get; init; }

    /// <summary>First line of the most recent text block of a subagent, ignoring tool calls; <c>null</c> while unknown or for other kinds.</summary>
    public string? LastText { get; init; }
}
