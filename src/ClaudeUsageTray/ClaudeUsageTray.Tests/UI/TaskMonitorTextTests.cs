using System.Collections;
using System.Globalization;
using System.Resources;
using ClaudeUsageTray.Localization;
using ClaudeUsageTray.Tasks.Enums;
using ClaudeUsageTray.UI.Helpers;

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
}
