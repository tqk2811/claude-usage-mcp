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
        _startedAt = task.StartedAt;
        Tick(now);
    }

    public string Id { get; }

    public string KindText { get; }

    public string Description { get; }

    public string? Model { get; }

    public bool HasModel => !string.IsNullOrEmpty(Model);

    public string Elapsed
    {
        get => _elapsed;
        private set => SetField(ref _elapsed, value);
    }

    public void Tick(DateTimeOffset now) => Elapsed = ElapsedFormatter.Format(now - _startedAt);
}
