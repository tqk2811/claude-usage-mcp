using System.Text.Json.Nodes;
using ClaudeUsageTray.Usage;
using ClaudeUsageTray.Usage.Models;

namespace ClaudeUsageTray.Tests.Usage;

public class UsageFormatterTests
{
    private const string SampleLimits = """
        "limits": [
          {"kind":"session","group":"session","percent":6,"severity":"normal","resets_at":"2026-12-05T01:10:00.404524+00:00","scope":null,"is_active":false,"percent_precise":5.4},
          {"kind":"weekly_all","group":"weekly","percent":18,"severity":"normal","resets_at":"2026-12-09T13:00:00.404550+00:00","scope":null,"is_active":true,"percent_precise":17.6},
          {"kind":"weekly_scoped","group":"weekly","percent":0,"severity":"normal","resets_at":"2026-12-09T13:00:00+00:00","scope":{"model":{"id":null,"display_name":"Fable"},"surface":null},"is_active":false,"percent_precise":0}
        ],
        "weekly_scoped_shares":[{"limit_index":2,"used_percent_of_weekly":0,"allowance_percent_of_weekly":50}]
        """;

    private static List<UsageWindow> Parse(string json) => UsageFormatter.Summarize(JsonNode.Parse(json)!.AsObject());

    [Fact]
    public void Summarize_Sample_AddsFableWeeklyWindowAfterTopLevelWindows()
    {
        List<UsageWindow> windows = Parse($$"""
            {
              "five_hour": {"utilization": 5.0, "resets_at": "2026-12-05T01:10:00.404524+00:00"},
              "seven_day": {"utilization": 18.0, "resets_at": "2026-12-09T13:00:00.404550+00:00"},
              "seven_day_opus": null,
              "seven_day_sonnet": null,
              {{SampleLimits}}
            }
            """);
        Assert.Equal(["five_hour", "seven_day", "weekly_fable"], windows.Select(w => w.Key));
        UsageWindow fable = windows[2];
        Assert.Equal(UsageFormatter.FableWeeklyKey, fable.Key);
        Assert.Equal("Weekly (Fable)", fable.Label);
        Assert.Equal(0, fable.UtilizationPercent);
        Assert.Equal("2026-12-09T13:00:00+00:00", fable.ResetsAtRaw);
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 13, 0, 0, TimeSpan.Zero), fable.ResetsAt);
    }

    [Fact]
    public void Summarize_PrefersPercentPrecise_FallsBackToPercent()
    {
        List<UsageWindow> windows = Parse("""
            {"limits": [
              {"kind":"weekly_scoped","percent":43,"percent_precise":42.5,"scope":{"model":{"display_name":"Fable"}}},
              {"kind":"weekly_scoped","percent":7,"scope":{"model":{"display_name":"Big Model 2"}}}
            ]}
            """);
        Assert.Equal(["weekly_fable", "weekly_big_model_2"], windows.Select(w => w.Key));
        Assert.Equal(42.5, windows[0].UtilizationPercent);
        Assert.Equal(7, windows[1].UtilizationPercent);
        Assert.Null(windows[1].ResetsAt);
    }

    [Theory]
    [InlineData("""{"five_hour": {"utilization": 1}, "limits": null}""")]
    [InlineData("""{"five_hour": {"utilization": 1}}""")]
    [InlineData("""{"five_hour": {"utilization": 1}, "limits": {}}""")]
    public void Summarize_MissingOrNullLimits_KeepsTopLevelWindows(string json)
        => Assert.Equal(["five_hour"], Parse(json).Select(w => w.Key));

    [Fact]
    public void Summarize_IgnoresEntriesWithoutModelScope()
    {
        List<UsageWindow> windows = Parse("""
            {"limits": [
              {"kind":"weekly_scoped","percent":5,"scope":null},
              {"kind":"weekly_scoped","percent":5,"scope":{"model":null,"surface":"x"}},
              {"kind":"weekly_scoped","percent":5,"scope":{"model":{"id":null,"display_name":null}}},
              {"kind":"weekly_all","percent":5,"scope":{"model":{"display_name":"Fable"}}},
              null
            ]}
            """);
        Assert.Empty(windows);
    }
}
