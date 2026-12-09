using ClaudeUsageTray.Usage.Models;

namespace ClaudeUsageTray.Usage;

/// <summary>
/// Joins the <see cref="UsageHistoryLog"/> and the <see cref="TranscriptCostScanner"/> into a
/// <see cref="CostRatioReport"/>. Does not own its collaborators (neither holds resources). Blocking file I/O: call off
/// the UI thread.
/// </summary>
public sealed class CostRatioEstimator
{
    public const int DefaultDays = 30;

    private readonly UsageHistoryLog _history;
    private readonly TranscriptCostScanner _scanner;
    private readonly TimeProvider _time;

    public CostRatioEstimator(UsageHistoryLog history, TranscriptCostScanner scanner, TimeProvider? time = null)
    {
        _history = history;
        _scanner = scanner;
        _time = time ?? TimeProvider.System;
    }

    public CostRatioEstimate Estimate(int days)
    {
        DateTimeOffset since = _time.GetUtcNow() - TimeSpan.FromDays(days);
        List<UsageHistorySample> samples = _history.Read(since);
        TranscriptCostScan scan = samples.Count >= 2
            ? _scanner.Scan(samples.Min(x => x.Time), samples.Max(x => x.Time))
            : new TranscriptCostScan { Messages = [], UnpricedModels = [] };
        return new CostRatioEstimate
        {
            Report = CostRatioCalculator.Calculate(samples, scan.Messages),
            UnpricedModels = scan.UnpricedModels,
            HistoryFile = _history.FilePath,
            HistorySamples = samples.Count,
            Days = days,
        };
    }
}
