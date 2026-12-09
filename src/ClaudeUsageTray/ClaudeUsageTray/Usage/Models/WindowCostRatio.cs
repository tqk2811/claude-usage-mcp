namespace ClaudeUsageTray.Usage.Models;

/// <summary>USD (API prices) spent per 1% of one usage window, aggregated over the history pairs that grew.</summary>
public sealed class WindowCostRatio
{
    public required string Key { get; init; }

    /// <summary><see cref="Usd"/> / <see cref="DeltaPercent"/>; <c>null</c> without any pair.</summary>
    public double? UsdPerPercent { get; init; }

    /// <summary>Median of the per-pair ratios of pairs that grew by at least 2%; <c>null</c> without such a pair.</summary>
    public double? MedianUsdPerPercent { get; init; }

    /// <summary>Number of sample pairs used.</summary>
    public required int Samples { get; init; }

    public required double DeltaPercent { get; init; }

    public required double Usd { get; init; }

    public DateTimeOffset? From { get; init; }

    public DateTimeOffset? To { get; init; }
}
