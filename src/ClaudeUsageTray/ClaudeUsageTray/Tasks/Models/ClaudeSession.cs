using ClaudeUsageTray.Tasks.Enums;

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

    /// <summary>Cron jobs still alive (<see cref="CronJob.IsAlive"/>), by next run. Not tasks: they never count as running work.</summary>
    public IReadOnlyList<CronJob> Crons { get; init; } = [];

    public MainSessionState MainState { get; init; }

    /// <summary>When <see cref="MainState"/> last changed; meaningless while <see cref="MainSessionState.Unknown"/>.</summary>
    public DateTimeOffset MainStateSince { get; init; }

    /// <summary>Context window size of the main conversation (usage of its last assistant message); <c>null</c> while unknown.</summary>
    public long? ContextTokens { get; init; }
}
