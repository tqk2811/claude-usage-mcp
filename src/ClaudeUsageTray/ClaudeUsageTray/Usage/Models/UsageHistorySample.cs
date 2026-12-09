namespace ClaudeUsageTray.Usage.Models;

/// <summary>One line of the usage history log: every window of one fresh usage response.</summary>
public sealed class UsageHistorySample
{
    public required DateTimeOffset Time { get; init; }

    /// <summary>By window key (<c>five_hour</c>, <c>seven_day</c>, <c>weekly_fable</c>...).</summary>
    public required IReadOnlyDictionary<string, UsageHistoryWindow> Windows { get; init; }
}
