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
}
