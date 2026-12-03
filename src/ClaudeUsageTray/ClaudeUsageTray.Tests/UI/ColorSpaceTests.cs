using ClaudeUsageTray.UI.Helpers;

namespace ClaudeUsageTray.Tests.UI;

public class ColorSpaceTests
{
    [Theory]
    [InlineData(255, 0, 0, 0)]
    [InlineData(0, 255, 0, 120)]
    [InlineData(0, 0, 255, 240)]
    [InlineData(255, 255, 0, 60)]
    [InlineData(0, 255, 255, 180)]
    [InlineData(255, 0, 255, 300)]
    public void Primaries_HaveExpectedHue(int r, int g, int b, double hue)
    {
        ColorSpace.RgbToHsv((byte)r, (byte)g, (byte)b, 77, out double h, out double s, out double v);
        Assert.Equal(hue, h, 6);
        Assert.Equal(1, s, 6);
        Assert.Equal(1, v, 6);
        ColorSpace.HsvToRgb(hue, 1, 1, out byte pr, out byte pg, out byte pb);
        Assert.Equal((r, g, b), ((int)pr, (int)pg, (int)pb));
    }

    [Theory]
    [InlineData(0, 0, 0, 0.0)]
    [InlineData(128, 128, 128, 0.5019607843)]
    [InlineData(255, 255, 255, 1.0)]
    public void Gray_KeepsGivenHue(int r, int g, int b, double value)
    {
        ColorSpace.RgbToHsv((byte)r, (byte)g, (byte)b, 215, out double h, out double s, out double v);
        Assert.Equal(215, h);
        Assert.Equal(0, s);
        Assert.Equal(value, v, 6);
    }

    [Theory]
    [InlineData(27, 42, 74)]
    [InlineData(200, 100, 50)]
    [InlineData(1, 2, 3)]
    [InlineData(254, 253, 252)]
    [InlineData(90, 200, 180)]
    public void RoundTrip_WithinOnePerChannel(int r, int g, int b)
    {
        ColorSpace.RgbToHsv((byte)r, (byte)g, (byte)b, 0, out double h, out double s, out double v);
        ColorSpace.HsvToRgb(h, s, v, out byte pr, out byte pg, out byte pb);
        Assert.InRange(pr, r - 1, r + 1);
        Assert.InRange(pg, g - 1, g + 1);
        Assert.InRange(pb, b - 1, b + 1);
    }

    [Fact]
    public void HsvToRgb_WrapsHue()
    {
        ColorSpace.HsvToRgb(360, 1, 1, out byte r, out byte g, out byte b);
        Assert.Equal((255, 0, 0), ((int)r, (int)g, (int)b));
    }
}
