namespace ClaudeUsageTray.Tasks.Enums;

/// <summary>What the main conversation of a session is doing, from <c>UserPromptSubmit</c>/<c>Stop</c> and question/permission hooks.</summary>
public enum MainSessionState
{
    /// <summary>No prompt or <c>Stop</c> seen yet (session created lazily by another event).</summary>
    Unknown,

    /// <summary>A turn is in progress.</summary>
    Running,

    /// <summary>The last turn ended: waiting for the user.</summary>
    Waiting,

    /// <summary>
    /// The turn is blocked on the user's answer: an <c>AskUserQuestion</c> dialog or a tool permission prompt
    /// (<c>PreToolUse</c>/<c>PermissionRequest</c> hooks). Still a live turn, but not counted as running.
    /// </summary>
    AwaitingUser,
}
