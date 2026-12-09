namespace ClaudeUsageTray.Usage.Models;

/// <summary>One assistant message of a transcript, priced at API rates.</summary>
public sealed class MessageCost
{
    public required DateTimeOffset Timestamp { get; init; }

    public required string Model { get; init; }

    /// <summary>USD; <c>null</c> when the model is not in <see cref="ApiPricing"/>.</summary>
    public double? CostUsd { get; init; }
}
