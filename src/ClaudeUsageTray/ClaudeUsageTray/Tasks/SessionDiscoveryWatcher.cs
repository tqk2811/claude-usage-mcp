using System.Text.Json;
using System.Text.Json.Nodes;
using ClaudeUsageTray.Helpers;
using ClaudeUsageTray.Tasks.Models;
using ClaudeUsageTray.Diagnostics;

namespace ClaudeUsageTray.Tasks;

/// <summary>
/// Watches the Claude Code projects folder (<c>&lt;config dir&gt;\projects</c>) for session transcript writes
/// (<c>&lt;projects&gt;\&lt;project&gt;\&lt;session-guid&gt;.jsonl</c>) and adds a session the <see cref="TaskRegistry"/>
/// does not know yet (<see cref="TaskRegistry.DiscoverSession"/>), so sessions already running when the monitor starts
/// show up on their next write instead of their next hook. A write to a subagent transcript
/// (<c>&lt;project&gt;\&lt;session-guid&gt;\subagents\agent-&lt;id&gt;.jsonl</c>) of a running background agent the registry
/// misses (launched before the tray started) adds it (<see cref="TaskRegistry.DiscoverSubagent"/>). A write to its
/// <c>agent-&lt;id&gt;.meta.json</c> that says <c>finished</c> ends a listed agent (<see cref="TaskRegistry.CompleteTask"/>):
/// Claude Code rewrites the meta when the agent ends, so a missed <c>&lt;task-notification&gt;</c> and <c>SubagentStop</c>
/// do not keep it listed. Other files are ignored.
/// A missing folder means no watcher; a watcher error is logged and the watcher is recreated.
/// Owns its <see cref="FileSystemWatcher"/>; the registry is shared, not owned.
/// </summary>
public sealed class SessionDiscoveryWatcher : IDisposable
{
    private readonly TaskRegistry _registry;
    private readonly TimeProvider _time;
    private readonly FileLogger? _log;
    private readonly string _projectsDir;
    private readonly object _lock = new();
    private FileSystemWatcher? _watcher;
    /// <summary>Agents (<c>session/agent</c>) whose meta said foreground or finished: never added, their writes skip the meta read.</summary>
    private readonly HashSet<string> _ignoredAgents = new(StringComparer.Ordinal);
    private const int MaxIgnoredAgents = 1024;

    /// <summary>Raised (thread-pool thread) after a session was added.</summary>
    public event EventHandler? SessionDiscovered;

    public SessionDiscoveryWatcher(TaskRegistry registry, TimeProvider time, FileLogger? log, string projectsDir)
    {
        _registry = registry;
        _time = time;
        _log = log;
        _projectsDir = projectsDir;
    }

    /// <summary><c>%CLAUDE_CONFIG_DIR%\projects</c> when set, otherwise <c>%USERPROFILE%\.claude\projects</c>.</summary>
    public static string DefaultProjectsDir
    {
        get
        {
            string? configDir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (string.IsNullOrEmpty(configDir))
                configDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
            return Path.Combine(configDir, "projects");
        }
    }

