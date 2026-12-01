using ClaudeUsageTray.Localization;
using ClaudeUsageTray.Tasks.Models;

namespace ClaudeUsageTray.UI.ViewModels;

/// <summary>One session block: folder name (full path as tooltip) and its tasks.</summary>
public sealed class SessionItem
{
    public SessionItem(ClaudeSession session, DateTimeOffset now)
    {
        Cwd = session.Cwd ?? "";
        string trimmed = Cwd.TrimEnd('\\', '/');
        string name = Path.GetFileName(trimmed);
        Name = name.Length > 0 ? name : trimmed.Length > 0 ? trimmed : LocalizationManager.Instance["TaskMonitorUnknownFolder"];
        Tasks = session.Tasks.Select(x => new TaskItem(x, now)).ToList();
    }

    public string Name { get; }

    public string Cwd { get; }

    public IReadOnlyList<TaskItem> Tasks { get; }
}
