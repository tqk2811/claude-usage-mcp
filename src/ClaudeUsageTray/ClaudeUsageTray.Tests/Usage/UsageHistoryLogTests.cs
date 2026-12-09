using System.Text.Json.Nodes;
using ClaudeUsageTray.Usage;
using ClaudeUsageTray.Usage.Models;

namespace ClaudeUsageTray.Tests.Usage;

public sealed class UsageHistoryLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cut-history-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "usage-history.jsonl");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private static JsonObject Response(double fiveHour, string reset = "2026-12-05T01:10:00.404524+00:00")
        => JsonNode.Parse($$"""
            {"five_hour":{"utilization":{{fiveHour}},"resets_at":"{{reset}}"},
             "seven_day":{"utilization":18.0,"resets_at":"2026-12-09T13:00:00+00:00"},
             "seven_day_opus":null}
            """)!.AsObject();

    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 20, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Append_SameValues_WritesOnce_ChangeWritesAgain()
    {
        UsageHistoryLog log = new(FilePath);
        log.Append(Response(5), T0);
        log.Append(Response(5), T0.AddMinutes(1));
        // Only the fraction of a second of resets_at moved: still the same.
        log.Append(Response(5, "2026-12-05T01:10:00.512000+00:00"), T0.AddMinutes(2));
        log.Append(Response(6), T0.AddMinutes(3));

        List<UsageHistorySample> samples = log.Read(DateTimeOffset.MinValue);
        Assert.Equal(2, samples.Count);
        Assert.Equal(T0, samples[0].Time);
        Assert.Equal(6, samples[1].Windows["five_hour"].Utilization);
        Assert.Equal(["five_hour", "seven_day"], samples[0].Windows.Keys.Order());
        Assert.Equal("2026-12-09T13:00:00+00:00", samples[0].Windows["seven_day"].ResetsAtRaw);
    }

    [Fact]
    public void Append_NewInstance_DedupesAgainstLastLineOfFile()
    {
        new UsageHistoryLog(FilePath).Append(Response(5), T0);
        new UsageHistoryLog(FilePath).Append(Response(5), T0.AddMinutes(1));
        Assert.Single(new UsageHistoryLog(FilePath).Read(DateTimeOffset.MinValue));
    }

    [Fact]
    public void Read_FiltersBySinceAndSkipsMalformedLines()
    {
        UsageHistoryLog log = new(FilePath);
        log.Append(Response(5), T0);
        File.AppendAllText(FilePath, "not json\n{}\n");
        log.Append(Response(7), T0.AddHours(1));
        List<UsageHistorySample> samples = log.Read(T0.AddMinutes(30));
        Assert.Single(samples);
        Assert.Equal(7, samples[0].Windows["five_hour"].Utilization);
    }

    [Fact]
    public void Append_UnwritablePath_DoesNotThrow()
    {
        UsageHistoryLog log = new(Path.Combine(_dir, "con\0bad", "x.jsonl"));
        log.Append(Response(5), T0);
    }
}
