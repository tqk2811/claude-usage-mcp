using ClaudeUsageTray.Tasks;
using ClaudeUsageTray.Tasks.Enums;
using ClaudeUsageTray.Tasks.Models;
using ClaudeUsageTray.Tests.Helpers;

namespace ClaudeUsageTray.Tests.Tasks;

public sealed class SessionDiscoveryWatcherTests : IDisposable
{
    private const string Id = "0b3c5a1e-2f4d-4c6b-8a9e-1d2f3a4b5c6d";
    private readonly string _projects = Path.Combine(Path.GetTempPath(), "cut-disc-" + Guid.NewGuid().ToString("N"), "projects");
    private readonly ManualTimeProvider _time = new();
    private readonly TaskRegistry _registry;
    private readonly SessionDiscoveryWatcher _watcher;

    public SessionDiscoveryWatcherTests()
    {
        _registry = new TaskRegistry(_time);
        _watcher = new SessionDiscoveryWatcher(_registry, _time, null, _projects);
    }

    public void Dispose()
    {
        _watcher.Dispose();
        string root = Path.GetDirectoryName(_projects)!;
        if (Directory.Exists(root))
            Directory.Delete(root, true);
    }

    [Theory]
    [InlineData("proj\\" + Id + ".jsonl", Id)]
    [InlineData("proj\\" + Id + ".JSONL", Id)]
    [InlineData("proj\\" + Id + @"\subagents\agent-abc.jsonl", null)]
    [InlineData("proj\\" + Id + @"\subagents\" + Id + ".jsonl", null)]
    [InlineData(Id + ".jsonl", null)]
    [InlineData("proj\not-a-guid.jsonl", null)]
    [InlineData("proj\\" + Id + ".json", null)]
    public void TryGetSessionId_OnlySessionTranscriptsOneLevelDown(string relative, string? expected)
        => Assert.Equal(expected, SessionDiscoveryWatcher.TryGetSessionId(_projects, Path.Combine(_projects, relative)));

    [Fact]
    public void TryGetSessionId_OtherRoot_IsNull()
        => Assert.Null(SessionDiscoveryWatcher.TryGetSessionId(_projects, Path.Combine(Path.GetTempPath(), "x", "proj", Id + ".jsonl")));

    [Fact]
    public void OnFileWritten_AddsUnknownSession_WithTranscriptPath()
    {
        string path = Path.Combine(_projects, "proj", Id + ".jsonl");
        int raised = 0;
        _watcher.SessionDiscovered += (_, _) => raised++;
        Assert.True(_watcher.OnFileWritten(path));
        Assert.False(_watcher.OnFileWritten(path)); // known now
        ClaudeSession session = Assert.Single(_registry.GetSnapshot());
        Assert.Equal(Id, session.SessionId);
        Assert.Equal(path, session.TranscriptPath);
        Assert.Equal(1, raised);
    }

    [Fact]
    public void OnFileWritten_IgnoresSubagentTranscript()
    {
        Assert.False(_watcher.OnFileWritten(Path.Combine(_projects, "proj", Id, "subagents", "agent-a1.jsonl")));
        Assert.Empty(_registry.GetSnapshot());
    }

    [Theory]
    [InlineData(@"proj\" + Id + @"\subagents\agent-a21e08bf46d10977c.jsonl", "a21e08bf46d10977c")]
    [InlineData(@"proj\" + Id + @"\SUBAGENTS\agent-x.JSONL", "x")]
    [InlineData(@"proj\" + Id + @"\subagents\agent-.jsonl", null)]
    [InlineData(@"proj\" + Id + @"\subagents\other.jsonl", null)]
    [InlineData(@"proj\" + Id + @"\subagents\agent-x.meta.json", null)]
    [InlineData(@"proj\" + Id + @"\other\agent-x.jsonl", null)]
    [InlineData(@"proj\not-a-guid\subagents\agent-x.jsonl", null)]
    [InlineData(Id + @"\subagents\agent-x.jsonl", null)]
    [InlineData(@"proj\" + Id + ".jsonl", null)]
    public void TryGetAgent_OnlySubagentTranscriptsOfASession(string relative, string? expectedAgent)
    {
        bool ok = SessionDiscoveryWatcher.TryGetAgent(_projects, Path.Combine(_projects, relative), out string sessionId, out string agentId, out string transcript);
        Assert.Equal(expectedAgent is not null, ok);
        if (!ok)
            return;
        Assert.Equal(Id, sessionId);
        Assert.Equal(expectedAgent, agentId);
        Assert.Equal(Path.Combine(_projects, "proj", Id + ".jsonl"), transcript);
    }

    private string WriteAgent(string agentId, string? metaJson)
    {
        string dir = Path.Combine(_projects, "proj", Id, "subagents");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "agent-" + agentId + ".jsonl");
        File.WriteAllText(path, "{}\n");
        if (metaJson is not null)
            File.WriteAllText(Path.Combine(dir, "agent-" + agentId + ".meta.json"), metaJson);
        return path;
    }

    private const string BackgroundMeta = """{"description":"Do it","requestShape":"background","model":"opus"}""";

    [Fact]
    public void OnFileWritten_BackgroundAgent_DiscoversSessionAndAddsRunningSubagent()
    {
        string path = WriteAgent("a1", BackgroundMeta);
        int raised = 0;
        _watcher.SessionDiscovered += (_, _) => raised++;
        Assert.True(_watcher.OnFileWritten(path));
        Assert.False(_watcher.OnFileWritten(path)); // known now
        ClaudeSession session = Assert.Single(_registry.GetSnapshot());
        Assert.Equal(Path.Combine(_projects, "proj", Id + ".jsonl"), session.TranscriptPath);
        RunningTask task = Assert.Single(session.Tasks);
        Assert.Equal(("a1", TaskKind.Subagent, "Do it", "opus"), (task.Id, task.Kind, task.Description, task.Model));
        Assert.Equal(1, raised);
    }

    [Theory]
    [InlineData("""{"description":"Fg","requestShape":"foreground"}""")]
    [InlineData("""{"description":"Done","requestShape":"background","finished":true}""")]
    [InlineData("not json")]
    [InlineData(null)]
    public void OnFileWritten_ForegroundFinishedOrNoMeta_AddsNothing(string? meta)
    {
        Assert.False(_watcher.OnFileWritten(WriteAgent("a1", meta)));
        Assert.Empty(_registry.GetSnapshot());
    }

    [Fact]
    public void OnFileWritten_MetaWrittenAfterFirstWrite_AddsOnNextWrite()
    {
        string path = WriteAgent("a1", null);
        Assert.False(_watcher.OnFileWritten(path));
        WriteAgent("a1", BackgroundMeta);
        Assert.True(_watcher.OnFileWritten(path));
    }

    [Fact]
    public void OnFileWritten_AgentCompletedByNotification_IsNotResurrected()
    {
        string path = WriteAgent("a1", BackgroundMeta);
        Assert.True(_watcher.OnFileWritten(path));
        _registry.CompleteTask(Id, "a1");
        Assert.False(_watcher.OnFileWritten(path)); // its last writes
        Assert.Empty(Assert.Single(_registry.GetSnapshot()).Tasks);
    }

    [Fact]
    public void OnFileWritten_AgentOfEndedSession_AddsNothing()
    {
        _registry.Apply(new HookEvent { Kind = HookEventKind.SessionEnded, SessionId = Id });
        Assert.False(_watcher.OnFileWritten(WriteAgent("a1", BackgroundMeta)));
        Assert.Empty(_registry.GetSnapshot());
    }

    [Fact]
    public void Start_MissingFolder_DoesNotThrowOrWatch()
    {
        _watcher.Start();
        Assert.False(_watcher.IsRunning);
    }

    [Fact]
    public void Start_RealWrite_DiscoversSession()
    {
        string dir = Path.Combine(_projects, "proj");
        Directory.CreateDirectory(dir);
        using ManualResetEventSlim found = new();
        _watcher.SessionDiscovered += (_, _) => found.Set();
        _watcher.Start();
        Assert.True(_watcher.IsRunning);
        File.WriteAllText(Path.Combine(dir, Id + ".jsonl"), "{}\n");
        Assert.True(found.Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal(Id, Assert.Single(_registry.GetSnapshot()).SessionId);
        _watcher.Stop();
        Assert.False(_watcher.IsRunning);
    }

    [Fact]
    public void OnFileWritten_MetaFinished_CompletesListedAgent()
    {
        string path = WriteAgent("a1", BackgroundMeta);
        Assert.True(_watcher.OnFileWritten(path));
        string meta = Path.ChangeExtension(path, ".meta.json");
        Assert.False(_watcher.OnFileWritten(path)); // a transcript write of a listed agent does nothing
        Assert.Single(_registry.GetSnapshot().Single().Tasks);

        File.WriteAllText(meta, """{"description":"Do it","requestShape":"background","finished":true}""");
        Assert.True(_watcher.OnFileWritten(meta));
        Assert.Empty(_registry.GetSnapshot().Single().Tasks);
        Assert.False(_watcher.OnFileWritten(path)); // its last writes do not bring it back
        Assert.Empty(_registry.GetSnapshot().Single().Tasks);
    }

    [Fact]
    public void OnFileWritten_FinishedAgentResumedBySendMessage_IsListedAgain()
    {
        string path = WriteAgent("a1", BackgroundMeta);
        string meta = Path.ChangeExtension(path, ".meta.json");
        Assert.True(_watcher.OnFileWritten(path));
        _registry.CompleteTask(Id, "a1"); // <task-notification> completed
        File.WriteAllText(meta, """{"description":"Do it","requestShape":"background","model":"opus","finished":true}""");
        Assert.True(_watcher.OnFileWritten(meta));
        Assert.False(_watcher.OnFileWritten(path)); // its last writes
        Assert.Empty(_registry.GetSnapshot().Single().Tasks);

        _time.Advance(TimeSpan.FromSeconds(90)); // SendMessage resumes it: same id, meta without "finished"
        File.WriteAllText(meta, BackgroundMeta);
        Assert.True(_watcher.OnFileWritten(meta));
        Assert.False(_watcher.OnFileWritten(path)); // listed again: a transcript write does nothing more
        RunningTask task = Assert.Single(_registry.GetSnapshot().Single().Tasks);
        Assert.Equal(("a1", "Do it", "opus"), (task.Id, task.Description, task.Model));

        _registry.CompleteTask(Id, "a1"); // the resumed run ends: a second notification
        Assert.Empty(_registry.GetSnapshot().Single().Tasks);
    }

    [Fact]
    public void OnFileWritten_EndedAgentWritesWithinGrace_IsNotRevived()
    {
        string path = WriteAgent("a1", BackgroundMeta);
        Assert.True(_watcher.OnFileWritten(path));
        _registry.CompleteTask(Id, "a1"); // meta not marked finished yet
        _time.Advance(TaskRegistry.ReviveGrace - TimeSpan.FromSeconds(1));
        Assert.False(_watcher.OnFileWritten(path));
        Assert.Empty(_registry.GetSnapshot().Single().Tasks);
    }

    [Fact]
    public void OnFileWritten_MetaOfNewBackgroundAgent_AddsIt()
    {
        string path = WriteAgent("a1", BackgroundMeta);
        Assert.True(_watcher.OnFileWritten(Path.ChangeExtension(path, ".meta.json")));
        Assert.Equal("a1", Assert.Single(Assert.Single(_registry.GetSnapshot()).Tasks).Id);
    }
}
