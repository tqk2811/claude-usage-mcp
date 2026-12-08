using System.Text;
using System.Text.Json.Nodes;
using ClaudeUsageTray.Tasks;
using ClaudeUsageTray.Tasks.Enums;
using ClaudeUsageTray.Tasks.Models;
using ClaudeUsageTray.Tests.Helpers;

namespace ClaudeUsageTray.Tests.Tasks;

public sealed class TranscriptWatcherTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cut-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string _transcript;
    private readonly ManualTimeProvider _time = new();
    private readonly TaskRegistry _registry;
    private readonly TranscriptWatcher _watcher;

    public TranscriptWatcherTests()
    {
        Directory.CreateDirectory(_dir);
        _transcript = Path.Combine(_dir, "s.jsonl");
        File.WriteAllText(_transcript, """{"type":"user","message":"old"}""" + "\n");
        _registry = new TaskRegistry(_time);
        _watcher = new TranscriptWatcher(_registry, _time, null, TimeSpan.FromMinutes(30));
    }

    public void Dispose()
    {
        _watcher.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static string NotificationLine(string taskId, string status, string type = "queue-operation")
    {
        string content = $"<task-notification>\n<task-id>{taskId}</task-id>\n<tool-use-id>toolu_1</tool-use-id>\n"
            + $"<output-file>C:/x/{taskId}.output</output-file>\n<status>{status}</status>\n"
            + $"<summary>Background command \"sleep 1\" {status} (exit code 0)</summary>\n</task-notification>";
        JsonObject line = new()
        {
            ["type"] = type,
            ["operation"] = "enqueue",
            ["timestamp"] = "2026-12-02T10:00:00.000Z",
            ["sessionId"] = "s",
            ["content"] = content,
        };
        return line.ToJsonString();
    }

    private void Append(string text) => File.AppendAllText(_transcript, text, new UTF8Encoding(false));

    private void StartTask(string id) => _registry.Apply(new HookEvent
    {
        Kind = HookEventKind.TaskStarted,
        SessionId = "s",
        TranscriptPath = _transcript,
        TaskId = id,
        TaskKind = TaskKind.Shell,
        Description = id,
    });

    private IReadOnlyList<string> TaskIds() => _registry.GetSnapshot().Single().Tasks.Select(x => x.Id).ToList();

    [Fact]
    public void Poll_AfterStop_DoesNothing_UntilStartedAgain()
    {
        StartTask("t1");
        _watcher.Poll();
        Append(NotificationLine("t1", "completed") + "\n");
        _watcher.Start(TimeSpan.FromHours(1));
        _watcher.Stop();
        _watcher.Poll();
        Assert.Equal(["t1"], TaskIds());

        _watcher.Start(TimeSpan.FromHours(1));
        _watcher.Poll();
        Assert.Empty(_registry.GetSnapshot().Single().Tasks);
    }

    [Theory]
    [InlineData("completed")]
    [InlineData("failed")]
    [InlineData("killed")]
    public void ParseLine_ReadsTaskIdAndStatus(string status)
    {
        TaskNotification n = Assert.Single(TranscriptWatcher.ParseLine(NotificationLine("bfecdayx2", status)));
        Assert.Equal(new TaskNotification("bfecdayx2", status), n);
    }

    [Theory]
    [InlineData("""{"type":"assistant","message":"x"}""")]
    [InlineData("{not json <task-notification> queue-operation")]
    [InlineData("")]
    public void ParseLine_IgnoresOtherLines(string line) => Assert.Empty(TranscriptWatcher.ParseLine(line));

    [Fact]
    public void ParseLine_IgnoresUserMessageQuotingANotification()
        => Assert.Empty(TranscriptWatcher.ParseLine(NotificationLine("t1", "completed", type: "user") + " queue-operation"));

    [Fact]
    public void Poll_EndsTaskOnNotification_EvenWhenLineArrivesInPieces()
    {
        StartTask("t1");
        StartTask("t2");
        _watcher.Poll();
        Assert.Equal(["t1", "t2"], TaskIds());

        string line = NotificationLine("t1", "completed");
        Append(line[..40]);
        _watcher.Poll();
        Assert.Equal(["t1", "t2"], TaskIds()); // unfinished line: nothing yet

        Append(line[40..] + "\n");
        _watcher.Poll();
        Assert.Equal(["t2"], TaskIds());
    }

    [Fact]
    public void Poll_ReadsRecentTailOnFirstSight()
    {
        StartTask("t1");
        Append(NotificationLine("t1", "killed") + "\n");
        _watcher.Poll();
        Assert.Empty(TaskIds());
    }

    [Fact]
    public void Poll_StartsOverWhenFileShrinks()
    {
        StartTask("t1");
        Append(new string(' ', 2000) + "\n");
        _watcher.Poll();
        File.WriteAllText(_transcript, NotificationLine("t1", "completed") + "\n");
        _watcher.Poll();
        Assert.Empty(TaskIds());
    }

    [Fact]
    public void Poll_DropsIdleSessionsWithoutTasks()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.Activity, SessionId = "gone" });
        StartTask("t1");
        _time.Advance(TimeSpan.FromHours(1));
        _watcher.Poll();
        // "s" has a task; "gone" has no transcript and no task.
        Assert.Equal(["s"], _registry.GetSnapshot().Select(x => x.SessionId));
    }

    [Fact]
    public void Poll_MissingTranscript_IsHarmless()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.Activity, SessionId = "x", TranscriptPath = Path.Combine(_dir, "missing.jsonl") });
        _watcher.Poll();
        Assert.Contains(_registry.GetSnapshot(), x => x.SessionId == "x");
    }
    private static string AssistantLine(DateTimeOffset at, bool sidechain = false)
        => new JsonObject
        {
            ["type"] = "assistant",
            ["isSidechain"] = sidechain,
            ["timestamp"] = at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"),
            ["message"] = new JsonObject { ["role"] = "assistant" },
        }.ToJsonString();

    private MainSessionState MainState() => _registry.GetSnapshot().Single().MainState;

    [Fact]
    public void Poll_AssistantLineAfterWaiting_MarksMainRunning()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.Stop, SessionId = "s", TranscriptPath = _transcript });
        DateTimeOffset waitingSince = _time.GetUtcNow();
        Append(AssistantLine(waitingSince - TimeSpan.FromSeconds(1)) + "\n"); // reply of the turn that just ended
        Append(AssistantLine(waitingSince + TimeSpan.FromSeconds(2), sidechain: true) + "\n");
        _watcher.Poll();
        Assert.Equal(MainSessionState.Waiting, MainState());

        Append(AssistantLine(waitingSince + TimeSpan.FromSeconds(3)) + "\n");
        _watcher.Poll();
        Assert.Equal(MainSessionState.Running, MainState());
    }

    private static string InterruptLine(DateTimeOffset at, bool arrayContent)
        => new JsonObject
        {
            ["type"] = "user",
            ["timestamp"] = at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"),
            ["message"] = new JsonObject
            {
                ["role"] = "user",
                ["content"] = arrayContent
                    ? new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "[Request interrupted by user]" })
                    : JsonValue.Create("[Request interrupted by user for tool use]"),
            },
        }.ToJsonString();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Poll_InterruptLineAfterRunning_MarksMainWaiting(bool arrayContent)
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.PromptSubmitted, SessionId = "s", TranscriptPath = _transcript });
        DateTimeOffset runningSince = _time.GetUtcNow();
        Append(InterruptLine(runningSince - TimeSpan.FromSeconds(1), arrayContent) + "\n"); // interrupt of an earlier turn
        _watcher.Poll();
        Assert.Equal(MainSessionState.Running, MainState());

        Append(InterruptLine(runningSince + TimeSpan.FromSeconds(2), arrayContent) + "\n");
        _watcher.Poll();
        Assert.Equal(MainSessionState.Waiting, MainState());
    }

    [Fact]
    public void Poll_AssistantLineBeforeWaiting_DoesNotMarkRunning()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.Stop, SessionId = "s", TranscriptPath = _transcript });
        Append(AssistantLine(_time.GetUtcNow() - TimeSpan.FromSeconds(5)) + "\n");
        _watcher.Poll();
        Assert.Equal(MainSessionState.Waiting, MainState());
    }

    [Theory]
    [InlineData("""{"type":"user","message":{"role":"assistant"},"timestamp":"2026-12-02T10:00:00Z"}""")]
    [InlineData("""{"type":"user","message":{"content":"hello [Request interrupted by user"},"timestamp":"2026-12-02T10:00:00Z"}""")]
    [InlineData("""{"type":"user","isSidechain":true,"message":{"content":"[Request interrupted by user]"},"timestamp":"2026-12-02T10:00:00Z"}""")]
    [InlineData("""{"type":"assistant","timestamp":"not a time"}""")]
    [InlineData("not json \"assistant\"")]
    public void ParseMainLine_IgnoresOtherLines(string line) => Assert.Null(TranscriptWatcher.ParseMainLine(line));

    private static string UsageLine(bool sidechain, string usage)
        => """{"type":"assistant","isSidechain":""" + (sidechain ? "true" : "false")
            + ""","timestamp":"2026-12-02T10:00:00Z","message":{"role":"assistant","usage":""" + usage + "}}";

    private const string FullUsage = """{"input_tokens":2,"cache_creation_input_tokens":3008,"cache_read_input_tokens":55972,"output_tokens":204}""";

    [Fact]
    public void ParseContextTokens_SumsUsageFields()
    {
        Assert.Equal(59186, TranscriptWatcher.ParseContextTokens(UsageLine(false, FullUsage), sidechain: false));
        Assert.Equal(10, TranscriptWatcher.ParseContextTokens(UsageLine(false, """{"input_tokens":10}"""), sidechain: false));
        Assert.Equal(59186, TranscriptWatcher.ParseContextTokens(UsageLine(true, FullUsage), sidechain: true));
    }

    [Theory]
    [InlineData("""{"type":"assistant","isSidechain":true,"message":{"usage":{"input_tokens":5}}}""")]
    [InlineData("""{"type":"assistant","message":{"role":"assistant"}}""")]
    [InlineData("""{"type":"user","message":{"role":"assistant","usage":{"input_tokens":5}}}""")]
    [InlineData("not json \"usage\" \"assistant\"")]
    public void ParseContextTokens_IgnoresOtherLines(string line) => Assert.Null(TranscriptWatcher.ParseContextTokens(line, sidechain: false));

    [Fact]
    public void Poll_LastMainAssistantUsage_SetsSessionContext()
    {
        StartTask("t1");
        _watcher.Poll();
        Assert.Null(_registry.GetSnapshot().Single().ContextTokens);
        Append(UsageLine(false, """{"input_tokens":100,"output_tokens":5}""") + "\n"
            + UsageLine(true, """{"input_tokens":999999}""") + "\n"
            + UsageLine(false, """{"input_tokens":200,"cache_read_input_tokens":50}""") + "\n"
            + """{"type":"user","message":"next"}""" + "\n");
        _watcher.Poll();
        Assert.Equal(250, _registry.GetSnapshot().Single().ContextTokens);
    }

    [Fact]
    public void Poll_AgentTranscript_SetsAgentContext()
    {
        _registry.Apply(new HookEvent
        {
            Kind = HookEventKind.TaskStarted,
            SessionId = "s",
            TranscriptPath = _transcript,
            TaskId = "a1",
            TaskKind = TaskKind.Subagent,
            Description = "agent",
        });
        string agentPath = TranscriptWatcher.AgentTranscriptPath(_transcript, "a1")!;
        Assert.Equal(Path.Combine(_dir, "s", "subagents", "agent-a1.jsonl"), agentPath);
        _watcher.Poll();
        Assert.Null(_registry.GetSnapshot().Single().Tasks.Single().ContextTokens); // no agent transcript yet

        Directory.CreateDirectory(Path.GetDirectoryName(agentPath)!);
        File.WriteAllText(agentPath, UsageLine(true, FullUsage) + "\n");
        _watcher.Poll();
        Assert.Equal(59186, _registry.GetSnapshot().Single().Tasks.Single().ContextTokens);
        Assert.Null(_registry.GetSnapshot().Single().ContextTokens); // the agent's usage is not the session's
    }

    private static string ContentLine(bool sidechain, string content)
        => """{"type":"assistant","isSidechain":""" + (sidechain ? "true" : "false")
            + ""","message":{"role":"assistant","content":""" + content + "}}";

    [Theory]
    [InlineData("""[{"type":"text","text":"\n  Checking the proxy  \nsecond line"}]""", "Checking the proxy")]
    [InlineData("""[{"type":"text","text":"x"},{"type":"thinking","thinking":"hmm"}]""", "x")]
    [InlineData("""[{"type":"tool_use","name":"Bash","input":{"command":"git status","description":"Show status"}}]""", "Show status")]
    [InlineData("""[{"type":"tool_use","name":"PowerShell","input":{"command":"\nls\nmore"}}]""", "ls")]
    [InlineData("""[{"type":"tool_use","name":"Read","input":{"file_path":"D:\\src\\App.cs"}}]""", "Read App.cs")]
    [InlineData("""[{"type":"tool_use","name":"Edit","input":{"file_path":"/a/b/c.xaml"}}]""", "Edit c.xaml")]
    [InlineData("""[{"type":"tool_use","name":"Write","input":{}}]""", "Write")]
    [InlineData("""[{"type":"tool_use","name":"Grep","input":{"pattern":"Foo\\(","path":"x"}}]""", @"Grep Foo\(")]
    [InlineData("""[{"type":"tool_use","name":"Glob","input":{"pattern":"**/*.cs"}}]""", "Glob **/*.cs")]
    [InlineData("""[{"type":"tool_use","name":"WebFetch","input":{"url":"u"}}]""", "WebFetch")]
    [InlineData("""[{"type":"tool_use","name":"Agent","input":{"description":"Find bugs"}}]""", "Agent: Find bugs")]
    [InlineData("""[{"type":"text","text":"before"},{"type":"tool_use","name":"Glob","input":{"pattern":"*"}}]""", "Glob *")]
    public void ParseLastActivity_DescribesLastBlock(string content, string expected)
        => Assert.Equal(expected, TranscriptWatcher.ParseLastActivity(ContentLine(true, content)));

    [Theory]
    [InlineData("""[{"type":"thinking","thinking":"hmm"}]""")]
    [InlineData("""[{"type":"text","text":"  \n "}]""")]
    [InlineData("""[]""")]
    [InlineData("\"plain string\"")]
    public void ParseLastActivity_NothingToShow_ReturnsNull(string content)
        => Assert.Null(TranscriptWatcher.ParseLastActivity(ContentLine(true, content)));

    [Fact]
    public void ParseLastActivity_IgnoresMainConversationAndOtherLines()
    {
        Assert.Null(TranscriptWatcher.ParseLastActivity(ContentLine(false, """[{"type":"text","text":"main"}]""")));
        Assert.Null(TranscriptWatcher.ParseLastActivity("""{"type":"user","isSidechain":true,"message":{"role":"assistant","content":[{"type":"text","text":"x"}]}}"""));
        Assert.Null(TranscriptWatcher.ParseLastActivity("not json \"assistant\" \"content\""));
    }

    [Theory]
    [InlineData("""[{"type":"text","text":"plan"},{"type":"tool_use","name":"Glob","input":{"pattern":"*"}}]""", "plan")]
    [InlineData("""[{"type":"tool_use","name":"Glob","input":{"pattern":"*"}}]""", null)]
    [InlineData("""[{"type":"text","text":"a"},{"type":"text","text":"b"},{"type":"thinking","thinking":"t"}]""", "b")]
    public void ParseLastText_IgnoresToolCalls(string content, string? expected)
        => Assert.Equal(expected, TranscriptWatcher.ParseLastText(ContentLine(true, content)));

    [Fact]
    public void ParseLastActivity_CapsLongText()
    {
        string content = "[{\"type\":\"text\",\"text\":\"" + new string('a', 500) + "\"}]";
        string text = TranscriptWatcher.ParseLastActivity(ContentLine(true, content))!;
        Assert.Equal(TranscriptWatcher.MaxActivityLength, text.Length);
        Assert.EndsWith("\u2026", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseAgentActivity_MainLine_NeedsSidechainFalse()
    {
        string main = ContentLine(false, """[{"type":"text","text":"Working on it"},{"type":"tool_use","name":"Read","input":{"file_path":"C:/x/A.cs"}}]""");
        TranscriptWatcher.AgentActivity? activity = TranscriptWatcher.ParseAgentActivity(main, sidechain: false);
        Assert.Equal("Read A.cs", activity?.Activity);
        Assert.Equal("Working on it", activity?.Text);
        Assert.Null(TranscriptWatcher.ParseAgentActivity(main)); // default: subagent lines only
        Assert.Null(TranscriptWatcher.ParseAgentActivity(ContentLine(true, """[{"type":"text","text":"x"}]"""), sidechain: false));
    }

    [Fact]
    public void Poll_MainTranscript_SetsMainActivity()
    {
        StartTask("t1");
        _watcher.Poll();
        Append(ContentLine(false, """[{"type":"tool_use","name":"Glob","input":{"pattern":"*.cs"}}]""") + "\n");
        _watcher.Poll();
        ClaudeSession session = _registry.GetSnapshot().Single();
        Assert.Equal("Glob *.cs", session.MainActivity);
        Assert.Null(session.MainActivityText);
    }

    [Fact]
    public void Poll_AgentTranscript_SetsLastActivity()
    {
        _registry.Apply(new HookEvent
        {
            Kind = HookEventKind.TaskStarted,
            SessionId = "s",
            TranscriptPath = _transcript,
            TaskId = "a1",
            TaskKind = TaskKind.Subagent,
            Description = "agent",
        });
        string agentPath = TranscriptWatcher.AgentTranscriptPath(_transcript, "a1")!;
        Directory.CreateDirectory(Path.GetDirectoryName(agentPath)!);
        File.WriteAllText(agentPath, ContentLine(true, """[{"type":"tool_use","name":"Read","input":{"file_path":"C:/x/A.cs"}}]""") + "\n"
            + ContentLine(true, """[{"type":"thinking","thinking":"t"}]""") + "\n");
        int changes = 0;
        _registry.Changed += (_, _) => changes++;
        _watcher.Poll();
        Assert.Equal("Read A.cs", _registry.GetSnapshot().Single().Tasks.Single().LastActivity);
        Assert.Null(_registry.GetSnapshot().Single().Tasks.Single().LastText);
        Assert.Equal(1, changes);
        File.AppendAllText(agentPath, ContentLine(true, """[{"type":"text","text":"Found it"}]""") + "\n"
            + ContentLine(true, """[{"type":"tool_use","name":"Glob","input":{"pattern":"*"}}]""") + "\n");
        _watcher.Poll();
        RunningTask agent = _registry.GetSnapshot().Single().Tasks.Single();
        Assert.Equal("Glob *", agent.LastActivity);
        Assert.Equal("Found it", agent.LastText); // a tool call keeps the previous text
        changes = 0;
        _registry.SetTaskLastActivity("s", "a1", "Glob *");
        Assert.Equal(0, changes); // unchanged values fire nothing
    }

    [Theory]
    [InlineData("")]
    [InlineData("../x")]
    [InlineData("a/b")]
    public void AgentTranscriptPath_RejectsUnsafeIds(string id) => Assert.Null(TranscriptWatcher.AgentTranscriptPath("C:/p/s.jsonl", id));

    [Fact]
    public void Poll_SetsLaunchCwdFromFirstTranscriptCwd_NotLaterOnes()
    {
        File.WriteAllText(_transcript, """{"type":"queue-operation"}""" + "\n"
            + """{"type":"user","cwd":"D:\\IT\\Libraries"}""" + "\n"
            + """{"type":"user","cwd":"D:\\IT\\Libraries\\sub"}""" + "\n");
        StartTask("t1");
        _registry.Apply(new HookEvent { Kind = HookEventKind.PromptSubmitted, SessionId = "s", Cwd = @"D:\hook" });
        _watcher.Poll();
        Assert.Equal(@"D:\IT\Libraries", _registry.GetSnapshot().Single().Cwd);
        _registry.Apply(new HookEvent { Kind = HookEventKind.PromptSubmitted, SessionId = "s", Cwd = @"D:\moved" });
        Assert.Equal(@"D:\IT\Libraries", _registry.GetSnapshot().Single().Cwd);
    }

    [Fact]
    public void Poll_TranscriptWithoutCwd_KeepsFirstHookCwd_AndRetriesWhenCwdAppears()
    {
        StartTask("t1");
        _registry.Apply(new HookEvent { Kind = HookEventKind.PromptSubmitted, SessionId = "s", Cwd = @"D:\hook" });
        _watcher.Poll();
        Assert.Equal(@"D:\hook", _registry.GetSnapshot().Single().Cwd);
        Append("""{"type":"user","cwd":"D:\\launch"}""" + "\n");
        _watcher.Poll();
        Assert.Equal(@"D:\launch", _registry.GetSnapshot().Single().Cwd);
    }

    [Fact]
    public void ReadLaunchCwd_MissingFile_IsNotFinal()
    {
        Assert.Null(TranscriptWatcher.ReadLaunchCwd(Path.Combine(_dir, "none.jsonl"), out bool final));
        Assert.False(final);
    }

    [Fact]
    public void ParseTitle_CustomAndAi_AndOtherLines()
    {
        Assert.Equal(new TranscriptWatcher.SessionTitle(TitleKind.Custom, "Fork"),
            TranscriptWatcher.ParseTitle("""{"type":"custom-title","customTitle":"Fork","sessionId":"s"}"""));
        Assert.Equal(new TranscriptWatcher.SessionTitle(TitleKind.Ai, "Token count"),
            TranscriptWatcher.ParseTitle("""{"type":"ai-title","aiTitle":"Token count","sessionId":"s"}"""));
        Assert.Null(TranscriptWatcher.ParseTitle("""{"type":"user","message":"hello"}"""));
        Assert.Null(TranscriptWatcher.ParseTitle("""{"type":"user","message":"quote \"ai-title\" here"}"""));
        Assert.Null(TranscriptWatcher.ParseTitle("""{"type":"ai-title","aiTitle":"  "}"""));
        Assert.Null(TranscriptWatcher.ParseTitle("""{"type":"ai-title","aiTitle":"cut"""));
    }

    [Fact]
    public void Poll_TitleBeforeInitialTail_IsFoundByFullScan_LatestWinsAndCustomPreferred()
    {
        StringBuilder text = new();
        text.Append("""{"type":"ai-title","aiTitle":"First ai"}""" + "\n");
        text.Append("""{"type":"custom-title","customTitle":"Mine"}""" + "\n");
        text.Append("""{"type":"ai-title","aiTitle":"Second ai"}""" + "\n");
        text.Append(new string('x', 100 * 1024) + "\n");
        File.WriteAllText(_transcript, text.ToString(), new UTF8Encoding(false));
        StartTask("t1");
        _watcher.Poll();
        Assert.Equal("Mine", _registry.GetSnapshot().Single().Title);
    }

    [Fact]
    public void Poll_AiTitleOnly_AndNewTitleLineAppended()
    {
        File.WriteAllText(_transcript, """{"type":"ai-title","aiTitle":"Old"}""" + "\n" + new string('x', 100 * 1024) + "\n", new UTF8Encoding(false));
        StartTask("t1");
        _watcher.Poll();
        Assert.Equal("Old", _registry.GetSnapshot().Single().Title);
        Append("""{"type":"ai-title","aiTitle":"New"}""" + "\n");
        _watcher.Poll();
        Assert.Equal("New", _registry.GetSnapshot().Single().Title);
    }

    [Fact]
    public void Poll_NoTitle_LeavesTitleNull()
    {
        StartTask("t1");
        _watcher.Poll();
        Assert.Null(_registry.GetSnapshot().Single().Title);
    }

    private const string EndTurnLine = """{"type":"assistant","isSidechain":false,"timestamp":"2026-12-02T09:00:00.000Z","message":{"stop_reason":"end_turn","content":[{"type":"text","text":"done"}]}}""";
    private const string ToolUseLine = """{"type":"assistant","isSidechain":false,"timestamp":"2026-12-02T09:00:00.000Z","message":{"stop_reason":"tool_use","content":[{"type":"tool_use","name":"Bash","input":{}}]}}""";
    private const string ToolResultLine = """{"type":"user","isSidechain":false,"timestamp":"2026-12-02T09:00:01.000Z","message":{"content":[{"type":"tool_result","content":"ok"}]}}""";
    private const string InterruptTextLine = """{"type":"user","isSidechain":false,"timestamp":"2026-12-02T09:00:02.000Z","message":{"content":[{"type":"text","text":"[Request interrupted by user]"}]}}""";
    private const string TrailingLine = """{"type":"bridge-session","sessionId":"s"}""";

    private void WriteDiscovered(string content, DateTimeOffset? writtenAt = null)
    {
        File.WriteAllText(_transcript, content, new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(_transcript, (writtenAt ?? _time.GetUtcNow() - TimeSpan.FromHours(1)).UtcDateTime);
        Assert.True(_registry.DiscoverSession("s", _transcript, _time.GetUtcNow()));
    }

    [Theory]
    [InlineData(EndTurnLine + "\n" + TrailingLine + "\n", MainSessionState.Waiting)]
    [InlineData(EndTurnLine + "\n" + ToolUseLine + "\n" + TrailingLine + "\n", MainSessionState.Running)]
    [InlineData(ToolUseLine + "\n" + ToolResultLine + "\n", MainSessionState.Running)]
    [InlineData(ToolUseLine + "\n" + InterruptTextLine + "\n" + TrailingLine + "\n", MainSessionState.Waiting)]
    public void Poll_DiscoveredSession_InfersMainStateFromLatestDecisiveLine(string content, MainSessionState expected)
    {
        WriteDiscovered(content);
        _watcher.Poll();
        Assert.Equal(expected, MainState());
    }

    [Fact]
    public void Poll_DiscoveredSession_NoDecisiveLine_RunningOnlyWhenJustWritten()
    {
        WriteDiscovered(TrailingLine + "\n", _time.GetUtcNow());
        _watcher.Poll();
        Assert.Equal(MainSessionState.Running, MainState());

        _registry.Clear();
        _watcher.Stop();
        WriteDiscovered(TrailingLine + "\n");
        _watcher.Start(TimeSpan.FromHours(1));
        _watcher.Poll();
        Assert.Equal(MainSessionState.Unknown, MainState());
    }

    [Fact]
    public void Poll_DiscoveredSession_HookStateWins()
    {
        WriteDiscovered(ToolUseLine + "\n");
        _registry.Apply(new HookEvent { Kind = HookEventKind.Stop, SessionId = "s", TranscriptPath = _transcript });
        _watcher.Poll();
        Assert.Equal(MainSessionState.Waiting, MainState());
    }

    [Fact]
    public void Poll_SessionCreatedByToolHook_InfersMainStateFromTail()
    {
        // After a tray restart the next tool hook creates the session before any transcript write is seen.
        File.WriteAllText(_transcript, EndTurnLine + "\n" + ToolUseLine + "\n");
        StartTask("t1");
        _watcher.Poll();
        Assert.Equal(MainSessionState.Running, MainState());
    }

    [Fact]
    public void Poll_HookedSession_NoDecisiveLine_JustWritten_StaysUnknown()
    {
        File.WriteAllText(_transcript, TrailingLine + "\n");
        File.SetLastWriteTimeUtc(_transcript, _time.GetUtcNow().UtcDateTime);
        StartTask("t1"); // a fresh hooked session may be idle: no "just written" fallback
        _watcher.Poll();
        Assert.Equal(MainSessionState.Unknown, MainState());
    }

    [Theory]
    [InlineData("""{"type":"user","isSidechain":false,"isMeta":true,"timestamp":"2026-12-02T09:00:00Z","message":{"content":"x"}}""")]
    [InlineData("""{"type":"user","isSidechain":false,"timestamp":"2026-12-02T09:00:00Z","message":{"content":"<command-name>/compact</command-name>"}}""")]
    [InlineData("""{"type":"assistant","isSidechain":true,"timestamp":"2026-12-02T09:00:00Z","message":{"stop_reason":"end_turn","content":[]}}""")]
    [InlineData(TrailingLine)]
    public void ParseMainState_NonDecisiveLines_ReturnNull(string line) => Assert.Null(TranscriptWatcher.ParseMainState(line));

    private string StartSubagentWithTranscript(string id)
    {
        _registry.Apply(new HookEvent
        {
            Kind = HookEventKind.TaskStarted,
            SessionId = "s",
            TranscriptPath = _transcript,
            TaskId = id,
            TaskKind = TaskKind.Subagent,
            Description = "agent",
        });
        string agentPath = TranscriptWatcher.AgentTranscriptPath(_transcript, id)!;
        Directory.CreateDirectory(Path.GetDirectoryName(agentPath)!);
        File.WriteAllText(agentPath, UsageLine(true, FullUsage) + "\n");
        return agentPath;
    }

    [Fact]
    public void Poll_IdleSubagentWhoseMetaSaysFinished_IsCompleted()
    {
        string agentPath = StartSubagentWithTranscript("a1");
        string meta = Path.ChangeExtension(agentPath, ".meta.json");
        File.WriteAllText(meta, """{"requestShape":"background"}""");
        _watcher.Poll();
        _watcher.Poll();
        Assert.Equal(["a1"], TaskIds()); // not finished

        File.WriteAllText(meta, """{"requestShape":"background","finished":true}""");
        _watcher.Poll();
        Assert.Equal(["a1"], TaskIds()); // meta read at most every AgentMetaCheckInterval
        _time.Advance(TranscriptWatcher.AgentMetaCheckInterval);
        _watcher.Poll();
        Assert.Empty(TaskIds());
    }
}
