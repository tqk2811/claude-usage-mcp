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

    /// <summary>
    /// <c>Stop</c>: the main turn ended. Carries the full list of background tasks still running, or <c>null</c> when
    /// the body had no <c>background_tasks</c> (then the task list is left alone).
    /// </summary>
    Stop,

    /// <summary><c>UserPromptSubmit</c>: the main turn started. The prompt text is never read.</summary>
    PromptSubmitted,

    /// <summary>
    /// <c>PreToolUse</c> of <c>AskUserQuestion</c> or any <c>PermissionRequest</c>: the turn waits for the user's answer.
    /// The question and tool input are never read.
    /// </summary>
    AwaitingUser,

    /// <summary><c>PostToolUse</c> of <c>AskUserQuestion</c>: the user answered, the turn goes on.</summary>
    UserAnswered,

    SessionEnded,

    /// <summary><c>PostToolUse</c> of <c>CronCreate</c>: <see cref="Models.HookEvent.Cron"/> was scheduled (or rescheduled) in the session.</summary>
    CronCreated,

    /// <summary><c>PostToolUse</c> of <c>CronDelete</c>: the cron job <see cref="Models.HookEvent.TaskId"/> is gone.</summary>
    CronDeleted,

    /// <summary><c>PostToolUse</c> of <c>CronList</c>: <see cref="Models.HookEvent.CronJobs"/> is the full list of the session.</summary>
    CronsListed,
}
