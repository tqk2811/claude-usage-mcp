namespace ClaudeUsageTray.Tasks.Models;

/// <summary>
/// What a subagent's <c>agent-&lt;id&gt;.meta.json</c> (written by Claude Code beside its transcript) says about it:
/// <c>requestShape</c> is <c>background</c> or <c>foreground</c>, <c>finished</c> appears once the agent ended.
/// </summary>
public sealed record AgentMeta(bool IsBackground, bool IsFinished, string? Description, string? Model);
