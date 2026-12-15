using ClaudeUsageTray.Config.Enums;
using ClaudeUsageTray.Localization;
using ClaudeUsageTray.Tasks.Models;
using ClaudeUsageTray.UI.Helpers;

namespace ClaudeUsageTray.UI.ViewModels;

/// <summary>One task row; <see cref="Elapsed"/> is refreshed by <see cref="Tick"/>.</summary>
public sealed class TaskItem : ObservableObject
{
    private readonly DateTimeOffset _startedAt;
    private string _elapsed = "";

    public TaskItem(RunningTask task, DateTimeOffset now, AgentActivitySource activitySource = AgentActivitySource.TextOrTool)
    {
        Id = task.Id;
        KindText = LocalizationManager.Instance[TaskKindText.ResourceKey(task.Kind)];
        Description = task.Description;
        Model = task.Model;
        ShortModel = ModelNameFormatter.Short(task.Model);
        LastActivity = AgentActivityText.Select(task, activitySource);
        ContextText = TokenCountFormatter.FormatText(task.ContextTokens);
        _startedAt = task.StartedAt;
        Tick(now);
    }

    public string Id { get; }

    public string KindText { get; }

    public string Description { get; }

    /// <summary>First line of <see cref="Description"/> (a Shell command can span many lines); ends with <c>…</c> when lines were cut.</summary>
    public string DescriptionLine
    {
        get
        {
            string text = Description.Trim();
            int newline = text.IndexOfAny(['\r', '\n']);
            return newline < 0 ? text : text[..newline].TrimEnd() + " …";
        }
    }

    public string? Model { get; }

    public bool HasModel => !string.IsNullOrEmpty(Model);

    /// <summary>Last branch of the session tree: its guide line stops at the row instead of running on down.</summary>
    public bool IsLast { get; set; }

    /// <summary>Model without the <c>claude-</c> prefix, shown under the kind label.</summary>
    public string ShortModel { get; }

    /// <summary>Latest activity of a subagent picked by the <see cref="AgentActivitySource"/> setting; <c>null</c> while unknown.</summary>
    public string? LastActivity { get; }

    public bool HasLastActivity => !string.IsNullOrEmpty(LastActivity);

    /// <summary>Context window size of a subagent, e.g. <c>84.2k tokens</c>; empty while unknown.</summary>
    public string ContextText { get; }

    public bool HasContext => ContextText.Length > 0;

    public string Elapsed
    {
        get => _elapsed;
        private set => SetField(ref _elapsed, value);
    }

    public void Tick(DateTimeOffset now) => Elapsed = ElapsedFormatter.Format(now - _startedAt);
}
