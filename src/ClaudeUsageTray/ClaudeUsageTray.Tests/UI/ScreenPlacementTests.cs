using System.Windows;
using ClaudeUsageTray.UI.Helpers;

namespace ClaudeUsageTray.Tests.UI;

public class ScreenPlacementTests
{
    private const double Band = 40, Inset = 40;
    // Primary 1920x1080 (taskbar 40 px) and a secondary 1280x1024 to its right, 400 px lower: a gap above the secondary.
    private static readonly Rect Primary = new(0, 0, 1920, 1040);
    private static readonly Rect Secondary = new(1920, 400, 1280, 984);
    private static readonly Rect[] Both = [Primary, Secondary];

    [Fact]
    public void OffAllMonitors_MovesIntoNearestWorkArea()
    {
        Rect window = new(-3000, 100, 400, 200);
        Rect? target = ScreenPlacement.Target(window, window, [Primary], Band, Inset);
        Assert.Equal(new Rect(0, 100, 400, 200), target);
    }

    [Fact]
    public void InGapBetweenMisalignedMonitors_IsRelocated()
    {
        Rect window = new(2200, 50, 400, 200); // right of the primary, above the secondary: inside the bounding box only
        Assert.False(ScreenPlacement.IsVisible(window, Both, Band, Inset));
        Rect? target = ScreenPlacement.Target(window, window, Both, Band, Inset);
        Assert.Equal(new Rect(2200, 400, 400, 200), target);
    }

    [Fact]
    public void PartiallyVisibleTopStrip_IsKept()
    {
        Rect window = new(1800, 100, 400, 200); // mostly off the right edge of the primary, top strip still on it
        Assert.True(ScreenPlacement.IsVisible(window, [Primary], Band, Inset));
        Assert.Null(ScreenPlacement.Target(window, window, [Primary], Band, Inset));
    }

    [Fact]
    public void OnlyInsetEdgeVisible_IsNotEnough()
    {
        Rect window = new(1900, 100, 400, 200); // 20 px over the primary, less than the inset
        Assert.False(ScreenPlacement.IsVisible(window, [Primary], Band, Inset));
    }

    [Fact]
    public void BiggerThanWorkArea_IsShrunk()
    {
        Rect window = new(5000, 0, 3000, 2000);
        Rect? target = ScreenPlacement.Target(window, window, [Primary], Band, Inset);
        Assert.Equal(Primary, target);
    }

    [Fact]
    public void PreferredVisibleAgain_IsRestored()
    {
        Rect preferred = new(2500, 600, 400, 200); // on the secondary
        Rect? whileUnplugged = ScreenPlacement.Target(preferred, preferred, [Primary], Band, Inset);
        Assert.Equal(new Rect(1520, 600, 400, 200), whileUnplugged);

        Rect? replugged = ScreenPlacement.Target(whileUnplugged!.Value, preferred, Both, Band, Inset);
        Assert.Equal(preferred, replugged);
    }

    [Fact]
    public void PreferredStillMissing_LeavesVisibleWindowAlone()
    {
        Rect preferred = new(2500, 600, 400, 200);
        Rect current = new(1520, 600, 400, 200);
        Assert.Null(ScreenPlacement.Target(current, preferred, [Primary], Band, Inset));
    }

    [Fact]
    public void PreferredSizeDiffersFromCurrent_RestoresPreferredSize()
    {
        Rect current = new(1520, 600, 300, 150); // shrunk while the secondary was gone
        Rect preferred = new(2500, 600, 600, 300);
        Assert.Equal(preferred, ScreenPlacement.Target(current, preferred, Both, Band, Inset));
    }

    [Fact]
    public void NoWorkAreas_LeavesWindowAlone()
    {
        Rect window = new(100, 100, 400, 200);
        Assert.False(ScreenPlacement.IsVisible(window, [], Band, Inset));
        Assert.Null(ScreenPlacement.Target(window, window, [], Band, Inset));
        Assert.Null(ScreenPlacement.Target(window, Rect.Empty, [], Band, Inset));
    }
}
