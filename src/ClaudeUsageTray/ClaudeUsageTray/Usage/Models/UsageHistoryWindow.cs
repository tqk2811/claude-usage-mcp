namespace ClaudeUsageTray.Usage.Models;

/// <summary>One window of a <see cref="UsageHistorySample"/>: utilization and <c>resets_at</c> as the API sent them.</summary>
public sealed class UsageHistoryWindow
{
    public required double Utilization { get; init; }

    public string? ResetsAtRaw { get; init; }

    /// <summary>
    /// <see cref="ResetsAtRaw"/> parsed and rounded to the minute (the API's fraction of a second may jitter between
    /// fetches); <c>null</c> when absent or unparsable. Two samples belong to the same window period when this matches.
    /// </summary>
    public DateTimeOffset? ResetsAtMinute { get; init; }
}
