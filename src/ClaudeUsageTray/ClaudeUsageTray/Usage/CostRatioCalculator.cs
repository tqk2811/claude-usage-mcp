using ClaudeUsageTray.Usage.Models;

namespace ClaudeUsageTray.Usage;

/// <summary>
/// Pure estimate of "USD at API prices per 1% of a usage window". For each window, consecutive history samples with the
/// same reset (rounded to the minute) whose utilization grew form a pair; the cost of the messages with a timestamp in
/// (previous, current] is attributed to that growth. Model-scoped windows (fable/mythos, opus, sonnet in the key) only
/// count messages of that model family.
/// </summary>
public static class CostRatioCalculator
{
    private const string FiveHourKey = "five_hour";
    private const string WeekKey = "seven_day";
    private const double MinDeltaForMedian = 2;
    private const double Epsilon = 1e-9;

    public static CostRatioReport Calculate(IReadOnlyList<UsageHistorySample> history, IReadOnlyList<MessageCost> messages)
    {
        List<UsageHistorySample> samples = history.OrderBy(x => x.Time).ToList();
        Dictionary<string, CostIndex> indexes = new(StringComparer.Ordinal);
        CostIndex IndexFor(string? family)
        {
            string k = family ?? "";
            if (!indexes.TryGetValue(k, out CostIndex? index))
                indexes[k] = index = new CostIndex(messages.Where(m => family is null || Family(m.Model) == family));
            return index;
        }

        List<string> keys = [];
        foreach (UsageHistorySample s in samples)
            foreach (string key in s.Windows.Keys)
                if (!keys.Contains(key))
                    keys.Add(key);

        List<WindowCostRatio> windows = [];
        foreach (string key in keys)
            windows.Add(CalculateWindow(key, samples, IndexFor(WindowFamily(key))));

        double? fiveToWeek = FiveHourToWeekRatio(samples);
        double? viaFive = windows.FirstOrDefault(w => w.Key == FiveHourKey)?.UsdPerPercent is double u5 && fiveToWeek is > Epsilon
            ? u5 / fiveToWeek.Value
            : null;
        return new CostRatioReport { Windows = windows, FiveHourToWeek = fiveToWeek, WeekUsdPerPercentViaFiveHour = viaFive };
    }

    /// <returns><c>fable</c> (fable or mythos), <c>opus</c>, <c>sonnet</c>, or <c>null</c> (any other model).</returns>
    internal static string? Family(string modelOrKey)
    {
        string s = modelOrKey.ToLowerInvariant();
        if (s.Contains("fable") || s.Contains("mythos"))
            return "fable";
        if (s.Contains("opus"))
            return "opus";
        if (s.Contains("sonnet"))
            return "sonnet";
        return null;
    }

    /// <summary>The model family a window is limited to; <c>null</c> = every model counts.</summary>
    private static string? WindowFamily(string key) => Family(key);

    private static WindowCostRatio CalculateWindow(string key, List<UsageHistorySample> samples, CostIndex costs)
    {
        double delta = 0, usd = 0;
        int count = 0;
        DateTimeOffset? from = null, to = null;
        List<double> ratios = [];
        foreach ((UsageHistorySample prev, UsageHistorySample cur, double d) in Pairs(samples, key))
        {
            double cost = costs.Sum(prev.Time, cur.Time);
            delta += d;
            usd += cost;
            count++;
            from ??= prev.Time;
            to = cur.Time;
            if (d >= MinDeltaForMedian)
                ratios.Add(cost / d);
        }
        return new WindowCostRatio
        {
            Key = key,
            UsdPerPercent = count > 0 ? usd / delta : null,
            MedianUsdPerPercent = Median(ratios),
            Samples = count,
            DeltaPercent = delta,
            Usd = usd,
            From = from,
            To = to,
        };
    }

    /// <summary>Consecutive samples that both carry <paramref name="key"/>, with the same reset and a positive growth.</summary>
    private static IEnumerable<(UsageHistorySample Prev, UsageHistorySample Cur, double Delta)> Pairs(List<UsageHistorySample> samples, string key)
    {
        UsageHistorySample? prev = null;
        foreach (UsageHistorySample cur in samples)
        {
            if (!cur.Windows.TryGetValue(key, out UsageHistoryWindow? w))
                continue;
            if (prev is not null && TryDelta(prev.Windows[key], w, out double d))
            {
                if (d > Epsilon)
                    yield return (prev, cur, d);
                else if (Math.Abs(d) <= Epsilon)
                    // No growth yet: keep the earlier sample so the cost spent here counts toward the next increase.
                    continue;
            }
            prev = cur;
        }
    }

    private static bool TryDelta(UsageHistoryWindow prev, UsageHistoryWindow cur, out double delta)
    {
        delta = cur.Utilization - prev.Utilization;
        // A reset between the samples (or an unknown reset): the growth is not comparable.
        return prev.ResetsAtMinute is not null && prev.ResetsAtMinute == cur.ResetsAtMinute;
    }

    /// <summary>ΣΔweek / ΣΔ5h over consecutive samples where five_hour grew and neither window reset.</summary>
    private static double? FiveHourToWeekRatio(List<UsageHistorySample> samples)
    {
        double five = 0, week = 0;
        for (int i = 1; i < samples.Count; i++)
        {
            if (!samples[i - 1].Windows.TryGetValue(FiveHourKey, out UsageHistoryWindow? f0)
                || !samples[i].Windows.TryGetValue(FiveHourKey, out UsageHistoryWindow? f1)
                || !samples[i - 1].Windows.TryGetValue(WeekKey, out UsageHistoryWindow? w0)
                || !samples[i].Windows.TryGetValue(WeekKey, out UsageHistoryWindow? w1))
                continue;
            if (!TryDelta(f0, f1, out double df) || df <= Epsilon || !TryDelta(w0, w1, out double dw) || dw < 0)
                continue;
            five += df;
            week += dw;
        }
        return five > Epsilon ? week / five : null;
    }

    private static double? Median(List<double> values)
    {
        if (values.Count == 0)
            return null;
        values.Sort();
        int mid = values.Count / 2;
        return values.Count % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) / 2;
    }

    /// <summary>Prefix sums of message cost by time, for O(log n) range sums.</summary>
    private sealed class CostIndex
    {
        private readonly long[] _ticks;
        private readonly double[] _prefix;

        public CostIndex(IEnumerable<MessageCost> messages)
        {
            MessageCost[] sorted = messages.OrderBy(m => m.Timestamp).ToArray();
            _ticks = sorted.Select(m => m.Timestamp.UtcTicks).ToArray();
            _prefix = new double[sorted.Length + 1];
            for (int i = 0; i < sorted.Length; i++)
                _prefix[i + 1] = _prefix[i] + (sorted[i].CostUsd ?? 0);
        }

        /// <summary>Cost of the messages with a time in (<paramref name="after"/>, <paramref name="upTo"/>].</summary>
        public double Sum(DateTimeOffset after, DateTimeOffset upTo) => _prefix[CountUpTo(upTo)] - _prefix[CountUpTo(after)];

        private int CountUpTo(DateTimeOffset t)
        {
            long ticks = t.UtcTicks;
            int lo = 0, hi = _ticks.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (_ticks[mid] <= ticks)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            return lo;
        }
    }
}
