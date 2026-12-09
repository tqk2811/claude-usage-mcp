namespace ClaudeUsageTray.Usage.Models;

/// <summary>Result of <see cref="CostRatioEstimator.Estimate"/>.</summary>
public sealed class CostRatioEstimate
{
    public required CostRatioReport Report { get; init; }

    public required IReadOnlyList<string> UnpricedModels { get; init; }

    public required string HistoryFile { get; init; }

    /// <summary>History lines inside the lookback.</summary>
    public required int HistorySamples { get; init; }

    public required int Days { get; init; }
}
