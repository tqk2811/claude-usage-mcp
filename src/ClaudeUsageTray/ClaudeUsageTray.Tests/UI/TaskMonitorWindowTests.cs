using System.Runtime.ExceptionServices;
using System.Windows;
using ClaudeUsageTray.Config.Enums;
using ClaudeUsageTray.Localization;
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
                TaskMonitorWindow window = new(viewModel, theme, null, null, null, null, 0.85, 1.0, false, null, null, false);
                Assert.Equal(340, window.Width);
                Assert.Equal(160, window.Height);
                FrameworkElement content = (FrameworkElement)window.Content;
                content.Measure(new Size(window.Width, window.Height));
                Assert.True(content.DesiredSize.Height > 0);
                Assert.True(content.DesiredSize.Height <= 160);
                window.CloseForGood();
            }
        });
    [Fact]
    public void SessionWithoutTasks_IsShown_WithMainSessionLine()
        => RunSta(() =>
        {
            ManualTimeProvider time = new();
            TaskRegistry registry = new(time);
            registry.Apply(new HookEvent { Kind = HookEventKind.Activity, SessionId = "u", Cwd = @"D:\work\a" });
            registry.Apply(new HookEvent { Kind = HookEventKind.PromptSubmitted, SessionId = "r", Cwd = @"D:\work\b" });
            time.Advance(TimeSpan.FromSeconds(65));
            TaskMonitorViewModel viewModel = new(registry, time);
            Assert.False(viewModel.IsEmpty);
            Assert.Equal(2, viewModel.Sessions.Count);

            SessionItem unknown = viewModel.Sessions[0];
            Assert.Equal(MainSessionState.Unknown, unknown.MainState);
            Assert.Equal(LocalizationManager.Instance["TaskMonitorMainUnknown"], unknown.MainText);
            Assert.False(unknown.HasMainElapsed);
            Assert.Equal("", unknown.MainElapsed);

            SessionItem running = viewModel.Sessions[1];
            Assert.Equal(LocalizationManager.Instance["TaskMonitorMainRunning"], running.MainText);
            Assert.Equal("1:05", running.MainElapsed);
            time.Advance(TimeSpan.FromSeconds(10));
            viewModel.Tick();
            Assert.Equal("1:15", running.MainElapsed);

            registry.Apply(new HookEvent { Kind = HookEventKind.Stop, SessionId = "r" });
            viewModel.Reload();
            Assert.Equal(LocalizationManager.Instance["TaskMonitorMainWaiting"], viewModel.Sessions[1].MainText);
            Assert.Equal("0s", viewModel.Sessions[1].MainElapsed);

            // Idle with a background task still running reads "paused".
            registry.Apply(new HookEvent { Kind = HookEventKind.TaskStarted, SessionId = "r", TaskId = "b1", TaskKind = TaskKind.Shell });
            registry.Apply(new HookEvent { Kind = HookEventKind.Stop, SessionId = "r" });
            viewModel.Reload();
            Assert.Equal(LocalizationManager.Instance["TaskMonitorMainPaused"], viewModel.Sessions[1].MainText);

            registry.Clear();
            viewModel.Reload();
            Assert.True(viewModel.IsEmpty);
        });
}
