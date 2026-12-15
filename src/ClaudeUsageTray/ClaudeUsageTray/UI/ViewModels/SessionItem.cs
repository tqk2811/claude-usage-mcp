using ClaudeUsageTray.Config.Enums;
using ClaudeUsageTray.Localization;
using ClaudeUsageTray.Tasks.Enums;
using ClaudeUsageTray.Tasks.Models;
using ClaudeUsageTray.UI.Helpers;

namespace ClaudeUsageTray.UI.ViewModels;

/// <summary>
/// One session block: folder name (full path as tooltip), the main-session line (state and time in it, refreshed by
/// <see cref="Tick"/>) and its tasks.
/// </summary>
public sealed class SessionItem : ObservableObject
{
    private readonly DateTimeOffset _mainStateSince;
    private string _mainElapsed = "";

    public SessionItem(ClaudeSession session, DateTimeOffset now, TimeZoneInfo zone, AgentActivitySource activitySource = AgentActivitySource.TextOrTool)
    {
        Cwd = session.Cwd ?? "";
        // Named after the git root, not the current folder: a `cd` into a subfolder must not rename the session.
        string trimmed = ProjectRoot.Find(Cwd).TrimEnd('\\', '/');
        string name = Path.GetFileName(trimmed);
        Name = name.Length > 0 ? name : trimmed.Length > 0 ? trimmed : LocalizationManager.Instance["TaskMonitorUnknownFolder"];
        MainState = session.MainState;
        // Idle but with background tasks still running: "paused" rather than "idle".
        MainText = session.MainState == MainSessionState.Waiting && session.Tasks.Count > 0
            ? LocalizationManager.Instance["TaskMonitorMainPaused"]
            : LocalizationManager.Instance[MainSessionStateText.ResourceKey(session.MainState)];
        if (!string.IsNullOrWhiteSpace(session.Title))
            MainText += " \u00B7 " + session.Title;
        _mainStateSince = session.MainStateSince;
        // Shown in every state: after Stop it is the last thing the main session did (user's choice).
        MainActivity = AgentActivityText.Select(session.MainActivity, session.MainActivityText, activitySource);
        ContextText = TokenCountFormatter.FormatText(session.ContextTokens);
        Tasks = session.Tasks.Select(x => new TaskItem(x, now, activitySource)).ToList();
        // Cron jobs are listed apart and never count as running work (no effect on MainText or colors).
        Crons = session.Crons.Select(x => new CronItem(x, now, zone)).ToList();
        // Tree guides: the cron branch, when present, is always the last child of the session.
        if (Crons.Count > 0)
            Crons[^1].IsLast = true;
        else if (Tasks.Count > 0)
            Tasks[^1].IsLast = true;
        Tick(now);
    }

    public string Name { get; }

    public string Cwd { get; }

    public MainSessionState MainState { get; }

    /// <summary>State label, followed by <c> · </c> and the session title when known.</summary>
    public string MainText { get; }

    /// <summary>Context window size of the main conversation, e.g. <c>84.2k tokens</c>; empty while unknown.</summary>
    public string ContextText { get; }

    /// <summary>Latest text or tool call of the main conversation; <c>null</c> unless it is running.</summary>
    public string? MainActivity { get; }

    public bool HasMainActivity => !string.IsNullOrEmpty(MainActivity);

    public bool HasContext => ContextText.Length > 0;

    /// <summary>No timer while the state is unknown (no start time to count from).</summary>
    public bool HasMainElapsed => MainState != MainSessionState.Unknown;

    public string MainElapsed
    {
        get => _mainElapsed;
        private set => SetField(ref _mainElapsed, value);
    }

    public IReadOnlyList<TaskItem> Tasks { get; }

    public IReadOnlyList<CronItem> Crons { get; }

    public bool HasCrons => Crons.Count > 0;

    /// <summary>Some cron row should disappear: the view model reloads.</summary>
    public bool HasExpiredCron => Crons.Any(x => x.IsExpired);

    public void Tick(DateTimeOffset now)
    {
        MainElapsed = HasMainElapsed ? ElapsedFormatter.Format(now - _mainStateSince) : "";
        foreach (TaskItem task in Tasks)
            task.Tick(now);
        foreach (CronItem cron in Crons)
            cron.Tick(now);
    }
}
