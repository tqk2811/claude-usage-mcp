using ClaudeUsageTray.UI.Helpers;

namespace ClaudeUsageTray.Tests.UI;

public class TaskMonitorColorsTests
{
    [Theory]
    [InlineData("#1B2A4A", 0x1B, 0x2A, 0x4A)]
    [InlineData("1b2a4a", 0x1B, 0x2A, 0x4A)]
    [InlineData("  #ffffff ", 255, 255, 255)]
    public void TryParse_AcceptsSixHexDigits(string text, int r, int g, int b)
    {
        Assert.True(TaskMonitorColors.TryParse(text, out byte pr, out byte pg, out byte pb));
        Assert.Equal((r, g, b), (pr, pg, pb));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("#FFF")]
    [InlineData("#GGGGGG")]
    [InlineData("#1234567")]
    [InlineData("red")]
    [InlineData("#+12345")]
    public void TryParse_RejectsOthers(string? text) => Assert.False(TaskMonitorColors.TryParse(text, out _, out _, out _));

    [Fact]
    public void Normalize_UppercasesAndAddsHash()
    {
        Assert.Equal("#AABBCC", TaskMonitorColors.Normalize("aabbcc"));
        Assert.Null(TaskMonitorColors.Normalize("nope"));
    }

    [Theory]
    [InlineData(0, 0, 0, true)]
    [InlineData(255, 255, 255, false)]
    [InlineData(0x1B, 0x2A, 0x4A, true)]
    [InlineData(0xFF, 0xF4, 0xB8, false)]
    [InlineData(0xCF, 0xE8, 0xFF, false)]
    [InlineData(0x5A, 0x1F, 0x24, true)]
    public void IsDark_FollowsLuminance(int r, int g, int b, bool dark)
        => Assert.Equal(dark, TaskMonitorColors.IsDark((byte)r, (byte)g, (byte)b));

    [Fact]
    public void RelativeLuminance_EndpointsAreZeroAndOne()
    {
        Assert.Equal(0.0, TaskMonitorColors.RelativeLuminance(0, 0, 0), 6);
        Assert.Equal(1.0, TaskMonitorColors.RelativeLuminance(255, 255, 255), 6);
    }

    [Fact]
    public void BorderFor_IsLighterOnDark_AndDarkerOnLight()
    {
        Assert.Equal("#1F1F1F", TaskMonitorColors.BorderFor(0, 0, 0));
        Assert.Equal("#E0E0E0", TaskMonitorColors.BorderFor(255, 255, 255));
        TaskMonitorColors.TryParse(TaskMonitorColors.BorderFor(0x1B, 0x2A, 0x4A), out byte r, out byte g, out byte b);
        Assert.True(r > 0x1B && g > 0x2A && b > 0x4A);
    }
}
