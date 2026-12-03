namespace ClaudeUsageTray.Tasks.Models;

/// <summary>
/// A cron job a session scheduled with <c>CronCreate</c>; lives only as long as the session. Not a running task: it
/// never counts as background work.
/// </summary>
public sealed record CronJob
{
    public required string Id { get; init; }

    /// <summary><c>humanSchedule</c> of the tool answer, or the raw cron expression when that is missing.</summary>
    public required string Schedule { get; init; }

    /// <summary>
    /// Prompt the job will send. Shown on purpose (the user chose to see it), unlike the <c>UserPromptSubmit</c>
    /// prompt which is never read. <c>null</c> when not reported.
    /// </summary>
    public string? Prompt { get; init; }

    /// <summary><c>null</c> when the tool answer did not say (<c>CronList</c> may omit it); treated as recurring, the tool's default.</summary>
    public bool? Recurring { get; init; }

    /// <summary>
    /// Next run as reported by Claude Code (<c>nextFireAt</c>). A one-shot job is hidden once it has passed; a recurring
    /// job stays, only without a next-run time (the tray does not compute cron schedules itself).
    /// </summary>
    public required DateTimeOffset NextFireAt { get; init; }

    /// <summary>When the tray first saw the job (set by the registry); a recurring job is dropped after <see cref="RecurringLifetime"/>.</summary>
    public DateTimeOffset FirstSeenAt { get; init; }

    /// <summary>Claude Code deletes a recurring cron job by itself this long after it was created.</summary>
    public static readonly TimeSpan RecurringLifetime = TimeSpan.FromDays(30);

    public bool IsRecurring => Recurring ?? true;

    /// <summary>Whether the job is still worth showing at <paramref name="now"/>.</summary>
    public bool IsAlive(DateTimeOffset now) => IsRecurring ? now - FirstSeenAt < RecurringLifetime : NextFireAt > now;
}
