using System.Runtime.ExceptionServices;
using System.Windows;
using ClaudeUsageTray.Config.Enums;
using ClaudeUsageTray.Tasks;
using ClaudeUsageTray.Tasks.Enums;
using ClaudeUsageTray.Tasks.Models;
using ClaudeUsageTray.Tests.Helpers;
using ClaudeUsageTray.UI;
using ClaudeUsageTray.UI.ViewModels;

namespace ClaudeUsageTray.Tests.UI;

public class TaskMonitorWindowTests
{
    private static void RunSta(Action action)
    {
        ExceptionDispatchInfo? error = null;
        Thread thread = new(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        error?.Throw();
    }

    [Fact]
    public void Window_BuildsAndLaysOutTasks_InBothThemes()
        => RunSta(() =>
        {
            ManualTimeProvider time = new();
            TaskRegistry registry = new(time);
            registry.Apply(new HookEvent { Kind = HookEventKind.Activity, SessionId = "s", Cwd = @"D:\work\proj" });
            registry.Apply(new HookEvent
            {
                Kind = HookEventKind.TaskStarted, SessionId = "s", TaskId = "a1", TaskKind = TaskKind.Subagent,
                Description = "review", Model = "claude-opus",
            });
            time.Advance(TimeSpan.FromSeconds(75));
            TaskMonitorViewModel viewModel = new(registry, time);
            Assert.False(viewModel.IsEmpty);
            SessionItem session = Assert.Single(viewModel.Sessions);
            Assert.Equal("proj", session.Name);
            Assert.Equal("1:15", Assert.Single(session.Tasks).Elapsed);

            foreach (ThemeMode theme in Enum.GetValues<ThemeMode>())
            {
                TaskMonitorWindow window = new(viewModel, theme, null, null, null, null, 0.85, false);
                Assert.Equal(340, window.Width);
                Assert.Equal(160, window.Height);
                FrameworkElement content = (FrameworkElement)window.Content;
                content.Measure(new Size(window.Width, window.Height));
                Assert.True(content.DesiredSize.Height > 0);
                Assert.True(content.DesiredSize.Height <= 160);
                window.CloseForGood();
            }
        });
}
