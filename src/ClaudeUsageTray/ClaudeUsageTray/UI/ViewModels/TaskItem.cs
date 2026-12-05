using ClaudeUsageTray.Localization;
using ClaudeUsageTray.Tasks.Models;
using ClaudeUsageTray.UI.Helpers;

namespace ClaudeUsageTray.UI.ViewModels;

/// <summary>One task row; <see cref="Elapsed"/> is refreshed by <see cref="Tick"/>.</summary>
public sealed class TaskItem : ObservableObject
{
    private readonly DateTimeOffset _startedAt;
    private string _elapsed = "";

    public TaskItem(RunningTask task, DateTimeOffset now)
    {
        Id = task.Id;
        KindText = LocalizationManager.Instance[TaskKindText.ResourceKey(task.Kind)];
        Description = task.Description;
        Model = task.Model;
        ContextText = TokenCountFormatter.FormatText(task.ContextTokens);
        _startedAt = task.StartedAt;
        Tick(now);
    }

    public string Id { get; }

    public string KindText { get; }

    public string Description { get; }

    public string? Model { get; }

    public bool HasModel => !string.IsNullOrEmpty(Model);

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
