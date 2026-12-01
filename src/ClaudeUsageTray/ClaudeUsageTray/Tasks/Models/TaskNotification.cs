namespace ClaudeUsageTray.Tasks.Models;

/// <summary>A <c>&lt;task-notification&gt;</c> found in a transcript: the task ended with <paramref name="Status"/> (<c>completed</c>, <c>failed</c>, <c>killed</c>).</summary>
public sealed record TaskNotification(string TaskId, string Status);
