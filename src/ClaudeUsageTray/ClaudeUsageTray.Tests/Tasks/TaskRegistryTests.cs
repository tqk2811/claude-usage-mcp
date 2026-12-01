using ClaudeUsageTray.Tasks;
using ClaudeUsageTray.Tasks.Enums;
using ClaudeUsageTray.Tasks.Models;
using ClaudeUsageTray.Tests.Helpers;

namespace ClaudeUsageTray.Tests.Tasks;

public class TaskRegistryTests
{
    private readonly ManualTimeProvider _time = new();
    private readonly TaskRegistry _registry;
    private readonly HookEventParser _parser = new(null);
    private int _changes;

    public TaskRegistryTests()
    {
        _registry = new TaskRegistry(_time);
        _registry.Changed += (_, _) => _changes++;
    }

    private void ApplyFixture(int index) => _registry.Apply(_parser.Parse(Fixtures.HookBodies[index])!);

    private IReadOnlyList<RunningTask> Tasks(string sessionId = Fixtures.SessionId)
        => _registry.GetSnapshot().Single(x => x.SessionId == sessionId).Tasks;

    private static HookEvent Started(string session, string id, TaskKind kind = TaskKind.Shell) => new()
    {
        Kind = HookEventKind.TaskStarted,
        SessionId = session,
        TaskId = id,
        TaskKind = kind,
        Description = "d-" + id,
    };

    [Fact]
    public void RecordedSession_ShowsAndHidesTasksInOrder()
    {
        ApplyFixture(0); // bash bfecdayx2
        Assert.Equal(["bfecdayx2"], Tasks().Select(x => x.Id));

        ApplyFixture(1); // SubagentStart: not shown yet
        Assert.Single(Tasks());

        _time.Advance(TimeSpan.FromSeconds(1));
        ApplyFixture(2); // Agent async_launched
        RunningTask agent = Tasks().Single(x => x.Kind == TaskKind.Subagent);
        Assert.Equal("claude-haiku-5-5", agent.Model);
        Assert.Equal(_time.GetUtcNow() - TimeSpan.FromSeconds(1), agent.StartedAt); // from SubagentStart

        ApplyFixture(3); // bash bcvk2dqhy
        Assert.Equal(3, Tasks().Count);

        ApplyFixture(4); // TaskStop bcvk2dqhy
        Assert.DoesNotContain(Tasks(), x => x.Id == "bcvk2dqhy");

        ApplyFixture(5); // SubagentStop
        Assert.Equal(["bfecdayx2"], Tasks().Select(x => x.Id));

        ApplyFixture(6); // Stop: bfecdayx2 still running
        Assert.Single(Tasks());

        ApplyFixture(8); // Stop: empty list
        Assert.Empty(Tasks());

        ApplyFixture(9); // SessionEnd
        Assert.Empty(_registry.GetSnapshot());
    }

    [Fact]
    public void InternalSubagent_WithoutAgentToolCall_IsNeverShown()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.SubagentStarted, SessionId = "s", TaskId = "internal" });
        _registry.Apply(new HookEvent { Kind = HookEventKind.SubagentStopped, SessionId = "s", TaskId = "internal" });
        Assert.Empty(Tasks("s"));
    }

    [Fact]
    public void AgentToolCall_AfterSubagentAlreadyStopped_IsIgnored()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.SubagentStarted, SessionId = "s", TaskId = "a1" });
        _registry.Apply(new HookEvent { Kind = HookEventKind.SubagentStopped, SessionId = "s", TaskId = "a1" });
        _registry.Apply(Started("s", "a1", TaskKind.Subagent));
        Assert.Empty(Tasks("s"));
    }

    [Fact]
    public void Stop_RemovesOnlyMissingShellTasks()
    {
        _registry.Apply(Started("s", "sh1"));
        _registry.Apply(Started("s", "sh2"));
        _registry.Apply(Started("s", "a1", TaskKind.Subagent));
        _registry.Apply(Started("s", "w1", TaskKind.Workflow));
        _registry.Apply(new HookEvent { Kind = HookEventKind.Stop, SessionId = "s", BackgroundTasks = [new("sh2", "shell")] });
        Assert.Equal(["sh2", "a1", "w1"], Tasks("s").Select(x => x.Id));
    }

    [Fact]
    public void CompleteTask_RemovesTaskAndRaisesChanged()
    {
        _registry.Apply(Started("s", "sh1"));
        int before = _changes;
        _registry.CompleteTask("s", "sh1");
        Assert.Empty(Tasks("s"));
        Assert.Equal(before + 1, _changes);
        _registry.CompleteTask("s", "unknown");
        _registry.CompleteTask("nosession", "sh1");
        Assert.Equal(before + 1, _changes);
    }

    [Fact]
    public void DuplicateStart_IsIgnored()
    {
        _registry.Apply(Started("s", "sh1"));
        _registry.Apply(Started("s", "sh1"));
        Assert.Single(Tasks("s"));
    }

    [Fact]
    public void AnyEvent_CreatesSessionLazily_AndKeepsCwd()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.Activity, SessionId = "s", Cwd = @"C:\a", TranscriptPath = @"C:\t.jsonl" });
        _registry.Apply(new HookEvent { Kind = HookEventKind.Activity, SessionId = "s" });
        ClaudeSession session = Assert.Single(_registry.GetSnapshot());
        Assert.Equal(@"C:\a", session.Cwd);
        Assert.Equal(@"C:\t.jsonl", session.TranscriptPath);
    }

    [Fact]
    public void RemoveIdleSessions_KeepsSessionsWithTasksOrRecentActivity()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.Activity, SessionId = "idle" });
        _registry.Apply(Started("busy", "sh1"));
        _registry.Apply(new HookEvent { Kind = HookEventKind.Activity, SessionId = "touched" });
        _time.Advance(TimeSpan.FromMinutes(31));
        _registry.Touch("touched", _time.GetUtcNow());
        Assert.Equal(1, _registry.RemoveIdleSessions(_time.GetUtcNow() - TimeSpan.FromMinutes(30)));
        Assert.Equal(["busy", "touched"], _registry.GetSnapshot().Select(x => x.SessionId));
    }

    [Fact]
    public void RemoveIdleSessions_DropsSessionWithTasksOnceQuietForTheStaleTimeout()
    {
        _registry.Apply(Started("stale", "sh1"));
        _registry.Apply(Started("quiet", "sh2"));
        _time.Advance(TaskRegistry.StaleSessionTimeout - TimeSpan.FromMinutes(1));
        _registry.Touch("quiet", _time.GetUtcNow());
        _time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, _registry.RemoveIdleSessions(_time.GetUtcNow() - TimeSpan.FromMinutes(30)));
        Assert.Equal(["quiet"], _registry.GetSnapshot().Select(x => x.SessionId));
    }

    [Fact]
    public void Apply_IsThreadSafe()
    {
        Thread[] threads = Enumerable.Range(0, 8).Select(t => new Thread(() =>
        {
            for (int i = 0; i < 500; i++)
            {
                _registry.Apply(Started("s" + (i % 4), $"t{t}-{i}"));
                _registry.CompleteTask("s" + (i % 4), $"t{t}-{i}");
                _ = _registry.GetSnapshot();
            }
        }) { IsBackground = true }).ToArray();
        foreach (Thread thread in threads)
            thread.Start();
        foreach (Thread thread in threads)
            Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        Assert.All(_registry.GetSnapshot(), x => Assert.Empty(x.Tasks));
    }
}
