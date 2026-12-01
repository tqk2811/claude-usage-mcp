namespace ClaudeUsageTray.Tasks.Enums;

/// <summary>What a parsed hook call means for the task list.</summary>
public enum HookEventKind
{
    /// <summary>Nothing to change; only keeps the session alive (and creates it lazily).</summary>
    Activity,

    /// <summary>A background task started (<c>PostToolUse</c> of Bash/PowerShell/Agent/Workflow/Monitor).</summary>
    TaskStarted,

    /// <summary><c>PostToolUse</c> of <c>TaskStop</c>: the task is gone, no transcript notification follows.</summary>
    TaskStopped,

    /// <summary><c>SubagentStart</c>: remembered, shown only once <c>PostToolUse</c> of <c>Agent</c> says it runs in the background.</summary>
    SubagentStarted,

    SubagentStopped,

    /// <summary><c>Stop</c>: carries the full list of background tasks still running.</summary>
    Stop,

    SessionEnded,
}
