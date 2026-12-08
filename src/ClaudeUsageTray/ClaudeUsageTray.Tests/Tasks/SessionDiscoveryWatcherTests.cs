using ClaudeUsageTray.Tasks;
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
}
