namespace ClaudeUsageTray.Tasks.Enums;

/// <summary>What the main conversation of a session is doing, from <c>UserPromptSubmit</c>/<c>Stop</c> hooks.</summary>
public enum MainSessionState
{
    /// <summary>No prompt or <c>Stop</c> seen yet (session created lazily by another event).</summary>
    Unknown,

    /// <summary>A turn is in progress.</summary>
    Running,

    /// <summary>The last turn ended: waiting for the user.</summary>
    Waiting,
}
