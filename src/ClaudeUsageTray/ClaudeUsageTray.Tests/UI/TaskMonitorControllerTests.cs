using ClaudeUsageTray.UI;

namespace ClaudeUsageTray.Tests.UI;

public class TaskMonitorControllerTests
{
    [Theory]
    [InlineData(false, 0, true)]
    [InlineData(false, 3, true)]
    [InlineData(true, 0, false)]
    [InlineData(true, 1, true)]
    public void ShouldShow_HidesOnlyWhenAutoHideAndNoSession(bool autoHide, int sessions, bool expected)
        => Assert.Equal(expected, TaskMonitorController.ShouldShow(autoHide, sessions));
}
