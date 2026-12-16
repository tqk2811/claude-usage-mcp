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

    [Fact]
    public void DiscoverSubagent_AddsOnce_OnlyForKnownSession()
    {
        DateTimeOffset at = _time.GetUtcNow();
        Assert.False(_registry.DiscoverSubagent("s", "a1", "D", null, at)); // unknown session
        Assert.True(_registry.DiscoverSession("s", "t.jsonl", at));
        _changes = 0;
        Assert.True(_registry.DiscoverSubagent("s", "a1", "D", "opus", at));
        Assert.False(_registry.DiscoverSubagent("s", "a1", "Other", null, at));
        RunningTask task = Assert.Single(Tasks("s"));
        Assert.Equal(("a1", TaskKind.Subagent, "D", "opus"), (task.Id, task.Kind, task.Description, task.Model));
        Assert.Equal(1, _changes);
        Assert.True(_registry.IsAgentKnown("s", "a1"));
    }

    [Fact]
    public void DiscoverSubagent_HookTaskWins()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.TaskStarted, SessionId = "s", TaskId = "a1", TaskKind = TaskKind.Subagent, Description = "Hook" });
        Assert.False(_registry.DiscoverSubagent("s", "a1", "Meta", null, _time.GetUtcNow()));
        Assert.Equal("Hook", Assert.Single(Tasks("s")).Description);
    }

    [Fact]
    public void DiscoverSubagent_PendingAgent_LeftToItsHook()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.SubagentStarted, SessionId = "s", TaskId = "a1" });
        Assert.False(_registry.DiscoverSubagent("s", "a1", "Meta", null, _time.GetUtcNow()));
        Assert.Empty(Tasks("s"));
    }

    [Fact]
    public void DiscoverSubagent_PendingWithoutPostToolUse_ListedAfterGrace()
    {
        // SendMessage resume of an agent the registry forgot (tray restarted): SubagentStart, never PostToolUse of Agent.
        _registry.Apply(new HookEvent { Kind = HookEventKind.SubagentStarted, SessionId = "s", TaskId = "a1" });
        _time.Advance(TaskRegistry.PendingGrace);
        Assert.True(_registry.DiscoverSubagent("s", "a1", "Meta", null, _time.GetUtcNow()));
        Assert.Equal("a1", Assert.Single(Tasks("s")).Id);
    }

    [Theory]
    [InlineData("notification")]
    [InlineData("SubagentStop")]
    [InlineData("TaskStop")]
    public void DiscoverSubagent_EndedAgent_IsNotResurrected(string end)
    {
        DateTimeOffset at = _time.GetUtcNow();
        _registry.DiscoverSession("s", "t.jsonl", at);
        Assert.True(_registry.DiscoverSubagent("s", "a1", "D", null, at));
        switch (end)
        {
            case "notification":
                _registry.CompleteTask("s", "a1");
                break;
            case "SubagentStop":
                _registry.Apply(new HookEvent { Kind = HookEventKind.SubagentStopped, SessionId = "s", TaskId = "a1" });
                break;
            default:
                _registry.Apply(new HookEvent { Kind = HookEventKind.TaskStopped, SessionId = "s", TaskId = "a1" });
                break;
        }
        Assert.Empty(Tasks("s"));
        Assert.False(_registry.DiscoverSubagent("s", "a1", "D", null, at));
        Assert.Empty(Tasks("s"));
    }

    [Fact]
    public void SetMainActivity_RaisesChangedOnlyOnChange_AndClearsOnNewPrompt()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.PromptSubmitted, SessionId = "s" });
        _changes = 0;
        _registry.SetMainActivity("s", "Read A.cs", "Looking");
        Assert.Equal(1, _changes);
        _registry.SetMainActivity("s", "Read A.cs", "Looking");
        Assert.Equal(1, _changes);
        _registry.SetMainActivity("s", "Glob *", null); // a tool call keeps the text
        ClaudeSession session = _registry.GetSnapshot().Single();
        Assert.Equal("Glob *", session.MainActivity);
        Assert.Equal("Looking", session.MainActivityText);
        _registry.SetMainActivity("unknown", "x"); // unknown session: ignored
        Assert.Equal(2, _changes);

        _registry.Apply(new HookEvent { Kind = HookEventKind.Stop, SessionId = "s" });
        Assert.Equal("Glob *", _registry.GetSnapshot().Single().MainActivity); // kept until the next turn starts
        _registry.Apply(new HookEvent { Kind = HookEventKind.PromptSubmitted, SessionId = "s" });
        session = _registry.GetSnapshot().Single();
        Assert.Null(session.MainActivity);
        Assert.Null(session.MainActivityText);
    }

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
    private ClaudeSession Session(string sessionId = "s") => _registry.GetSnapshot().Single(x => x.SessionId == sessionId);

    [Fact]
    public void MainState_UnknownThenRunningThenWaiting_RaisesChanged()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.Activity, SessionId = "s" });
        Assert.Equal(MainSessionState.Unknown, Session().MainState);

        int before = _changes;
        _registry.Apply(new HookEvent { Kind = HookEventKind.PromptSubmitted, SessionId = "s" });
        Assert.Equal(MainSessionState.Running, Session().MainState);
        Assert.Equal(_time.GetUtcNow(), Session().MainStateSince);
        Assert.Equal(before + 1, _changes);

        _time.Advance(TimeSpan.FromSeconds(10));
        _registry.Apply(new HookEvent { Kind = HookEventKind.Stop, SessionId = "s" });
        Assert.Equal(MainSessionState.Waiting, Session().MainState);
        Assert.Equal(_time.GetUtcNow(), Session().MainStateSince);
        Assert.Equal(before + 2, _changes);

        // Same state again keeps its start time and is no visible change.
        _time.Advance(TimeSpan.FromSeconds(5));
        _registry.Apply(new HookEvent { Kind = HookEventKind.Stop, SessionId = "s" });
        Assert.Equal(_time.GetUtcNow() - TimeSpan.FromSeconds(5), Session().MainStateSince);
        Assert.Equal(before + 2, _changes);
    }

    [Fact]
    public void Stop_WithoutBackgroundTasks_KeepsShellTasks()
    {
        _registry.Apply(Started("s", "b1"));
        _registry.Apply(new HookEvent { Kind = HookEventKind.Stop, SessionId = "s" });
        Assert.Single(Tasks("s"));
        Assert.Equal(MainSessionState.Waiting, Session().MainState);
    }

    [Fact]
    public void MarkMainActive_FlipsOnlyWaitingSessionAfterWaitBegan()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.Activity, SessionId = "s" });
        _registry.MarkMainActive("s", _time.GetUtcNow() + TimeSpan.FromSeconds(1));
        Assert.Equal(MainSessionState.Unknown, Session().MainState);

        _registry.Apply(new HookEvent { Kind = HookEventKind.Stop, SessionId = "s" });
        DateTimeOffset waitingSince = _time.GetUtcNow();
        _registry.MarkMainActive("s", waitingSince - TimeSpan.FromSeconds(1)); // last reply of the ended turn
        Assert.Equal(MainSessionState.Waiting, Session().MainState);

        int before = _changes;
        _registry.MarkMainActive("s", waitingSince + TimeSpan.FromSeconds(3));
        Assert.Equal(MainSessionState.Running, Session().MainState);
        Assert.Equal(_time.GetUtcNow(), Session().MainStateSince); // tray clock, not the transcript time
        Assert.Equal(before + 1, _changes);
    }

    [Fact]
    public void MarkMainWaiting_FlipsOnlyRunningSessionAfterRunBegan()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.Stop, SessionId = "s" });
        _registry.MarkMainWaiting("s", _time.GetUtcNow() + TimeSpan.FromSeconds(1));
        Assert.Equal(MainSessionState.Waiting, Session().MainState);

        _registry.Apply(new HookEvent { Kind = HookEventKind.PromptSubmitted, SessionId = "s" });
        DateTimeOffset runningSince = _time.GetUtcNow();
        _registry.MarkMainWaiting("s", runningSince - TimeSpan.FromSeconds(1)); // interrupt of an earlier turn
        Assert.Equal(MainSessionState.Running, Session().MainState);

        _time.Advance(TimeSpan.FromSeconds(5));
        int before = _changes;
        _registry.MarkMainWaiting("s", runningSince + TimeSpan.FromSeconds(2));
        Assert.Equal(MainSessionState.Waiting, Session().MainState);
        Assert.Equal(_time.GetUtcNow(), Session().MainStateSince);
        Assert.Equal(before + 1, _changes);
    }

    [Fact]
    public void RemoveIdleSessions_KeepsRunningSessionWithoutTasks_UntilStaleTimeout()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.PromptSubmitted, SessionId = "run" });
        _registry.Apply(new HookEvent { Kind = HookEventKind.Stop, SessionId = "wait" });
        _time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(1, _registry.RemoveIdleSessions(_time.GetUtcNow() - TimeSpan.FromMinutes(30)));
        Assert.Equal(["run"], _registry.GetSnapshot().Select(x => x.SessionId));

        _time.Advance(TaskRegistry.StaleSessionTimeout);
        Assert.Equal(1, _registry.RemoveIdleSessions(_time.GetUtcNow() - TimeSpan.FromMinutes(30)));
        Assert.Empty(_registry.GetSnapshot());
    }

    [Fact]
    public void AwaitingUser_FromQuestionOrPermission_ThenAnsweredOrStopped()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.PromptSubmitted, SessionId = "s" });
        _time.Advance(TimeSpan.FromSeconds(3));
        int before = _changes;
        _registry.Apply(new HookEvent { Kind = HookEventKind.AwaitingUser, SessionId = "s" });
        Assert.Equal(MainSessionState.AwaitingUser, Session().MainState);
        Assert.Equal(_time.GetUtcNow(), Session().MainStateSince);
        Assert.Equal(before + 1, _changes);

        _time.Advance(TimeSpan.FromSeconds(3));
        _registry.Apply(new HookEvent { Kind = HookEventKind.UserAnswered, SessionId = "s" });
        Assert.Equal(MainSessionState.Running, Session().MainState);

        _registry.Apply(new HookEvent { Kind = HookEventKind.AwaitingUser, SessionId = "s" });
        _registry.Apply(new HookEvent { Kind = HookEventKind.Stop, SessionId = "s" });
        Assert.Equal(MainSessionState.Waiting, Session().MainState);
    }

    [Fact]
    public void MarkMainActive_ResumesAwaitingUserOnlyAfterPromptShown()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.AwaitingUser, SessionId = "s" }); // permission prompt
        DateTimeOffset since = _time.GetUtcNow();
        _registry.MarkMainActive("s", since - TimeSpan.FromSeconds(1)); // the tool_use line that asked
        Assert.Equal(MainSessionState.AwaitingUser, Session().MainState);

        _time.Advance(TimeSpan.FromSeconds(5));
        _registry.MarkMainActive("s", since + TimeSpan.FromSeconds(4)); // granted: the turn goes on
        Assert.Equal(MainSessionState.Running, Session().MainState);
    }

    [Fact]
    public void MarkMainWaiting_EndsAwaitingUserAfterPromptShown()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.AwaitingUser, SessionId = "s" });
        DateTimeOffset since = _time.GetUtcNow();
        _registry.MarkMainWaiting("s", since - TimeSpan.FromSeconds(1));
        Assert.Equal(MainSessionState.AwaitingUser, Session().MainState);

        _registry.MarkMainWaiting("s", since + TimeSpan.FromSeconds(2)); // Esc or a denied permission
        Assert.Equal(MainSessionState.Waiting, Session().MainState);
    }

    [Fact]
    public void RemoveIdleSessions_KeepsAwaitingUserSession_UntilStaleTimeout()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.AwaitingUser, SessionId = "ask" });
        _registry.Apply(new HookEvent { Kind = HookEventKind.Stop, SessionId = "wait" });
        _time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(1, _registry.RemoveIdleSessions(_time.GetUtcNow() - TimeSpan.FromMinutes(30)));
        Assert.Equal(["ask"], _registry.GetSnapshot().Select(x => x.SessionId));

        _time.Advance(TaskRegistry.StaleSessionTimeout);
        Assert.Equal(1, _registry.RemoveIdleSessions(_time.GetUtcNow() - TimeSpan.FromMinutes(30)));
        Assert.Empty(_registry.GetSnapshot());
    }

    private static CronJob Cron(string id, DateTimeOffset next, bool? recurring = false, string schedule = "s") => new()
    {
        Id = id,
        Schedule = schedule,
        Prompt = "p-" + id,
        Recurring = recurring,
        NextFireAt = next,
    };

    private void CronCreated(CronJob job, string session = "s1")
        => _registry.Apply(new HookEvent { Kind = HookEventKind.CronCreated, SessionId = session, Cron = job });

    private void CronsListed(params CronJob[] jobs)
        => _registry.Apply(new HookEvent { Kind = HookEventKind.CronsListed, SessionId = "s1", CronJobs = jobs });

    private IReadOnlyList<CronJob> Crons(string session = "s1") => _registry.GetSnapshot().Single(x => x.SessionId == session).Crons;

    [Fact]
    public void CronCreate_AddsJobAndDeleteRemovesIt()
    {
        DateTimeOffset next = _time.GetUtcNow().AddHours(1);
        CronCreated(Cron("a1", next));
        Assert.Equal(["a1"], Crons().Select(x => x.Id));
        Assert.Equal(_time.GetUtcNow(), Crons()[0].FirstSeenAt);

        int before = _changes;
        _registry.Apply(new HookEvent { Kind = HookEventKind.CronDeleted, SessionId = "s1", TaskId = "a1" });
        Assert.Empty(Crons());
        Assert.Equal(before + 1, _changes);
    }

    [Fact]
    public void Crons_AreNotRunningTasks()
    {
        CronCreated(Cron("a1", _time.GetUtcNow().AddHours(1)));
        ClaudeSession session = _registry.GetSnapshot().Single();
        Assert.Empty(session.Tasks);
        Assert.Equal(MainSessionState.Unknown, session.MainState);
    }

    [Fact]
    public void CronList_ReplacesSessionJobsAndKeepsKnownRecurringFlagAndFirstSeen()
    {
        DateTimeOffset next = _time.GetUtcNow().AddHours(1);
        CronCreated(Cron("a1", next, recurring: true));
        CronCreated(Cron("b2", next));
        CronCreated(Cron("x9", next), session: "s2");
        DateTimeOffset firstSeen = _time.GetUtcNow();
        _time.Advance(TimeSpan.FromMinutes(5));

        CronsListed(Cron("a1", next.AddHours(1), recurring: null), Cron("c3", next));
        Assert.Equal(["a1", "c3"], Crons().Select(x => x.Id).Order());
        CronJob a1 = Crons().Single(x => x.Id == "a1");
        Assert.True(a1.Recurring);
        Assert.Equal(firstSeen, a1.FirstSeenAt);
        Assert.Equal(next.AddHours(1), a1.NextFireAt);
        Assert.Equal(["x9"], Crons("s2").Select(x => x.Id)); // other sessions untouched

        int before = _changes;
        CronsListed(Cron("a1", next.AddHours(1), recurring: null), Cron("c3", next));
        Assert.Equal(before, _changes); // same list: no visible change
    }

    [Fact]
    public void SessionEnd_DropsCrons()
    {
        CronCreated(Cron("a1", _time.GetUtcNow().AddHours(1)));
        _registry.Apply(new HookEvent { Kind = HookEventKind.SessionEnded, SessionId = "s1" });
        Assert.Empty(_registry.GetSnapshot());
    }

    [Fact]
    public void OneShotCron_IsHiddenOnceNextRunPassed()
    {
        CronCreated(Cron("a1", _time.GetUtcNow().AddMinutes(10)));
        _time.Advance(TimeSpan.FromMinutes(10));
        Assert.Empty(Crons());
    }

    [Fact]
    public void RecurringCron_StaysPastNextRunUntilLifetimeEnds()
    {
        CronCreated(Cron("a1", _time.GetUtcNow().AddMinutes(10), recurring: true));
        _time.Advance(TimeSpan.FromDays(29));
        Assert.Single(Crons());
        _time.Advance(TimeSpan.FromDays(1));
        Assert.Empty(Crons());
    }

    [Fact]
    public void RemoveIdleSessions_KeepsSessionWithLiveCronAndPrunesDeadOnes()
    {
        CronCreated(Cron("a1", _time.GetUtcNow().AddHours(2)));
        CronCreated(Cron("b2", _time.GetUtcNow().AddMinutes(1)), session: "s2");
        _time.Advance(TimeSpan.FromMinutes(30));
        int before = _changes;
        Assert.Equal(1, _registry.RemoveIdleSessions(_time.GetUtcNow() - TimeSpan.FromMinutes(10)));
        Assert.Equal(["s1"], _registry.GetSnapshot().Select(x => x.SessionId));
        Assert.True(_changes > before);
    }

    [Fact]
    public void RemoveIdleSessions_DropsCronSessionQuietForAnHour()
    {
        CronCreated(Cron("a1", _time.GetUtcNow().AddMinutes(5), recurring: true));
        _time.Advance(TaskRegistry.CronSessionTimeout - TimeSpan.FromMinutes(1));
        Assert.Equal(0, _registry.RemoveIdleSessions(_time.GetUtcNow() - TimeSpan.FromMinutes(30)));
        _time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, _registry.RemoveIdleSessions(_time.GetUtcNow() - TimeSpan.FromMinutes(30)));
        Assert.Empty(_registry.GetSnapshot());
    }

    private static HookEvent Prompt(string session, string? cwd) => new()
    {
        Kind = HookEventKind.PromptSubmitted,
        SessionId = session,
        Cwd = cwd,
    };

    [Fact]
    public void Cwd_FirstHookKept_LaterHooksDoNotOverwrite()
    {
        _registry.Apply(Prompt("s", @"D:\a"));
        _registry.Apply(Prompt("s", @"D:\a\.claude\memory"));
        Assert.Equal(@"D:\a", _registry.GetSnapshot().Single().Cwd);
    }

    [Fact]
    public void SetLaunchCwd_ReplacesHookCwd_AndLaterHooksDoNotOverwrite()
    {
        _registry.Apply(Prompt("s", @"D:\elsewhere"));
        _registry.SetLaunchCwd("s", @"D:\launch");
        _registry.Apply(Prompt("s", @"D:\other"));
        Assert.Equal(@"D:\launch", _registry.GetSnapshot().Single().Cwd);
    }

    [Fact]
    public void SetTitle_CustomWinsOverAi_RaisesChangedOnlyOnChange()
    {
        _registry.Apply(Prompt("s", @"D:"));
        int changed = 0;
        _registry.Changed += (_, _) => changed++;
        _registry.SetTitle("s", TitleKind.Ai, "Generated");
        Assert.Equal("Generated", _registry.GetSnapshot().Single().Title);
        _registry.SetTitle("s", TitleKind.Ai, "Generated");
        Assert.Equal(1, changed);
        _registry.SetTitle("s", TitleKind.Custom, "Renamed");
        Assert.Equal("Renamed", _registry.GetSnapshot().Single().Title);
        _registry.SetTitle("s", TitleKind.Ai, "Newer generated");
        Assert.Equal("Renamed", _registry.GetSnapshot().Single().Title);
        Assert.Equal(2, changed);
    }

    [Fact]
    public void DiscoverSession_AddsOnlyWhenAbsent_AndNeverOverridesHookData()
    {
        DateTimeOffset at = _time.GetUtcNow().AddMinutes(-1);
        Assert.True(_registry.DiscoverSession("d", @"C:\p\d.jsonl", at));
        Assert.Equal(1, _changes);
        ClaudeSession found = _registry.GetSnapshot().Single();
        Assert.Equal(@"C:\p\d.jsonl", found.TranscriptPath);
        Assert.Equal(at, found.LastActivity);
        Assert.True(_registry.Contains("d"));

        _registry.Apply(new HookEvent { Kind = HookEventKind.PromptSubmitted, SessionId = "h", Cwd = @"C:\work", TranscriptPath = @"C:\hook.jsonl" });
        _changes = 0;
        Assert.False(_registry.DiscoverSession("h", @"C:\other.jsonl", at));
        Assert.Equal(0, _changes);
        ClaudeSession hooked = _registry.GetSnapshot().Single(x => x.SessionId == "h");
        Assert.Equal(@"C:\hook.jsonl", hooked.TranscriptPath);
        Assert.Equal(@"C:\work", hooked.Cwd);
    }

    [Fact]
    public void DiscoverSession_IgnoresSessionEndedRecently()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.PromptSubmitted, SessionId = "e" });
        _registry.Apply(new HookEvent { Kind = HookEventKind.SessionEnded, SessionId = "e" });
        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.False(_registry.DiscoverSession("e", "e.jsonl", _time.GetUtcNow()));
        Assert.Empty(_registry.GetSnapshot());
        _time.Advance(TaskRegistry.EndedDiscoveryGrace);
        Assert.True(_registry.DiscoverSession("e", "e.jsonl", _time.GetUtcNow()));
    }
}
