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
}
