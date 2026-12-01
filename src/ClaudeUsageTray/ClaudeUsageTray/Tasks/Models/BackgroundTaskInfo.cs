namespace ClaudeUsageTray.Tasks.Models;

/// <summary>One entry of <c>background_tasks</c> in a <c>Stop</c> hook (<c>type</c> is <c>shell</c>, <c>subagent</c>...).</summary>
public sealed record BackgroundTaskInfo(string Id, string Type);
