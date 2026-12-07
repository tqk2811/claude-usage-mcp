using System.Collections;
using System.Globalization;
using System.Resources;
using ClaudeUsageTray.Config.Enums;
using ClaudeUsageTray.Localization;
using ClaudeUsageTray.Tasks.Enums;
using ClaudeUsageTray.Tasks.Models;
using ClaudeUsageTray.UI.Helpers;
using ClaudeUsageTray.UI.ViewModels;

namespace ClaudeUsageTray.Tests.UI;

public class TaskMonitorTextTests
{
    private static readonly ResourceManager _resources = new("ClaudeUsageTray.Localization.Strings", typeof(LocalizationManager).Assembly);

    /// <summary>Strings of exactly one culture, without falling back to the neutral (English) resources.</summary>
    private static Dictionary<string, string> Strings(string culture)
    {
        ResourceSet set = _resources.GetResourceSet(culture == "en" ? CultureInfo.InvariantCulture : new CultureInfo(culture), true, false)!;
        return set.Cast<DictionaryEntry>().ToDictionary(x => (string)x.Key, x => (string)x.Value!);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("vi")]
    public void EveryTaskKind_HasLabel(string culture)
    {
        Dictionary<string, string> strings = Strings(culture);
        foreach (TaskKind kind in Enum.GetValues<TaskKind>())
            Assert.False(string.IsNullOrWhiteSpace(strings.GetValueOrDefault(TaskKindText.ResourceKey(kind))), $"{culture}: {kind}");
    }

    [Theory]
    [InlineData("en")]
    [InlineData("vi")]
    public void EveryMainSessionState_HasLabel(string culture)
    {
        Dictionary<string, string> strings = Strings(culture);
        foreach (MainSessionState state in Enum.GetValues<MainSessionState>())
            Assert.False(string.IsNullOrWhiteSpace(strings.GetValueOrDefault(MainSessionStateText.ResourceKey(state))), $"{culture}: {state}");
    }

    [Fact]
    public void VietnameseResources_HaveEveryEnglishKey()
        => Assert.Empty(Strings("en").Keys.Except(Strings("vi").Keys));

    [Theory]
    [InlineData(0, "0s")]
    [InlineData(59.9, "59s")]
    [InlineData(60, "1:00")]
    [InlineData(185, "3:05")]
    [InlineData(3723, "1:02:03")]
    [InlineData(-5, "0s")]
    public void ElapsedFormatter_Formats(double seconds, string expected)
        => Assert.Equal(expected, ElapsedFormatter.Format(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData(0, "0")]
    [InlineData(950, "950")]
    [InlineData(1000, "1.0k")]
    [InlineData(84_249, "84.2k")]
    [InlineData(999_949, "999.9k")]
    [InlineData(999_950, "1.0M")]
    [InlineData(1_234_567, "1.2M")]
    [InlineData(-5, "0")]
    public void TokenCountFormatter_Formats(long tokens, string expected)
        => Assert.Equal(expected, TokenCountFormatter.Format(tokens));

    [Theory]
    [InlineData(AgentActivitySource.TextOrTool, "Read A.cs")]
    [InlineData(AgentActivitySource.TextOnly, "Looking at A")]
    public void AgentActivityText_SelectsBySource(AgentActivitySource source, string expected)
    {
        RunningTask task = new()
        {
            Id = "a", Kind = TaskKind.Subagent, Description = "d", StartedAt = DateTimeOffset.UnixEpoch,
            LastActivity = "Read A.cs", LastText = "Looking at A",
        };
        Assert.Equal(expected, AgentActivityText.Select(task, source));
    }

    [Theory]
    [InlineData(MainSessionState.Running)]
    [InlineData(MainSessionState.Waiting)]
    [InlineData(MainSessionState.AwaitingUser)]
    [InlineData(MainSessionState.Unknown)]
    public void SessionItem_ShowsMainActivityInEveryState(MainSessionState state)
    {
        ClaudeSession session = new()
        {
            SessionId = "s", LastActivity = DateTimeOffset.UnixEpoch, Tasks = [], MainState = state,
            MainActivity = "Read A.cs", MainActivityText = "Looking at A",
        };
        SessionItem item = new(session, DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc);
        Assert.True(item.HasMainActivity);
        Assert.Equal("Read A.cs", item.MainActivity);
        SessionItem textOnly = new(session, DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc, AgentActivitySource.TextOnly);
        Assert.Equal("Looking at A", textOnly.MainActivity);
    }

    [Theory]
    [InlineData("claude-opus-5-5", "opus-5-5")]
    [InlineData("Claude-Sonnet-5-5", "Sonnet-5-5")]
    [InlineData("opus", "opus")]
    [InlineData("claude-", "claude-")]
    [InlineData(null, "")]
    [InlineData("  ", "")]
    public void ModelNameFormatter_StripsClaudePrefix(string? model, string expected)
        => Assert.Equal(expected, ModelNameFormatter.Short(model));

    [Theory]
    [InlineData(12, 12, 11, 72)]
    [InlineData(24, 24, 22, 144)]
    [InlineData(3, 9, 8.25, 54)]
    [InlineData(double.NaN, 12, 11, 72)]
    public void TaskMonitorFontSizes_KeepDefaultRatios(double size, double expectedBase, double expectedSmall, double expectedKind)
    {
        Assert.Equal(expectedBase, TaskMonitorFontSizes.Base(size), 6);
        Assert.Equal(expectedSmall, TaskMonitorFontSizes.Small(size), 6);
        Assert.Equal(expectedKind, TaskMonitorFontSizes.KindColumnWidth(size), 6);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("vi")]
    public void CronLabels_Exist(string culture)
    {
        Dictionary<string, string> strings = Strings(culture);
        Assert.False(string.IsNullOrWhiteSpace(strings.GetValueOrDefault("TaskMonitorCrons")));
        Assert.False(string.IsNullOrWhiteSpace(strings.GetValueOrDefault("TaskMonitorCronsTip")));
    }

    [Fact]
    public void CronNextRun_IsLocalTimeTodayDateOtherwiseEmptyWhenPassed()
    {
        TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("plus7", TimeSpan.FromHours(7), "plus7", "plus7");
        DateTimeOffset now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero); // 17:00 local
        Assert.Equal("18:30", CronText.FormatNextRun(now.AddMinutes(90), now, zone));
        Assert.Equal("03/12 01:00", CronText.FormatNextRun(now.AddHours(8), now, zone));
        Assert.Equal("", CronText.FormatNextRun(now, now, zone));
    }

    [Fact]
    public void CronPrompt_IsOneLineAndCut()
    {
        Assert.Equal("a b c", CronText.OneLine("  a\r\n b\t c "));
        Assert.Equal("", CronText.OneLine(null));
        string cut = CronText.OneLine(new string('x', CronText.MaxPromptLength + 5));
        Assert.Equal(CronText.MaxPromptLength + 1, cut.Length);
        Assert.EndsWith("\u2026", cut);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("  ", false)]
    [InlineData("My title", true)]
    public void SessionItem_MainText_AppendsTitleWhenKnown(string? title, bool shown)
    {
        ClaudeSession session = new()
        {
            SessionId = "s", LastActivity = DateTimeOffset.UnixEpoch, Tasks = [], MainState = MainSessionState.Waiting, Title = title,
        };
        string label = LocalizationManager.Instance[MainSessionStateText.ResourceKey(MainSessionState.Waiting)];
        SessionItem item = new(session, DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc);
        Assert.Equal(shown ? label + " · My title" : label, item.MainText);
    }
}
