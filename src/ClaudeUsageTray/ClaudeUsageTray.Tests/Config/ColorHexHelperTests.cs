using ClaudeUsageTray.Config.Helpers;

namespace ClaudeUsageTray.Tests.Config;

public class ColorHexHelperTests
{
    [Fact]
    public void WithAlpha_ReplacesOnlyAlpha()
        => Assert.Equal(0x80123456u, ColorHexHelper.WithAlpha(0xFF123456, 0x80));

    [Fact]
    public void ApplyPickedRgb_KeepsAlpha()
        => Assert.Equal(0x40AABBCCu, ColorHexHelper.ApplyPickedRgb(0x40000000, 0xAA, 0xBB, 0xCC));

    [Fact]
    public void ApplyPickedRgb_FromTransparent_BecomesOpaque()
        => Assert.Equal(0xFF0A0B0Cu, ColorHexHelper.ApplyPickedRgb(0x00FFFFFF, 0x0A, 0x0B, 0x0C));
}
