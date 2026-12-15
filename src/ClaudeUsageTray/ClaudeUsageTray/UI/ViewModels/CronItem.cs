using ClaudeUsageTray.Tasks.Models;
using ClaudeUsageTray.UI.Helpers;

namespace ClaudeUsageTray.UI.ViewModels;

/// <summary>One cron job row (schedule, next run, prompt); <see cref="NextRun"/> is refreshed by <see cref="Tick"/>.</summary>
public sealed class CronItem : ObservableObject
{
    private readonly CronJob _job;
    private readonly TimeZoneInfo _zone;
    private string _nextRun = "";

    public CronItem(CronJob job, DateTimeOffset now, TimeZoneInfo zone)
    {
        _job = job;
        _zone = zone;
        Schedule = job.Schedule;
        Prompt = CronText.OneLine(job.Prompt);
        Tick(now);
    }

    public string Schedule { get; }

    /// <summary>Last cron under the cron branch: its guide line stops at the row instead of running on down.</summary>
    public bool IsLast { get; set; }

    public string Prompt { get; }

    /// <summary>Local time of the next run; empty once it has passed.</summary>
    public string NextRun
    {
        get => _nextRun;
        private set => SetField(ref _nextRun, value);
    }

    /// <summary>The job should no longer be shown (a one-shot that fired, a recurring job past its lifetime).</summary>
    public bool IsExpired { get; private set; }

    public void Tick(DateTimeOffset now)
    {
        NextRun = CronText.FormatNextRun(_job.NextFireAt, now, _zone);
        IsExpired = !_job.IsAlive(now);
    }
}
