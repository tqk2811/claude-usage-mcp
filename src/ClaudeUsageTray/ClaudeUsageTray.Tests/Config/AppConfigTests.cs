using ClaudeUsageTray.Config;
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
        Assert.Equal(0.85, config.Current.TaskMonitorOpacity);
        Assert.False(config.Current.TaskMonitorClickThrough);
        Assert.False(config.Current.TaskMonitorAutoHide);
    }

    [Theory]
    [InlineData(0.0, 0.3)]
    [InlineData(0.1, 0.3)]
    [InlineData(0.5, 0.5)]
    [InlineData(2.0, 1.0)]
    [InlineData(double.NaN, 0.85)]
    public void Update_ClampsTaskMonitorOpacity(double value, double expected)
    {
        AppConfig config = NewConfig();
        config.Update(c => c with { TaskMonitorOpacity = value });
        Assert.Equal(expected, config.Current.TaskMonitorOpacity);
    }

    [Fact]
    public void OverlaySettings_SurviveReload_AndMissingKeysGetDefaults()
    {
        AppConfig config = NewConfig();
        config.Update(c => c with { TaskMonitorOpacity = 0.6, TaskMonitorClickThrough = true, TaskMonitorAutoHide = true });
        AppConfig reloaded = new(config.FilePath);
        reloaded.Load();
        Assert.Equal(0.6, reloaded.Current.TaskMonitorOpacity);
        Assert.True(reloaded.Current.TaskMonitorClickThrough);
        Assert.True(reloaded.Current.TaskMonitorAutoHide);

        File.WriteAllText(config.FilePath, "{}");
        reloaded.Load();
        Assert.Equal(ConfigData.DefaultTaskMonitorOpacity, reloaded.Current.TaskMonitorOpacity);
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
}
