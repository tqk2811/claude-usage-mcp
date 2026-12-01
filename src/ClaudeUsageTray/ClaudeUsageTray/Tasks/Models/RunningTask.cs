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
}
