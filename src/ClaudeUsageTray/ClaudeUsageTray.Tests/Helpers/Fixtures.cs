using System.Text;

namespace ClaudeUsageTray.Tests.Helpers;

/// <summary>Hook bodies recorded from Claude Code 2.1.333 (paths anonymized), one JSON object per line, in arrival order.</summary>
public static class Fixtures
{
    public static IReadOnlyList<byte[]> HookBodies { get; } = File
        .ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "hooks-sample.jsonl"))
        .Where(x => x.Length > 0)
        .Select(x => Encoding.UTF8.GetBytes(x))
        .ToList();

    public const string SessionId = "f804b9ea-52d1-4f70-af16-8044570f6cfb";
}
