using System.Text;
using System.Text.Json;
using ClaudeUsageTray.Diagnostics;
using ClaudeUsageTray.Usage.Models;

namespace ClaudeUsageTray.Usage;

/// <summary>
/// Prices the assistant messages of Claude Code transcripts (<c>projects/**/*.jsonl</c>, subagent transcripts included)
/// at API rates (<see cref="ApiPricing"/>). Files are read line by line; only lines that mention <c>"usage"</c> are parsed.
/// A message streamed over several lines (same <c>message.id</c> + <c>requestId</c>) counts once, with the line that
/// has the most output tokens.
/// </summary>
public sealed class TranscriptCostScanner
{
    private const string SyntheticModel = "<synthetic>";

    private readonly string _projectsDir;
    private readonly FileLogger? _log;

    public TranscriptCostScanner(string projectsDir, FileLogger? log = null)
    {
        _projectsDir = projectsDir;
        _log = log;
    }

    /// <summary>Messages with a timestamp in [<paramref name="from"/>, <paramref name="to"/>], from files written since <paramref name="from"/>.</summary>
    public TranscriptCostScan Scan(DateTimeOffset from, DateTimeOffset to)
    {
        Dictionary<string, (MessageCost Cost, long OutputTokens)> byId = new(StringComparer.Ordinal);
        SortedSet<string> unpriced = new(StringComparer.Ordinal);
        if (Directory.Exists(_projectsDir))
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(_projectsDir, "*.jsonl", SearchOption.AllDirectories);
            }
            catch (Exception ex)
            {
                _log?.Warn($"Transcript scan failed: {ex.Message}");
                files = [];
            }
            foreach (string file in files)
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < from.UtcDateTime)
                        continue;
                    ScanFile(file, from, to, byId, unpriced);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _log?.Warn($"Transcript scan skipped {file}: {ex.Message}");
                }
            }
        }
        List<MessageCost> messages = byId.Values.Select(x => x.Cost).OrderBy(x => x.Timestamp).ToList();
        return new TranscriptCostScan { Messages = messages, UnpricedModels = unpriced.ToList() };
    }

    private static void ScanFile(string file, DateTimeOffset from, DateTimeOffset to,
        Dictionary<string, (MessageCost Cost, long OutputTokens)> byId, SortedSet<string> unpriced)
    {
        using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new(stream, Encoding.UTF8);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (!line.Contains("\"usage\"", StringComparison.Ordinal) || !line.Contains("\"assistant\"", StringComparison.Ordinal))
                continue;
            if (TryParseLine(line, out string? key, out MessageCost? cost, out long outputTokens)
                && cost.Timestamp >= from && cost.Timestamp <= to)
            {
                if (cost.CostUsd is null)
                    unpriced.Add(cost.Model);
                if (!byId.TryGetValue(key, out var existing) || outputTokens > existing.OutputTokens)
                    byId[key] = (cost, outputTokens);
            }
        }
    }

    /// <summary>Parses one transcript line; <c>false</c> when it is not a priced-or-priceable assistant message.</summary>
    internal static bool TryParseLine(string line, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? key,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out MessageCost? cost, out long outputTokens)
    {
        key = null;
        cost = null;
        outputTokens = 0;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(line);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Str(root, "type") != "assistant"
                || !root.TryGetProperty("message", out JsonElement message) || message.ValueKind != JsonValueKind.Object
                || !message.TryGetProperty("usage", out JsonElement usage) || usage.ValueKind != JsonValueKind.Object)
                return false;
            string? model = Str(message, "model");
            string? id = Str(message, "id");
            if (string.IsNullOrEmpty(model) || model == SyntheticModel || string.IsNullOrEmpty(id)
                || !DateTimeOffset.TryParse(Str(root, "timestamp"), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out DateTimeOffset timestamp))
                return false;

            outputTokens = Num(usage, "output_tokens");
            key = id + "|" + Str(root, "requestId");
            cost = new MessageCost { Timestamp = timestamp, Model = model, CostUsd = Price(model, usage, outputTokens) };
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static double? Price(string model, JsonElement usage, long outputTokens)
    {
        if (ApiPricing.Find(model) is not ModelPrice p)
            return null;
        double write;
        if (usage.TryGetProperty("cache_creation", out JsonElement creation) && creation.ValueKind == JsonValueKind.Object
            && (creation.TryGetProperty("ephemeral_5m_input_tokens", out _) || creation.TryGetProperty("ephemeral_1h_input_tokens", out _)))
            write = Num(creation, "ephemeral_5m_input_tokens") * p.CacheWrite5m + Num(creation, "ephemeral_1h_input_tokens") * p.CacheWrite1h;
        else
            write = Num(usage, "cache_creation_input_tokens") * p.CacheWrite5m;
        double usd = (Num(usage, "input_tokens") * p.Input + outputTokens * p.Output
            + Num(usage, "cache_read_input_tokens") * p.CacheRead + write) / 1_000_000;
        // Fast mode: approximated as 2x the standard price.
        if (Str(usage, "speed") == "fast")
            usd *= 2;
        return usd;
    }

    private static string? Str(JsonElement obj, string name)
        => obj.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long Num(JsonElement obj, string name)
        => obj.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : 0;
}
