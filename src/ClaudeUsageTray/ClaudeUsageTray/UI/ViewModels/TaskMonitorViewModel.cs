using System.Collections.ObjectModel;
using ClaudeUsageTray.Config.Enums;
using ClaudeUsageTray.Tasks;
using ClaudeUsageTray.Tasks.Models;

namespace ClaudeUsageTray.UI.ViewModels;

/// <summary>
/// What the task monitor window shows: every open session (main-session line and its tasks). Call <see cref="Reload"/> and
/// <see cref="Tick"/> on the UI thread.
/// </summary>
public sealed class TaskMonitorViewModel : ObservableObject
{
    private readonly TaskRegistry _registry;
    private readonly TimeProvider _time;
    private bool _isEmpty = true;
    private string? _errorText;
    private AgentActivitySource _activitySource;

    public TaskMonitorViewModel(TaskRegistry registry, TimeProvider time, AgentActivitySource activitySource = AgentActivitySource.TextOrTool)
    {
        _registry = registry;
        _time = time;
        _activitySource = activitySource;
        Reload();
    }

    public ObservableCollection<SessionItem> Sessions { get; } = [];

    public bool IsEmpty
    {
        get => _isEmpty;
        private set => SetField(ref _isEmpty, value);
    }

    /// <summary>One-line problem shown under the list (e.g. the hooks could not be installed); <c>null</c> hides it.</summary>
    public string? ErrorText
    {
        get => _errorText;
        set
        {
            if (SetField(ref _errorText, value))
                OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_errorText);

    /// <summary>What agent rows show as their latest activity; a change rebuilds the list.</summary>
    public AgentActivitySource ActivitySource
    {
        get => _activitySource;
        set
        {
            if (SetField(ref _activitySource, value))
                Reload();
        }
    }

    /// <summary>Rebuilds the list from the registry (a handful of rows: no diffing needed).</summary>
    public void Reload()
    {
        DateTimeOffset now = _time.GetUtcNow();
        IReadOnlyList<ClaudeSession> sessions = _registry.GetSnapshot();
        Sessions.Clear();
        foreach (ClaudeSession session in sessions)
            Sessions.Add(new SessionItem(session, now, _time.LocalTimeZone, _activitySource));
        IsEmpty = Sessions.Count == 0;
    }

    public void Tick()
    {
        DateTimeOffset now = _time.GetUtcNow();
        foreach (SessionItem session in Sessions)
            session.Tick(now);
        // A one-shot cron job that fired (or a recurring one past its lifetime) leaves without any hook: rebuild.
        if (Sessions.Any(x => x.HasExpiredCron))
            Reload();
    }
}
