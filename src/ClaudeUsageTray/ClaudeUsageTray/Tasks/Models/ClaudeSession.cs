namespace ClaudeUsageTray.Tasks.Models;

/// <summary>Immutable snapshot of one open Claude Code session and its background tasks (oldest first).</summary>
public sealed record ClaudeSession
{
    public required string SessionId { get; init; }

    public string? Cwd { get; init; }

    public string? TranscriptPath { get; init; }

    /// <summary>Last hook call or transcript write.</summary>
    public required DateTimeOffset LastActivity { get; init; }

    public required IReadOnlyList<RunningTask> Tasks { get; init; }
}
