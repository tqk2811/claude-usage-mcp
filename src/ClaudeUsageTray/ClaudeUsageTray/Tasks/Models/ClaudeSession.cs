using ClaudeUsageTray.Tasks.Enums;

namespace ClaudeUsageTray.Tasks.Models;

/// <summary>Immutable snapshot of one open Claude Code session and its background tasks (oldest first).</summary>
public sealed record ClaudeSession
{
    public required string SessionId { get; init; }

    /// <summary>Folder the session was started in (first <c>cwd</c> of its transcript; first hook cwd until that is read), not where it <c>cd</c>ed since.</summary>
    public string? Cwd { get; init; }

    public string? TranscriptPath { get; init; }

    /// <summary>Session title from its transcript: the user rename if any, else the generated one; <c>null</c> while unknown.</summary>
    public string? Title { get; init; }

    /// <summary>Last hook call or transcript write.</summary>
    public required DateTimeOffset LastActivity { get; init; }

    public required IReadOnlyList<RunningTask> Tasks { get; init; }

    /// <summary>Cron jobs still alive (<see cref="CronJob.IsAlive"/>), by next run. Not tasks: they never count as running work.</summary>
    public IReadOnlyList<CronJob> Crons { get; init; } = [];

    public MainSessionState MainState { get; init; }

    /// <summary>When <see cref="MainState"/> last changed; meaningless while <see cref="MainSessionState.Unknown"/>.</summary>
    public DateTimeOffset MainStateSince { get; init; }

    /// <summary>Context window size of the main conversation (usage of its last assistant message); <c>null</c> while unknown.</summary>
    public long? ContextTokens { get; init; }

    /// <summary>Latest text or tool call of the main conversation; <c>null</c> until seen in the current turn.</summary>
    public string? MainActivity { get; init; }

    /// <summary>Latest text block of the main conversation (tool calls ignored).</summary>
    public string? MainActivityText { get; init; }
}
