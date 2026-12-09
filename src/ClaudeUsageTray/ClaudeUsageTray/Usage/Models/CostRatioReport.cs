namespace ClaudeUsageTray.Usage.Models;

/// <summary>Output of <see cref="CostRatioCalculator.Calculate"/>.</summary>
public sealed class CostRatioReport
{
    /// <summary>One entry per window key seen in the history, in first-seen order.</summary>
    public required IReadOnlyList<WindowCostRatio> Windows { get; init; }

    /// <summary>Observed "1% of five_hour = x% of seven_day"; <c>null</c> without a pair where five_hour grew.</summary>
    public double? FiveHourToWeek { get; init; }

    /// <summary>five_hour's USD per 1% divided by <see cref="FiveHourToWeek"/>: USD per 1% of the week, from finer data.</summary>
    public double? WeekUsdPerPercentViaFiveHour { get; init; }
}
