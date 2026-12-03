using ClaudeUsageTray.Tasks.Enums;

namespace ClaudeUsageTray.Tasks.Models;

/// <summary>A hook call reduced to what <see cref="TaskRegistry"/> needs.</summary>
public sealed record HookEvent
{
    public required HookEventKind Kind { get; init; }

    public required string SessionId { get; init; }

    public string? Cwd { get; init; }

    public string? TranscriptPath { get; init; }

    /// <summary>Background task ID (<see cref="HookEventKind.TaskStarted"/>, <see cref="HookEventKind.TaskStopped"/>) or agent ID (subagent events).</summary>
    public string? TaskId { get; init; }

    /// <summary>Set for <see cref="HookEventKind.TaskStarted"/>.</summary>
    public TaskKind? TaskKind { get; init; }

    public string? Description { get; init; }

    public string? Model { get; init; }

    /// <summary>Set for <see cref="HookEventKind.Stop"/>: every background task still running; <c>null</c> when not reported.</summary>
    public IReadOnlyList<BackgroundTaskInfo>? BackgroundTasks { get; init; }

    /// <summary>Set for <see cref="HookEventKind.CronCreated"/>.</summary>
    public CronJob? Cron { get; init; }

    /// <summary>Set for <see cref="HookEventKind.CronsListed"/>: every cron job of the session.</summary>
    public IReadOnlyList<CronJob>? CronJobs { get; init; }
}
