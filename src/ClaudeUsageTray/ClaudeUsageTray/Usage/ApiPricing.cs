using ClaudeUsageTray.Usage.Models;

namespace ClaudeUsageTray.Usage;

/// <summary>
/// API list prices (USD per 1M tokens) by model id prefix. Lookup strips a <c>[1m]</c> suffix and a trailing
/// <c>-YYYYMMDD</c> date, then takes the longest prefix that matches the whole id or is followed by <c>-</c>.
/// </summary>
public static class ApiPricing
{
    private static readonly ModelPrice _fable52 = new(8, 40, 0.20, 10, 16);
    private static readonly ModelPrice _fable51 = new(10, 50, 0.25, 12.5, 20);
    private static readonly ModelPrice _fable5 = new(10, 50, 1.00, 12.5, 20);
    private static readonly ModelPrice _opus55 = new(4, 20, 0.20, 5, 8);
    private static readonly ModelPrice _opus = new(5, 25, 0.50, 6.25, 10);
    private static readonly ModelPrice _sonnet55 = new(2, 10, 0.10, 2.5, 4);
    private static readonly ModelPrice _sonnet5 = new(2, 10, 0.20, 2.5, 4);
    private static readonly ModelPrice _sonnet4 = new(3, 15, 0.30, 3.75, 6);
    private static readonly ModelPrice _haiku55 = new(0.10, 0.50, 0.01, 0.125, 0.20);
    private static readonly ModelPrice _haiku45 = new(1, 5, 0.10, 1.25, 2);

    private static readonly (string Prefix, ModelPrice Price)[] _table =
    [
        ("claude-fable-5-2", _fable52), ("claude-mythos-5-2", _fable52),
        ("claude-fable-5-1", _fable51), ("claude-mythos-5-1", _fable51),
        ("claude-fable-5", _fable5), ("claude-mythos-5", _fable5),
        ("claude-opus-5-5", _opus55),
        ("claude-opus-5", _opus), ("claude-opus-4-8", _opus), ("claude-opus-4-7", _opus),
        ("claude-opus-4-6", _opus), ("claude-opus-4-5", _opus),
        ("claude-sonnet-5-5", _sonnet55),
        ("claude-sonnet-5", _sonnet5),
        ("claude-sonnet-4-6", _sonnet4), ("claude-sonnet-4-5", _sonnet4), ("claude-sonnet-4", _sonnet4),
        ("claude-haiku-5-5", _haiku55),
        ("claude-haiku-4-5", _haiku45),
    ];

    /// <returns>The price of <paramref name="modelId"/>, or <c>null</c> when unknown.</returns>
    public static ModelPrice? Find(string modelId)
    {
        string id = Normalize(modelId);
        ModelPrice? best = null;
        int bestLength = -1;
        foreach ((string prefix, ModelPrice price) in _table)
        {
            if (prefix.Length > bestLength && id.StartsWith(prefix, StringComparison.Ordinal)
                && (id.Length == prefix.Length || id[prefix.Length] == '-'))
            {
                best = price;
                bestLength = prefix.Length;
            }
        }
        return best;
    }

    private static string Normalize(string modelId)
    {
        string id = modelId.Trim().ToLowerInvariant();
        int bracket = id.IndexOf('[');
        if (bracket >= 0)
            id = id[..bracket];
        // Trailing date: "-20251001".
        if (id.Length > 9 && id[^9] == '-' && id[^8..].All(char.IsAsciiDigit))
            id = id[..^9];
        return id;
    }
}
