namespace ClaudeUsageTray.Tasks.Enums;

/// <summary>What kind of background work a <see cref="Models.RunningTask"/> is.</summary>
public enum TaskKind
{
    /// <summary>A Bash/PowerShell command started with <c>run_in_background</c>.</summary>
    Shell,

    /// <summary>A subagent launched in the background by the <c>Agent</c> tool.</summary>
    Subagent,

    Workflow,

    Monitor,
}
