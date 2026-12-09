using ClaudeUsageTray.Usage;
using ClaudeUsageTray.Usage.Models;

namespace ClaudeUsageTray.Tests.Usage;

public sealed class TranscriptCostScannerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cut-scan-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset From = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset To = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

    public TranscriptCostScannerTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    private static string Line(string id, string model, string usage, string time = "2026-12-01T10:00:00.000Z", string req = "req1")
        => "{\"type\":\"assistant\",\"timestamp\":\"" + time + "\",\"requestId\":\"" + req + "\",\"message\":{\"id\":\"" + id + "\",\"model\":\"" + model + "\",\"usage\":{" + usage + "}}}";

    private void WriteFile(string relative, params string[] lines)
    {
        string path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, lines);
    }

    private TranscriptCostScan Scan() => new TranscriptCostScanner(_dir).Scan(From, To);

    [Fact]
    public void Scan_StreamedMessage_CountedOnceWithLargestOutput()
    {
        WriteFile("p/s.jsonl",
            Line("m1", "claude-opus-5-5", "\"input_tokens\":0,\"output_tokens\":10"),
            Line("m1", "claude-opus-5-5", "\"input_tokens\":0,\"output_tokens\":1000000"),
            Line("m1", "claude-opus-5-5", "\"input_tokens\":0,\"output_tokens\":5"),
            """{"type":"user","message":{"content":"usage"}}""");
        MessageCost m = Assert.Single(Scan().Messages);
        Assert.Equal(20, m.CostUsd!.Value, 6);
    }

    [Fact]
    public void Scan_CacheWrites_Split5mAnd1h_ElseFlat5m()
    {
        WriteFile("p/s.jsonl",
            Line("a", "claude-sonnet-4-5-20250929",
                "\"input_tokens\":1000000,\"cache_read_input_tokens\":1000000,\"cache_creation_input_tokens\":3000000,\"cache_creation\":{\"ephemeral_5m_input_tokens\":1000000,\"ephemeral_1h_input_tokens\":2000000}"),
            Line("b", "claude-sonnet-4-5", "\"cache_creation_input_tokens\":1000000"));
        // Subagent transcript in a subfolder.
        WriteFile("p/s/subagents/agent-x.jsonl", Line("c", "claude-haiku-4-5[1m]", "\"input_tokens\":1000000"));
        IReadOnlyList<MessageCost> messages = Scan().Messages;
        Assert.Equal(3, messages.Count);
        Dictionary<string, double> byModel = messages.ToDictionary(x => x.Model, x => x.CostUsd!.Value);
        Assert.Equal(3 + 0.30 + 3.75 + 12, byModel["claude-sonnet-4-5-20250929"], 6);
        Assert.Equal(3.75, byModel["claude-sonnet-4-5"], 6);
        Assert.Equal(1, byModel["claude-haiku-4-5[1m]"], 6);
    }

    [Fact]
    public void Scan_UnknownModel_ListedUnpriced_SyntheticSkipped()
    {
        WriteFile("p/s.jsonl",
            Line("a", "claude-future-9", "\"output_tokens\":100"),
            Line("b", "<synthetic>", "\"output_tokens\":100"));
        TranscriptCostScan scan = Scan();
        MessageCost m = Assert.Single(scan.Messages);
        Assert.Null(m.CostUsd);
        Assert.Equal(["claude-future-9"], scan.UnpricedModels);
    }

    [Fact]
    public void Scan_FastSpeed_Doubles_AndOutOfRangeSkipped()
    {
        WriteFile("p/s.jsonl",
            Line("a", "claude-opus-4-6", "\"input_tokens\":1000000,\"speed\":\"fast\""),
            Line("b", "claude-opus-4-6", "\"input_tokens\":1000000", time: "2026-12-03T00:00:00Z"));
        MessageCost m = Assert.Single(Scan().Messages);
        Assert.Equal(10, m.CostUsd!.Value, 6);
    }

    [Theory]
    [InlineData("claude-opus-5", 5)]
    [InlineData("claude-opus-5-5", 4)]
    [InlineData("claude-opus-5-5-20261101", 4)]
    [InlineData("claude-mythos-5-1", 10)]
    [InlineData("claude-sonnet-4-20250514", 3)]
    [InlineData("claude-sonnet-5", 2)]
    public void ApiPricing_Find_MatchesLongestPrefix(string model, double input)
        => Assert.Equal(input, ApiPricing.Find(model)!.Input);

    [Fact]
    public void ApiPricing_Find_Unknown_ReturnsNull() => Assert.Null(ApiPricing.Find("claude-opus-3"));
}
