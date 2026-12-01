using ClaudeUsageTray.Tasks.Enums;

namespace ClaudeUsageTray.UI.Helpers;

/// <summary>Resource key of the label shown for each <see cref="TaskKind"/> (a test checks every value has one in every language).</summary>
public static class TaskKindText
{
    public static string ResourceKey(TaskKind kind) => kind switch
    {
        TaskKind.Shell => "TaskKindShell",
        TaskKind.Subagent => "TaskKindSubagent",
        TaskKind.Workflow => "TaskKindWorkflow",
        TaskKind.Monitor => "TaskKindMonitor",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "TaskKind without a label."),
    };
}
