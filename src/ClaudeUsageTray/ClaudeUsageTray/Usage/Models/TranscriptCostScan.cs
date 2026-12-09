namespace ClaudeUsageTray.Usage.Models;

/// <summary>Result of <see cref="TranscriptCostScanner.Scan"/>.</summary>
public sealed class TranscriptCostScan
{
    /// <summary>Deduplicated messages in the requested range, sorted by time.</summary>
    public required IReadOnlyList<MessageCost> Messages { get; init; }

    /// <summary>Model ids seen without a price (their tokens are counted, their cost is not).</summary>
    public required IReadOnlyList<string> UnpricedModels { get; init; }
}
