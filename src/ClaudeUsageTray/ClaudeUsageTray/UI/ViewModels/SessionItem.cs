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

    public SessionItem(ClaudeSession session, DateTimeOffset now)
    {
        Cwd = session.Cwd ?? "";
        string trimmed = Cwd.TrimEnd('\\', '/');
        string name = Path.GetFileName(trimmed);
        Name = name.Length > 0 ? name : trimmed.Length > 0 ? trimmed : LocalizationManager.Instance["TaskMonitorUnknownFolder"];
        MainState = session.MainState;
        // Idle but with background tasks still running: "paused" rather than "idle".
        MainText = session.MainState == MainSessionState.Waiting && session.Tasks.Count > 0
            ? LocalizationManager.Instance["TaskMonitorMainPaused"]
            : LocalizationManager.Instance[MainSessionStateText.ResourceKey(session.MainState)];
        _mainStateSince = session.MainStateSince;
        Tasks = session.Tasks.Select(x => new TaskItem(x, now)).ToList();
        Tick(now);
    }

    public string Name { get; }

    public string Cwd { get; }

    public MainSessionState MainState { get; }

    public string MainText { get; }

    /// <summary>No timer while the state is unknown (no start time to count from).</summary>
    public bool HasMainElapsed => MainState != MainSessionState.Unknown;

    public string MainElapsed
    {
        get => _mainElapsed;
        private set => SetField(ref _mainElapsed, value);
    }

    public IReadOnlyList<TaskItem> Tasks { get; }

    public void Tick(DateTimeOffset now)
    {
        MainElapsed = HasMainElapsed ? ElapsedFormatter.Format(now - _mainStateSince) : "";
        foreach (TaskItem task in Tasks)
            task.Tick(now);
    }
}
