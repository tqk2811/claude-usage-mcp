using ClaudeUsageTray.Usage;
using ClaudeUsageTray.Usage.Models;

namespace ClaudeUsageTray.Tests.Usage;

public class CostRatioCalculatorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ResetA = new(2026, 12, 1, 5, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ResetB = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Week = new(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);

    private static UsageHistoryWindow W(double u, DateTimeOffset reset) => new() { Utilization = u, ResetsAtMinute = reset };

    private static UsageHistorySample S(int minute, params (string Key, UsageHistoryWindow W)[] windows)
        => new() { Time = T0.AddMinutes(minute), Windows = windows.ToDictionary(x => x.Key, x => x.W) };

    private static MessageCost M(int minute, double usd, string model = "claude-opus-5-5")
        => new() { Timestamp = T0.AddMinutes(minute), Model = model, CostUsd = usd };

    private static WindowCostRatio Window(CostRatioReport r, string key) => r.Windows.Single(w => w.Key == key);

    [Fact]
    public void Calculate_AggregatesPairs_SkipsReset_CarriesZeroDeltaCost()
    {
        List<UsageHistorySample> history =
        [
            S(0, ("five_hour", W(10, ResetA))),
            S(10, ("five_hour", W(12, ResetA))),   // +2, cost 4 (minutes 1..10)
            S(20, ("five_hour", W(12, ResetA))),   // +0: merged into the next pair
            S(30, ("five_hour", W(13, ResetA))),   // +1, cost 51 (minutes 11..30)
            S(40, ("five_hour", W(1, ResetB))),    // reset: skipped
            S(50, ("five_hour", W(4, ResetB))),    // +3, cost 3
        ];
        List<MessageCost> messages =
        [
            M(0, 100),   // at t_prev of the first pair: excluded (interval is open on the left)
            M(5, 1), M(10, 3), M(15, 50), M(25, 1), M(35, 70), M(45, 3),
        ];
        WindowCostRatio w = Window(CostRatioCalculator.Calculate(history, messages), "five_hour");
        Assert.Equal(3, w.Samples);
        Assert.Equal(6, w.DeltaPercent, 9);
        Assert.Equal(58, w.Usd, 9);
        Assert.Equal(58.0 / 6, w.UsdPerPercent!.Value, 9);
        // Pairs with delta >= 2: ratios 2 and 1.
        Assert.Equal(1.5, w.MedianUsdPerPercent!.Value, 9);
        Assert.Equal(T0, w.From);
        Assert.Equal(T0.AddMinutes(50), w.To);
    }

    [Fact]
    public void Calculate_ModelScopedWindow_CountsOnlyThatFamily()
    {
        List<UsageHistorySample> history =
        [
            S(0, ("seven_day", W(1, Week)), ("weekly_fable", W(1, Week))),
            S(10, ("seven_day", W(2, Week)), ("weekly_fable", W(2, Week))),
        ];
        List<MessageCost> messages = [M(5, 1, "claude-fable-5-2"), M(6, 2, "claude-mythos-5"), M(7, 4, "claude-opus-5-5")];
        CostRatioReport r = CostRatioCalculator.Calculate(history, messages);
        Assert.Equal(7, Window(r, "seven_day").Usd, 9);
        Assert.Equal(3, Window(r, "weekly_fable").Usd, 9);
    }

    [Fact]
    public void Calculate_FiveHourToWeek_AndDerivedWeekly()
    {
        List<UsageHistorySample> history =
        [
            S(0, ("five_hour", W(0, ResetA)), ("seven_day", W(10, Week))),
            S(10, ("five_hour", W(50, ResetA)), ("seven_day", W(17, Week))),
            S(20, ("five_hour", W(100, ResetA)), ("seven_day", W(24, Week))),
        ];
        List<MessageCost> messages = [M(5, 100), M(15, 100)];
        CostRatioReport r = CostRatioCalculator.Calculate(history, messages);
        Assert.Equal(0.14, r.FiveHourToWeek!.Value, 9);
        Assert.Equal(2, Window(r, "five_hour").UsdPerPercent!.Value, 9);
        Assert.Equal(2 / 0.14, r.WeekUsdPerPercentViaFiveHour!.Value, 9);
        Assert.Equal(200.0 / 14, Window(r, "seven_day").UsdPerPercent!.Value, 9);
    }

    [Fact]
    public void Calculate_EmptyHistory_NoWindowsNoRatio()
    {
        CostRatioReport r = CostRatioCalculator.Calculate([], [M(1, 1)]);
        Assert.Empty(r.Windows);
        Assert.Null(r.FiveHourToWeek);
        Assert.Null(r.WeekUsdPerPercentViaFiveHour);
    }
}