    public bool IsRunning
    {
        get
        {
            lock (_lock)
                return _watcher is not null;
        }
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_watcher is not null)
                return;
            CreateLocked();
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            _watcher?.Dispose();
            _watcher = null;
        }
    }

    public void Dispose() => Stop();

    /// <summary>
    /// Session id of a session transcript: <paramref name="path"/> is <c>&lt;projectsDir&gt;\&lt;one folder&gt;\&lt;guid&gt;.jsonl</c>.
    /// <c>null</c> for anything else (subagent transcripts, deeper or shallower files, non-GUID names).
    /// </summary>
    public static string? TryGetSessionId(string projectsDir, string path)
    {
        if (!path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
            return null;
        string? projectDir = Path.GetDirectoryName(path);
        string? parent = projectDir is null ? null : Path.GetDirectoryName(projectDir);
        if (parent is null || !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectsDir)), StringComparison.OrdinalIgnoreCase))
            return null;
        string name = Path.GetFileNameWithoutExtension(path);
        return Guid.TryParseExact(name, "D", out _) ? name : null;
    }

    /// <summary>
    /// Session and agent id of a subagent transcript: <paramref name="path"/> is
    /// <c>&lt;projectsDir&gt;\&lt;one folder&gt;\&lt;session-guid&gt;\subagents\agent-&lt;id&gt;.jsonl</c>;
    /// <paramref name="sessionTranscript"/> is the sibling <c>&lt;one folder&gt;\&lt;session-guid&gt;.jsonl</c>.
    /// The agent id is what the <c>Agent</c> hook and <c>&lt;task-notification&gt;</c> call the task. <c>false</c> for anything else.
    /// </summary>
    public static bool TryGetAgent(string projectsDir, string path, out string sessionId, out string agentId, out string sessionTranscript)
    {
        sessionId = agentId = sessionTranscript = "";
        if (!path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
            return false;
        string name = Path.GetFileNameWithoutExtension(path);
        string? subagentsDir = Path.GetDirectoryName(path);
        string? sessionDir = subagentsDir is null ? null : Path.GetDirectoryName(subagentsDir);
        if (!name.StartsWith("agent-", StringComparison.Ordinal) || name.Length <= "agent-".Length
            || sessionDir is null || !string.Equals(Path.GetFileName(subagentsDir), "subagents", StringComparison.OrdinalIgnoreCase))
            return false;
        string transcript = sessionDir + ".jsonl";
        if (TryGetSessionId(projectsDir, transcript) is not { } id)
            return false;
        sessionId = id;
        agentId = name["agent-".Length..];
        sessionTranscript = transcript;
        return true;
    }

    /// <summary>
    /// Reads <c>agent-&lt;id&gt;.meta.json</c> beside the agent transcript <paramref name="agentTranscript"/>;
    /// <c>null</c> when missing or unreadable.
    /// </summary>
    public static AgentMeta? ReadAgentMeta(string agentTranscript)
    {
        string metaPath = Path.ChangeExtension(agentTranscript, ".meta.json");
        try
        {
            if (!File.Exists(metaPath))
                return null;
            using FileStream stream = new(metaPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (JsonNode.Parse(stream) is not JsonObject obj)
                return null;
            return new AgentMeta(obj.GetString("requestShape") == "background", obj.GetBool("finished"),
                obj.GetString("description"), obj.GetString("model"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Handles one written file; public for tests. Returns whether a session or a subagent was added.</summary>
    public bool OnFileWritten(string path)
    {
        if (path.EndsWith(MetaSuffix, StringComparison.OrdinalIgnoreCase))
        {
            string agentTranscript = path[..^MetaSuffix.Length] + ".jsonl";
            if (!TryGetAgent(_projectsDir, agentTranscript, out string metaSession, out string metaAgent, out string metaTranscript))
                return false;
            return OnAgentMetaWritten(agentTranscript, metaSession, metaAgent)
                   || OnAgentWritten(agentTranscript, metaSession, metaAgent, metaTranscript);
        }
        if (TryGetAgent(_projectsDir, path, out string agentSession, out string agentId, out string sessionTranscript))
            return OnAgentWritten(path, agentSession, agentId, sessionTranscript);
        if (TryGetSessionId(_projectsDir, path) is not { } sessionId || _registry.Contains(sessionId))
            return false; // the cheap path for the many Changed events of a known session
        if (!_registry.DiscoverSession(sessionId, path, _time.GetUtcNow()))
            return false;
        _log?.Info($"Found session {sessionId} from its transcript");
        SessionDiscovered?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private const string MetaSuffix = ".meta.json";

    /// <summary>
    /// A subagent meta file was written: when it says <c>finished</c>, ends the agent if it is listed (hook-added or
    /// discovered: the meta is authoritative) and returns <c>true</c>. Otherwise <c>false</c>: the write may be the meta
    /// of a new background agent, handled as a transcript write.
    /// </summary>
    private bool OnAgentMetaWritten(string agentTranscript, string sessionId, string agentId)
    {
        if (ReadAgentMeta(agentTranscript) is not { IsFinished: true })
        {
            // A finished agent resumed by SendMessage rewrites its meta without "finished": read it again on its writes.
            lock (_ignoredAgents)
                _ignoredAgents.Remove(sessionId + "/" + agentId);
            return false;
        }
        IgnoreAgent(sessionId + "/" + agentId);
        if (!_registry.HasTask(sessionId, agentId))
            return true;
        _log?.Info($"Agent {agentId} of session {sessionId} ended (meta finished)");
        _registry.CompleteTask(sessionId, agentId);
        return true;
    }

    private void IgnoreAgent(string key)
    {
        lock (_ignoredAgents)
        {
            if (_ignoredAgents.Count >= MaxIgnoredAgents)
                _ignoredAgents.Clear();
            _ignoredAgents.Add(key);
        }
    }

    /// <summary>
    /// A subagent transcript was written: adds the agent as a running task when its meta file says it is a background
    /// agent not finished yet and the registry does not know it (hook data wins; an ended agent's last writes do not
    /// bring it back). Foreground agents are skipped: their caller waits for them, nothing ends them in the monitor.
    /// An unknown session is discovered first from the sibling session transcript.
    /// </summary>
    private bool OnAgentWritten(string path, string sessionId, string agentId, string sessionTranscript)
    {
        string key = sessionId + "/" + agentId;
        lock (_ignoredAgents)
        {
            if (_ignoredAgents.Contains(key))
                return false; // a foreground or finished agent writes many times; read its meta once
        }
        bool stopped = _registry.IsAgentStopped(sessionId, agentId);
        if (!stopped && _registry.IsAgentKnown(sessionId, agentId))
            return false;
        if (ReadAgentMeta(path) is not { } meta)
            return false; // not written yet (or an old Claude Code): background or not is unknown, try on the next write
        if (!meta.IsBackground || meta.IsFinished)
        {
            IgnoreAgent(key);
            return false;
        }
        if (stopped)
        {
            // Ended, yet its meta says running again: resumed by SendMessage (same id), unless these are the last writes.
            if (!_registry.ReviveSubagent(sessionId, agentId, meta.Description ?? agentId, meta.Model))
                return false;
            _log?.Info($"Resumed background agent {agentId} of session {sessionId} found from its transcript");
            SessionDiscovered?.Invoke(this, EventArgs.Empty);
            return true;
        }
        bool sessionAdded = !_registry.Contains(sessionId) && _registry.DiscoverSession(sessionId, sessionTranscript, _time.GetUtcNow());
        DateTimeOffset startedAt = _time.GetUtcNow();
        try
        {
            DateTime created = File.GetCreationTimeUtc(path);
            if (created.Year > 1601 && created <= startedAt.UtcDateTime)
                startedAt = new DateTimeOffset(created, TimeSpan.Zero);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        bool agentAdded = _registry.DiscoverSubagent(sessionId, agentId, meta.Description ?? agentId, meta.Model, startedAt);
        if (agentAdded)
            _log?.Info($"Found background agent {agentId} of session {sessionId} from its transcript");
        if (sessionAdded || agentAdded)
            SessionDiscovered?.Invoke(this, EventArgs.Empty);
        return sessionAdded || agentAdded;
    }

    private void CreateLocked()
    {
        if (!Directory.Exists(_projectsDir))
        {
            _log?.Warn($"Claude projects folder not found, session discovery is off: {_projectsDir}");
            return;
        }
        try
        {
            FileSystemWatcher watcher = new(_projectsDir)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            watcher.Filters.Add("*.jsonl");
            watcher.Filters.Add("*" + MetaSuffix);
            watcher.Changed += OnEvent;
            watcher.Created += OnEvent;
            watcher.Renamed += OnEvent;
            watcher.Error += OnError;
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            _log?.Error("Could not watch the Claude projects folder", ex);
        }
    }

    private void OnEvent(object sender, FileSystemEventArgs e)
    {
        try
        {
            OnFileWritten(e.FullPath);
        }
        catch (Exception ex)
        {
            _log?.Error("Session discovery failed", ex);
        }
    }

    private void OnError(object sender, ErrorEventArgs e)
    {
        _log?.Error("Claude projects folder watcher failed, recreating it", e.GetException());
        lock (_lock)
        {
            if (!ReferenceEquals(_watcher, sender))
                return; // stopped or already recreated
            _watcher.Dispose();
            _watcher = null;
            CreateLocked();
        }
    }
}
