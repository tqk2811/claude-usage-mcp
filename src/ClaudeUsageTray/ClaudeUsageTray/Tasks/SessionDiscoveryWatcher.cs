using ClaudeUsageTray.Diagnostics;

namespace ClaudeUsageTray.Tasks;

/// <summary>
/// Watches the Claude Code projects folder (<c>&lt;config dir&gt;\projects</c>) for session transcript writes
/// (<c>&lt;projects&gt;\&lt;project&gt;\&lt;session-guid&gt;.jsonl</c>) and adds a session the <see cref="TaskRegistry"/>
/// does not know yet (<see cref="TaskRegistry.DiscoverSession"/>), so sessions already running when the monitor starts
/// show up on their next write instead of their next hook. Subagent transcripts and other files are ignored.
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

    /// <summary>Handles one written file; public for tests. Returns whether a session was added.</summary>
    public bool OnFileWritten(string path)
    {
        if (TryGetSessionId(_projectsDir, path) is not { } sessionId || _registry.Contains(sessionId))
            return false; // the cheap path for the many Changed events of a known session
        if (!_registry.DiscoverSession(sessionId, path, _time.GetUtcNow()))
            return false;
        _log?.Info($"Found session {sessionId} from its transcript");
        SessionDiscovered?.Invoke(this, EventArgs.Empty);
        return true;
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
            FileSystemWatcher watcher = new(_projectsDir, "*.jsonl")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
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
