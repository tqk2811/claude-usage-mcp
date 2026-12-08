using ClaudeUsageTray.Config;
using ClaudeUsageTray.Config.Enums;
using ClaudeUsageTray.Config.Models;

namespace ClaudeUsageTray.Tests.Config;

public sealed class AppConfigTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cut-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private AppConfig NewConfig()
    {
        AppConfig config = new(Path.Combine(_dir, "config.json"));
        config.Load();
        return config;
    }

    [Fact]
    public void Defaults_AreOpaqueEnoughAndNotClickThrough()
    {
        AppConfig config = NewConfig();
        Assert.Equal(0.85, config.Current.TaskMonitorBackgroundOpacity);
        Assert.Equal(1.0, config.Current.TaskMonitorTextOpacity);
        Assert.Equal(12, config.Current.TaskMonitorFontSize);
        Assert.False(config.Current.TaskMonitorClickThrough);
        Assert.False(config.Current.TaskMonitorAutoHide);
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(-1.0, 0.0)]
    [InlineData(0.1, 0.1)]
    [InlineData(0.5, 0.5)]
    [InlineData(2.0, 1.0)]
    [InlineData(double.NaN, 0.85)]
    public void Update_ClampsTaskMonitorBackgroundOpacity(double value, double expected)
    {
        AppConfig config = NewConfig();
        config.Update(c => c with { TaskMonitorBackgroundOpacity = value });
        Assert.Equal(expected, config.Current.TaskMonitorBackgroundOpacity);
    }

    [Theory]
    [InlineData(0.0, 0.3)]
    [InlineData(0.1, 0.3)]
    [InlineData(0.5, 0.5)]
    [InlineData(2.0, 1.0)]
    [InlineData(double.NaN, 1.0)]
    public void Update_ClampsTaskMonitorTextOpacity(double value, double expected)
    {
        AppConfig config = NewConfig();
        config.Update(c => c with { TaskMonitorTextOpacity = value });
        Assert.Equal(expected, config.Current.TaskMonitorTextOpacity);
    }

    [Theory]
    [InlineData(5.0, 9.0)]
    [InlineData(9.0, 9.0)]
    [InlineData(16.0, 16.0)]
    [InlineData(40.0, 24.0)]
    [InlineData(double.NaN, 12.0)]
    public void Update_ClampsTaskMonitorFontSize(double value, double expected)
    {
        AppConfig config = NewConfig();
        config.Update(c => c with { TaskMonitorFontSize = value });
        Assert.Equal(expected, config.Current.TaskMonitorFontSize);
    }

    [Theory]
    [InlineData("#1b2a4a", "#1B2A4A")]
    [InlineData("1B2A4A", "#1B2A4A")]
    [InlineData("#12", "#202020")]
    [InlineData("blue", "#202020")]
    [InlineData("", "#202020")]
    [InlineData(null, "#202020")]
    public void Update_NormalizesTaskMonitorBackgroundColor(string? value, string expected)
    {
        AppConfig config = NewConfig();
        config.Update(c => c with { TaskMonitorBackgroundColor = value! });
        Assert.Equal(expected, config.Current.TaskMonitorBackgroundColor);
    }

    [Fact]
    public void TaskMonitorBackground_DefaultsToThemeMode_AndSurvivesReload()
    {
        AppConfig config = NewConfig();
        Assert.Equal(TaskMonitorBackgroundMode.Theme, config.Current.TaskMonitorBackgroundMode);
        Assert.Equal("#202020", config.Current.TaskMonitorBackgroundColor);
        config.Update(c => c with { TaskMonitorBackgroundMode = TaskMonitorBackgroundMode.Custom, TaskMonitorBackgroundColor = "#5a1f24" });
        ConfigData reloaded = NewConfig().Current;
        Assert.Equal(TaskMonitorBackgroundMode.Custom, reloaded.TaskMonitorBackgroundMode);
        Assert.Equal("#5A1F24", reloaded.TaskMonitorBackgroundColor);
    }

    [Fact]
    public void TaskMonitorBackgroundColor_IsKeptWhenModeSwitchesBackToTheme()
    {
        AppConfig config = NewConfig();
        config.Update(c => c with { TaskMonitorBackgroundMode = TaskMonitorBackgroundMode.Custom, TaskMonitorBackgroundColor = "#1B2A4A" });
        config.Update(c => c with { TaskMonitorBackgroundMode = TaskMonitorBackgroundMode.Theme });
        Assert.Equal("#1B2A4A", NewConfig().Current.TaskMonitorBackgroundColor);
    }

    [Fact]
    public void Update_UnknownBackgroundMode_BecomesTheme()
    {
        AppConfig config = NewConfig();
        config.Update(c => c with { TaskMonitorBackgroundMode = (TaskMonitorBackgroundMode)99 });
        Assert.Equal(TaskMonitorBackgroundMode.Theme, config.Current.TaskMonitorBackgroundMode);
    }

    [Theory]
    [InlineData("#ff8800", "#FF8800")]
    [InlineData("00ff00", "#00FF00")]
    [InlineData("#12", "#FFFFFF")]
    [InlineData("red", "#FFFFFF")]
    [InlineData(null, "#FFFFFF")]
    public void Update_NormalizesTaskMonitorTextColor(string? value, string expected)
    {
        AppConfig config = NewConfig();
        config.Update(c => c with { TaskMonitorTextColor = value! });
        Assert.Equal(expected, config.Current.TaskMonitorTextColor);
    }

    [Fact]
    public void TaskMonitorText_DefaultsToAutoMode_AndSurvivesReload()
    {
        AppConfig config = NewConfig();
        Assert.Equal(TaskMonitorTextMode.Auto, config.Current.TaskMonitorTextMode);
        Assert.Equal("#FFFFFF", config.Current.TaskMonitorTextColor);
        config.Update(c => c with { TaskMonitorTextMode = TaskMonitorTextMode.Custom, TaskMonitorTextColor = "#ffcc00" });
        AppConfig reloaded = NewConfig();
        Assert.Equal(TaskMonitorTextMode.Custom, reloaded.Current.TaskMonitorTextMode);
        Assert.Equal("#FFCC00", reloaded.Current.TaskMonitorTextColor);
    }

    [Fact]
    public void TaskMonitorTextColor_IsKeptWhenModeSwitchesBackToAuto()
    {
        AppConfig config = NewConfig();
        config.Update(c => c with { TaskMonitorTextMode = TaskMonitorTextMode.Custom, TaskMonitorTextColor = "#1B2A4A" });
        config.Update(c => c with { TaskMonitorTextMode = TaskMonitorTextMode.Auto });
        Assert.Equal("#1B2A4A", NewConfig().Current.TaskMonitorTextColor);
    }

    [Fact]
    public void AgentActivitySource_DefaultsToTextOrTool_AndSurvivesReload()
    {
        AppConfig config = NewConfig();
        Assert.Equal(AgentActivitySource.TextOrTool, config.Current.AgentActivitySource);
        config.Update(c => c with { AgentActivitySource = AgentActivitySource.TextOnly });
        Assert.Equal(AgentActivitySource.TextOnly, NewConfig().Current.AgentActivitySource);
    }

    [Fact]
    public void Update_UnknownAgentActivitySource_BecomesTextOrTool()
    {
        AppConfig config = NewConfig();
        config.Update(c => c with { AgentActivitySource = (AgentActivitySource)99 });
        Assert.Equal(AgentActivitySource.TextOrTool, config.Current.AgentActivitySource);
    }

    [Fact]
    public void Update_UnknownTextMode_BecomesAuto()
    {
        AppConfig config = NewConfig();
        config.Update(c => c with { TaskMonitorTextMode = (TaskMonitorTextMode)99 });
        Assert.Equal(TaskMonitorTextMode.Auto, config.Current.TaskMonitorTextMode);
    }

    [Fact]
    public void Load_LegacyTaskMonitorOpacityKey_BecomesBackgroundOpacity_AndIsNotWrittenBack()
    {
        AppConfig config = NewConfig();
        Directory.CreateDirectory(Path.GetDirectoryName(config.FilePath)!);
        File.WriteAllText(config.FilePath, "{ \"TaskMonitorOpacity\": 0.6 }");
        config.Load();
        Assert.Equal(0.6, config.Current.TaskMonitorBackgroundOpacity);
        Assert.Equal(1.0, config.Current.TaskMonitorTextOpacity);

        config.Update(c => c with { TaskMonitorTextOpacity = 0.5 });
        Assert.DoesNotContain("\"TaskMonitorOpacity\"", File.ReadAllText(config.FilePath));
        AppConfig reloaded = new(config.FilePath);
        reloaded.Load();
        Assert.Equal(0.6, reloaded.Current.TaskMonitorBackgroundOpacity);
    }

    [Fact]
    public void UsageAndTasksToolSwitches_MissingKeysAreTrue_AndOffSurvivesReload()
    {
        AppConfig config = NewConfig();
        Directory.CreateDirectory(_dir);
        File.WriteAllText(config.FilePath, "{\"McpPort\":52417}");
        config.Load();
        Assert.True(config.Current.UsageEnabled);
        Assert.True(config.Current.McpTasksToolEnabled);
        Assert.True(config.Current.TaskDiscoveryEnabled);

        config.Update(c => c with { UsageEnabled = false, McpTasksToolEnabled = false, TaskDiscoveryEnabled = false });
        AppConfig reloaded = new(config.FilePath);
        reloaded.Load();
        Assert.False(reloaded.Current.UsageEnabled);
        Assert.False(reloaded.Current.McpTasksToolEnabled);
        Assert.False(reloaded.Current.TaskDiscoveryEnabled);
    }

    [Fact]
    public void OverlaySettings_SurviveReload_AndMissingKeysGetDefaults()
    {
        AppConfig config = NewConfig();
        config.Update(c => c with { TaskMonitorBackgroundOpacity = 0.6, TaskMonitorTextOpacity = 0.7, TaskMonitorClickThrough = true, TaskMonitorAutoHide = true, TaskMonitorFontSize = 16 });
        AppConfig reloaded = new(config.FilePath);
        reloaded.Load();
        Assert.Equal(16, reloaded.Current.TaskMonitorFontSize);
        Assert.Equal(0.6, reloaded.Current.TaskMonitorBackgroundOpacity);
        Assert.Equal(0.7, reloaded.Current.TaskMonitorTextOpacity);
        Assert.True(reloaded.Current.TaskMonitorClickThrough);
        Assert.True(reloaded.Current.TaskMonitorAutoHide);

        File.WriteAllText(config.FilePath, "{}");
        reloaded.Load();
        Assert.Equal(ConfigData.DefaultTaskMonitorBackgroundOpacity, reloaded.Current.TaskMonitorBackgroundOpacity);
        Assert.Equal(ConfigData.DefaultTaskMonitorTextOpacity, reloaded.Current.TaskMonitorTextOpacity);
        Assert.Equal(ConfigData.DefaultTaskMonitorFontSize, reloaded.Current.TaskMonitorFontSize);
    }

    [Theory]
    [InlineData(100.0, 50.0, 220.0, 80.0)]
    [InlineData(500.0, 300.0, 500.0, 300.0)]
    [InlineData(double.NaN, double.PositiveInfinity, null, null)]
    public void Update_ClampsTaskMonitorSize(double width, double height, double? expectedWidth, double? expectedHeight)
    {
        AppConfig config = NewConfig();
        config.Update(c => c with { TaskMonitorWidth = width, TaskMonitorHeight = height });
        Assert.Equal(expectedWidth, config.Current.TaskMonitorWidth);
        Assert.Equal(expectedHeight, config.Current.TaskMonitorHeight);
    }

    [Fact]
    public void TaskMonitorSize_DefaultsToNull_AndSurvivesReload()
    {
        AppConfig config = NewConfig();
        Assert.Null(config.Current.TaskMonitorWidth);
        config.Update(c => c with { TaskMonitorWidth = 400, TaskMonitorHeight = 250 });
        AppConfig reloaded = new(config.FilePath);
        reloaded.Load();
        Assert.Equal(400, reloaded.Current.TaskMonitorWidth);
        Assert.Equal(250, reloaded.Current.TaskMonitorHeight);
    }

    [Fact]
    public void FableIcon_HiddenByDefault_MissingOrNullKeyGetsDefault_AndSurvivesReload()
    {
        AppConfig config = NewConfig();
        Assert.Equal(IconSettings.CreateFableDefault(), config.Current.Fable);
        Assert.False(config.Current.Fable.Visible);

        config.Update(c => c with { Fable = c.Fable with { Visible = true, LowThreshold = 30, HighThreshold = 10 } });
        Assert.Equal(30, config.Current.Fable.HighThreshold); // clamped to low, like the other icons
        AppConfig reloaded = new(config.FilePath);
        reloaded.Load();
        Assert.True(reloaded.Current.Fable.Visible);

        File.WriteAllText(config.FilePath, "{ \"Fable\": null }");
        reloaded.Load();
        Assert.Equal(IconSettings.CreateFableDefault(), reloaded.Current.Fable);
    }

    [Theory]
    [InlineData("{}", "Session,Weekly,Fable")]
    [InlineData("{ \"IconOrder\": \"SessionFirst\" }", "Session,Weekly,Fable")]
    [InlineData("{ \"IconOrder\": \"WeeklyFirst\" }", "Weekly,Session,Fable")]
    [InlineData("{ \"IconOrder\": \"Bogus\" }", "Session,Weekly,Fable")]
    [InlineData("{ \"IconOrder\": null }", "Session,Weekly,Fable")]
    [InlineData("{ \"IconOrder\": [\"Fable\", \"Weekly\", \"Session\"] }", "Fable,Weekly,Session")]
    [InlineData("{ \"IconOrder\": [\"fable\", \"Fable\", \"Nope\", 3, \"2\", null] }", "Fable,Session,Weekly")]
    [InlineData("{ \"IconOrder\": [\"Weekly\"] }", "Weekly,Session,Fable")]
    public void Load_IconOrder_MigratesOldEnumAndNormalises(string json, string expected)
    {
        AppConfig config = NewConfig();
        Directory.CreateDirectory(_dir);
        File.WriteAllText(config.FilePath, json);
        config.Load();
        Assert.Equal(expected, string.Join(',', config.Current.IconOrder));
        Assert.Equal(expected, string.Join(',', config.Current.IconKindOrder));
    }

    [Fact]
    public void IconOrder_IsSavedAsArray_AndSurvivesReload()
    {
        AppConfig config = NewConfig();
        config.Update(c => c with { IconOrder = ["Fable", "Session", "Session"] });
        Assert.Equal(["Fable", "Session", "Weekly"], config.Current.IconOrder);
        Assert.Contains("\"Fable\",", File.ReadAllText(config.FilePath));
        AppConfig reloaded = new(config.FilePath);
        reloaded.Load();
        Assert.Equal(["Fable", "Session", "Weekly"], reloaded.Current.IconOrder);
    }

    [Fact]
    public void Update_UnchangedSettings_DoesNotSaveOrRaiseChanged()
    {
        AppConfig config = NewConfig();
        config.Update(c => c with { RefreshSeconds = 120 });
        DateTime written = File.GetLastWriteTimeUtc(config.FilePath);
        File.SetLastWriteTimeUtc(config.FilePath, written.AddHours(-1));
        DateTime marker = File.GetLastWriteTimeUtc(config.FilePath);
        int raised = 0;
        config.Changed += (_, _) => raised++;

        config.Update(c => c);
        config.Update(c => c with { IconOrder = c.IconOrder.ToArray() });

        Assert.Equal(0, raised);
        Assert.Equal(marker, File.GetLastWriteTimeUtc(config.FilePath));
    }
}
