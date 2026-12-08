using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ClaudeUsageTray.Diagnostics;
using ClaudeUsageTray.Helpers;
using ClaudeUsageTray.Tasks.Enums;
using ClaudeUsageTray.Tasks.Models;

namespace ClaudeUsageTray.Tasks;

/// <summary>
/// Polls the transcript (<c>.jsonl</c>) of every session in the <see cref="TaskRegistry"/> and reads only what was
/// appended since the last poll. A <c>queue-operation</c> line carrying a <c>&lt;task-notification&gt;</c> ends that
/// task (no hook reports the end of a background shell). A line still being written is kept until its newline
/// arrives. The transcript write time counts as session activity; sessions idle longer than the timeout and without
/// tasks are dropped (closed terminal, crash: no <c>SessionEnd</c>). An <c>assistant</c> line (not a sidechain) whose
/// <c>timestamp</c> is after the session went waiting marks the main turn running again (<see cref="TaskRegistry.MarkMainActive"/>):
/// turns not started by <c>UserPromptSubmit</c>, such as a resume on a task notification. A user line
/// <c>[Request interrupted by user…</c> (Esc sends no <c>Stop</c>) newer than the running mark ends the turn (<see cref="TaskRegistry.MarkMainWaiting"/>).
/// The usage of the last main assistant line gives the session context size; each running subagent's own transcript
/// (<c>&lt;session&gt;/subagents/agent-&lt;id&gt;.jsonl</c> beside the session transcript) gives that agent's.
/// </summary>
public sealed partial class TranscriptWatcher : IDisposable
{
    /// <summary>On first sight of a transcript, only its tail is read: older notifications are about older tasks.</summary>
    private const int InitialTailBytes = 64 * 1024;

    /// <summary>Most read per transcript and poll; the rest is read on the next polls.</summary>
    private const int MaxReadBytes = 4 * 1024 * 1024;

    /// <summary>A longer unfinished line (huge tool output) is dropped: notification lines are small.</summary>
    private const int MaxPendingBytes = 8 * 1024 * 1024;

    [GeneratedRegex(@"<task-notification>(.*?)</task-notification>", RegexOptions.Singleline)]
    private static partial Regex NotificationRegex();

    [GeneratedRegex(@"<task-id>\s*(.*?)\s*</task-id>", RegexOptions.Singleline)]
    private static partial Regex TaskIdRegex();

    [GeneratedRegex(@"<status>\s*(.*?)\s*</status>", RegexOptions.Singleline)]
    private static partial Regex StatusRegex();

    private readonly TaskRegistry _registry;
    private readonly TimeProvider _time;
    private readonly FileLogger? _log;
    private readonly TimeSpan _idleTimeout;
    private readonly object _pollLock = new();
    private readonly Dictionary<string, FileState> _files = new(StringComparer.Ordinal);
    /// <summary>Sessions whose launch folder was handed to the registry (or cannot be found).</summary>
    private readonly HashSet<string> _launchResolved = new(StringComparer.Ordinal);
    /// <summary>Sessions whose transcript was scanned once for its title (the initial tail read may miss it).</summary>
    private readonly HashSet<string> _titleResolved = new(StringComparer.Ordinal);
    private ITimer? _timer;
    private TimeSpan _interval;
    /// <summary>Set by <see cref="Stop"/>: a pass already queued on the timer must not touch the cleared state.</summary>
    private volatile bool _stopped;

    public TranscriptWatcher(TaskRegistry registry, TimeProvider time, FileLogger? log, TimeSpan idleTimeout)
    {
        _registry = registry;
        _time = time;
        _log = log;
        _idleTimeout = idleTimeout;
    }

    public bool IsRunning => _timer is not null;

    public void Start(TimeSpan interval)
    {
        Stop();
        _stopped = false;
        _interval = interval;
        _timer = _time.CreateTimer(_ => PollSafe(), null, interval, interval);
    }

    public void Stop()
    {
        _stopped = true;
        _timer?.Dispose();
        _timer = null;
        lock (_pollLock)
        {
            _files.Clear();
            _launchResolved.Clear();
            _titleResolved.Clear();
        }
    }

    /// <summary>Moves the next pass to <paramref name="delay"/> from now (then the usual interval); several calls in a row debounce. No-op when stopped.</summary>
    public void PollSoon(TimeSpan delay)
    {
        try
        {
            _timer?.Change(delay, _interval);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Dispose() => Stop();

    /// <summary>One pass over all transcripts; public for tests. Not re-entrant: a pass still running makes this a no-op.</summary>
    public void Poll()
    {
        if (_stopped || !Monitor.TryEnter(_pollLock))
            return;
        try
        {
            IReadOnlyList<ClaudeSession> sessions = _registry.GetSnapshot();
            HashSet<string> keys = new(StringComparer.Ordinal);
            foreach (ClaudeSession session in sessions)
            {
                keys.Add(session.SessionId);
                foreach (RunningTask task in session.Tasks)
                {
                    if (task.Kind == TaskKind.Subagent)
                        keys.Add(AgentKey(session.SessionId, task.Id));
                }
            }
            foreach (string gone in _files.Keys.Except(keys).ToList())
                _files.Remove(gone);
            _launchResolved.RemoveWhere(x => !keys.Contains(x));
            _titleResolved.RemoveWhere(x => !keys.Contains(x));
            foreach (ClaudeSession session in sessions)
            {
                if (_stopped)
                    return;
                if (string.IsNullOrEmpty(session.TranscriptPath))
                    continue;
                try
                {
                    ResolveLaunchCwd(session.SessionId, session.TranscriptPath);
                    ResolveTitle(session.SessionId, session.TranscriptPath);
                    PollFile(session.SessionId, session.TranscriptPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Being rotated, locked or deleted: try again next time.
                }
                foreach (RunningTask task in session.Tasks)
                {
                    if (task.Kind != TaskKind.Subagent || AgentTranscriptPath(session.TranscriptPath, task.Id) is not { } agentPath)
                        continue;
                    try
                    {
                        PollAgentFile(session.SessionId, task.Id, agentPath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }
                }
            }
            _registry.RemoveIdleSessions(_time.GetUtcNow() - _idleTimeout);
        }
        finally
        {
            Monitor.Exit(_pollLock);
        }
    }

    /// <summary>Task endings found in one transcript line; empty for any other line.</summary>
    public static IReadOnlyList<TaskNotification> ParseLine(string line)
    {
        if (!line.Contains("task-notification", StringComparison.Ordinal) || !line.Contains("queue-operation", StringComparison.Ordinal))
            return [];
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
            return [];
        }
        // Only the queue line: the same text repeats later in a user message, and a user may quote one too.
        if (root is null || root.GetString("type") != "queue-operation" || root.GetString("operation") != "enqueue"
            || root.GetString("content") is not { } content)
            return [];
        List<TaskNotification> result = [];
        foreach (Match block in NotificationRegex().Matches(content))
        {
            Match id = TaskIdRegex().Match(block.Groups[1].Value);
            if (!id.Success || id.Groups[1].Value.Length == 0)
                continue;
            Match status = StatusRegex().Match(block.Groups[1].Value);
            result.Add(new TaskNotification(id.Groups[1].Value, status.Success ? status.Groups[1].Value : ""));
        }
        return result;
    }

    /// <summary>Transcript of a subagent: <c>&lt;dir&gt;/&lt;session&gt;/subagents/agent-&lt;id&gt;.jsonl</c> beside <c>&lt;dir&gt;/&lt;session&gt;.jsonl</c>.</summary>
    public static string? AgentTranscriptPath(string sessionTranscriptPath, string agentId)
    {
        string? dir = Path.GetDirectoryName(sessionTranscriptPath);
        string name = Path.GetFileNameWithoutExtension(sessionTranscriptPath);
        if (string.IsNullOrEmpty(dir) || name.Length == 0 || agentId.Length == 0
            || agentId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || agentId.Contains("..", StringComparison.Ordinal))
            return null;
        return Path.Combine(dir, name, "subagents", $"agent-{agentId}.jsonl");
    }

    /// <summary>Most lines of a transcript head scanned for a <c>cwd</c>.</summary>
    private const int MaxLaunchCwdLines = 200;

    /// <summary>
    /// <c>cwd</c> of the first transcript line that has one: the folder the session was started in. Reads from the
    /// start and stops at the first match. <paramref name="final"/> is false when the file is missing or has fewer than
    /// <see cref="MaxLaunchCwdLines"/> lines and none has a <c>cwd</c> yet (still being written): ask again later.
    /// </summary>
    public static string? ReadLaunchCwd(string path, out bool final)
    {
        final = false;
        FileInfo info = new(path);
        if (!info.Exists)
            return null;
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new(stream, Encoding.UTF8);
        for (int i = 0; i < MaxLaunchCwdLines; i++)
        {
            string? line = reader.ReadLine();
            if (line is null)
                return null;
            if (!line.Contains("\"cwd\"", StringComparison.Ordinal))
                continue;
            try
            {
                if ((JsonNode.Parse(line) as JsonObject).GetString("cwd") is { Length: > 0 } cwd)
                {
                    final = true;
                    return cwd;
                }
            }
            catch (JsonException)
            {
                // Last line still being written.
            }
        }
        final = true;
        return null;
    }

    private void ResolveLaunchCwd(string sessionId, string path)
    {
        if (_launchResolved.Contains(sessionId))
            return;
        string? cwd = ReadLaunchCwd(path, out bool final);
        if (cwd is not null)
            _registry.SetLaunchCwd(sessionId, cwd);
        if (final)
            _launchResolved.Add(sessionId);
    }

    /// <summary>
    /// Session title from one transcript line: <c>custom-title</c> (<c>customTitle</c>, user rename) or <c>ai-title</c>
    /// (<c>aiTitle</c>); <c>null</c> for any other line or an empty title.
    /// </summary>
    public static SessionTitle? ParseTitle(string line)
    {
        if (!line.Contains("-title\"", StringComparison.Ordinal))
            return null;
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
        if (root is null)
            return null;
        (TitleKind kind, string? text) = root.GetString("type") switch
        {
            "custom-title" => (TitleKind.Custom, root.GetString("customTitle")),
            "ai-title" => (TitleKind.Ai, root.GetString("aiTitle")),
            _ => (TitleKind.Ai, null),
        };
        return string.IsNullOrWhiteSpace(text) ? null : new SessionTitle(kind, text.Trim());
    }

    /// <summary>
    /// Latest custom and AI title of a whole transcript, streamed line by line (it can be large). <c>null</c> when the
    /// file is missing or has none of that kind.
    /// </summary>
    public static (string? Custom, string? Ai) ReadLatestTitles(string path)
    {
        if (!File.Exists(path))
            return (null, null);
        string? custom = null;
        string? ai = null;
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (ParseTitle(line) is not { } title)
                continue;
            if (title.Kind == TitleKind.Custom)
                custom = title.Text;
            else
                ai = title.Text;
        }
        return (custom, ai);
    }

    private void ResolveTitle(string sessionId, string path)
    {
        if (_titleResolved.Contains(sessionId) || !File.Exists(path))
            return;
        (string? custom, string? ai) = ReadLatestTitles(path);
        if (ai is not null)
            _registry.SetTitle(sessionId, TitleKind.Ai, ai);
        if (custom is not null)
            _registry.SetTitle(sessionId, TitleKind.Custom, custom);
        _titleResolved.Add(sessionId);
    }

    private static string AgentKey(string sessionId, string agentId) => sessionId + "/" + agentId;

    /// <summary>
    /// A discovered session whose last decisive transcript line says nothing but whose transcript was written this
    /// recently counts as running: the write that discovered it is the turn going on.
    /// </summary>
    public static readonly TimeSpan DiscoveredActiveWindow = TimeSpan.FromSeconds(30);

    /// <summary>How often the meta file of a subagent whose transcript did not grow is read for <c>finished</c>.</summary>
    public static readonly TimeSpan AgentMetaCheckInterval = TimeSpan.FromSeconds(30);

    private void PollFile(string sessionId, string path)
    {
        FileInfo info = new(path);
        if (!info.Exists)
            return;
        DateTimeOffset written = new(info.LastWriteTimeUtc, TimeSpan.Zero);
        _registry.Touch(sessionId, written);
        // First sight of a session still Unknown (tail read, e.g. after a tray restart): its turn-start line is usually older than the tail, so
        // the state comes from the newest decisive line of the tail (InferMainState never overrides a hook state).
        bool discovered = false;
        bool infer = (!_files.TryGetValue(sessionId, out FileState? known) || known.Path != path)
                     && _registry.NeedsInferredMainState(sessionId, out discovered);
        (MainSessionState State, DateTimeOffset At)? latest = null;
        ReadAppended(sessionId, path, info, line =>
        {
            ProcessMainLine(sessionId, line);
            if (infer && ParseMainState(line) is { } parsed)
                latest = parsed;
        });
        if (!infer)
            return;
        if (latest is { } found)
            _registry.InferMainState(sessionId, found.State, found.At);
        else if (discovered && _time.GetUtcNow() - written <= DiscoveredActiveWindow) // a fresh hooked session may be idle
            _registry.InferMainState(sessionId, MainSessionState.Running, written);
    }

    private void PollAgentFile(string sessionId, string agentId, string path)
    {
        FileInfo info = new(path);
        if (!info.Exists)
            return;
        string key = AgentKey(sessionId, agentId);
        if (_files.TryGetValue(key, out FileState? known) && known.Path == path && known.Offset == info.Length)
        {
            // Idle transcript: the meta file says whether the agent ended (a missed task-notification and
            // SubagentStop would otherwise keep it listed until the stale timeout). Read it now and then only.
            DateTimeOffset now = _time.GetUtcNow();
            if (now - known.MetaCheckedAt < AgentMetaCheckInterval)
                return;
            known.MetaCheckedAt = now;
            if (SessionDiscoveryWatcher.ReadAgentMeta(path) is { IsFinished: true })
            {
                _log?.Info($"Agent {agentId} ended (meta finished)");
                _registry.CompleteTask(sessionId, agentId);
            }
            return;
        }
        ReadAppended(key, path, info, line =>
        {
            if (ParseContextTokens(line, sidechain: true) is long tokens)
                _registry.SetTaskContextTokens(sessionId, agentId, tokens);
            if (ParseAgentActivity(line) is { Activity: { } activity } parsed)
                _registry.SetTaskLastActivity(sessionId, agentId, activity, parsed.Text);
        });
    }

    private void ReadAppended(string key, string path, FileInfo info, Action<string> onLine)
    {
        if (!_files.TryGetValue(key, out FileState? state) || state.Path != path)
        {
            long start = Math.Max(0, info.Length - InitialTailBytes);
            state = new FileState(path) { Offset = start, SkipToNewline = start > 0 };
            _files[key] = state;
        }
        if (info.Length < state.Offset)
        {
            // Rewritten from scratch: read it again from the start.
            state.Offset = 0;
            state.Pending.SetLength(0);
            state.SkipToNewline = false;
        }
        if (info.Length == state.Offset)
            return;

        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Seek(state.Offset, SeekOrigin.Begin);
        byte[] buffer = new byte[(int)Math.Min(MaxReadBytes, stream.Length - state.Offset)];
        int read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        state.Offset += read;
        ProcessBytes(state, buffer.AsSpan(0, read), onLine);
    }

    /// <summary>
    /// Context window size from an <c>assistant</c> line whose <c>isSidechain</c> equals <paramref name="sidechain"/>:
    /// <c>input_tokens + cache_creation_input_tokens + cache_read_input_tokens + output_tokens</c> of <c>message.usage</c>
    /// (missing fields count 0); <c>null</c> for any other line or one without usage.
    /// </summary>
    public static long? ParseContextTokens(string line, bool sidechain)
    {
        if (!line.Contains("\"usage\"", StringComparison.Ordinal) || !line.Contains("\"assistant\"", StringComparison.Ordinal))
            return null;
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
        if (root is null || root.GetString("type") != "assistant" || root.GetBool("isSidechain") != sidechain
            || (root["message"] as JsonObject)?["usage"] is not JsonObject usage)
            return null;
        return Count(usage, "input_tokens") + Count(usage, "cache_creation_input_tokens")
            + Count(usage, "cache_read_input_tokens") + Count(usage, "output_tokens");

        static long Count(JsonObject usage, string name)
            => usage[name] is JsonValue value && value.TryGetValue(out long count) && count > 0 ? count : 0;
    }

    /// <summary>Longest activity text kept; longer texts end with an ellipsis.</summary>
    public const int MaxActivityLength = 200;

    /// <summary>
    /// Latest activity of a subagent from one <c>assistant</c> line of its transcript (<c>isSidechain</c> true): the last
    /// content block that is not <c>thinking</c>. A <c>text</c> block gives its first non-empty line; a <c>tool_use</c>
    /// block a short description (<see cref="DescribeToolUse"/>). <c>null</c> for any other line or nothing to show.
    /// </summary>
    public static string? ParseLastActivity(string line) => ParseAgentActivity(line)?.Activity;

    /// <summary>First line of the last <c>text</c> block of a subagent <c>assistant</c> line, tool calls ignored; <c>null</c> when it has none.</summary>
    public static string? ParseLastText(string line) => ParseAgentActivity(line)?.Text;

    /// <summary>What one subagent transcript line says: <see cref="ParseLastActivity"/> and <see cref="ParseLastText"/> from a single parse.</summary>
    public readonly record struct AgentActivity(string? Activity, string? Text);

    /// <summary>
    /// Both activity values of one <c>assistant</c> line of a subagent transcript (<paramref name="sidechain"/> <c>true</c>) or of the
    /// main conversation (<c>false</c>); <c>null</c> for any other line.
    /// </summary>
    public static AgentActivity? ParseAgentActivity(string line, bool sidechain = true)
    {
        if (!line.Contains("\"assistant\"", StringComparison.Ordinal) || !line.Contains("\"content\"", StringComparison.Ordinal))
            return null;
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
        if (root is null || root.GetString("type") != "assistant" || root.GetBool("isSidechain") != sidechain
            || (root["message"] as JsonObject)?["content"] is not JsonArray content)
            return null;
        string? activity = null;
        string? text = null;
        bool activityFound = false;
        for (int i = content.Count - 1; i >= 0 && text is null; i--)
        {
            if (content[i] is not JsonObject block)
                continue;
            switch (block.GetString("type"))
            {
                case "text":
                    string? line0 = Cap(FirstLine(block.GetString("text")));
                    text = line0;
                    if (!activityFound)
                    {
                        activity = line0;
                        activityFound = true;
                    }
                    break;
                case "tool_use" when !activityFound:
                    activity = Cap(DescribeToolUse(block.GetString("name"), block["input"] as JsonObject));
                    activityFound = true;
                    break;
            }
        }
        return new AgentActivity(activity, text);
    }

    /// <summary>Short description of a tool call: the command for shells, file name for file tools, pattern for searches.</summary>
    private static string? DescribeToolUse(string? name, JsonObject? input)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        string? description = FirstLine(input.GetString("description"));
        switch (name)
        {
            case "Bash" or "PowerShell":
                return description ?? FirstLine(input.GetString("command")) ?? name;
            case "Read" or "Edit" or "Write" or "NotebookEdit":
                string? path = input.GetString("file_path") ?? input.GetString("notebook_path");
                string file = string.IsNullOrWhiteSpace(path) ? "" : Path.GetFileName(path.Replace('\\', '/').TrimEnd('/'));
                return file.Length > 0 ? $"{name} {file}" : name;
            case "Grep" or "Glob":
                return FirstLine(input.GetString("pattern")) is { } pattern ? $"{name} {pattern}" : name;
            default:
                return description is null ? name : $"{name}: {description}";
        }
    }

    private static string? FirstLine(string? text)
    {
        if (text is null)
            return null;
        foreach (string part in text.Split('\n'))
        {
            string trimmed = part.Trim();
            if (trimmed.Length > 0)
                return trimmed;
        }
        return null;
    }

    private static string? Cap(string? text)
        => text is null || text.Length <= MaxActivityLength ? text : text[..(MaxActivityLength - 1)].TrimEnd() + "\u2026";

    /// <summary>A session title line of a transcript.</summary>
    public readonly record struct SessionTitle(TitleKind Kind, string Text);

    /// <summary>What a main-conversation transcript line says about the main turn.</summary>
    public enum MainLineKind
    {
        /// <summary>An assistant message: the turn is running.</summary>
        Assistant,

        /// <summary>The user pressed Esc: the turn ended without a <c>Stop</c> hook.</summary>
        Interrupt,
    }

    /// <summary>A main-conversation line that tells the turn state, with its write time.</summary>
    public readonly record struct MainLine(MainLineKind Kind, DateTimeOffset At);

    private const string InterruptMarker = "[Request interrupted by user";

    /// <summary>
    /// Main turn state told by one main-conversation line (not a sidechain), with its <c>timestamp</c>:
    /// an <c>assistant</c> line with <c>stop_reason</c> <c>end_turn</c>/<c>stop_sequence</c> means waiting, any other
    /// assistant line running; a user interrupt means waiting; a user prompt or tool result means running. Meta user
    /// lines (<c>isMeta</c>, compact summary, local slash commands) and every other line tell nothing: <c>null</c>.
    /// </summary>
    public static (MainSessionState State, DateTimeOffset At)? ParseMainState(string line)
    {
        if (!line.Contains("\"assistant\"", StringComparison.Ordinal) && !line.Contains("\"user\"", StringComparison.Ordinal))
            return null;
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
        if (root is null || root.GetBool("isSidechain") || root["message"] is not JsonObject message)
            return null;
        MainSessionState state;
        switch (root.GetString("type"))
        {
            case "assistant":
                state = message.GetString("stop_reason") is "end_turn" or "stop_sequence" ? MainSessionState.Waiting : MainSessionState.Running;
                break;
            case "user" when root.GetBool("isMeta") || root.GetBool("isCompactSummary"):
                return null;
            case "user" when IsInterrupt(root):
                state = MainSessionState.Waiting;
                break;
            case "user":
                if (message["content"] is JsonValue value && value.TryGetValue(out string? text)
                    && (text.StartsWith("<local-command", StringComparison.Ordinal) || text.StartsWith("<command-", StringComparison.Ordinal)))
                    return null; // a local slash command (/compact, /model...): no model turn
                state = MainSessionState.Running;
                break;
            default:
                return null;
        }
        return DateTimeOffset.TryParse(root.GetString("timestamp"), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out DateTimeOffset at) ? (state, at) : null;
    }

    /// <summary>Assistant message or user interrupt of the main conversation (not a sidechain); <c>null</c> for any other line.</summary>
    public static MainLine? ParseMainLine(string line)
    {
        // Cheap filter first: most lines are neither and some are huge.
        bool maybeAssistant = line.Contains("\"assistant\"", StringComparison.Ordinal);
        if (!maybeAssistant && !line.Contains("Request interrupted by user", StringComparison.Ordinal))
            return null;
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
        if (root is null || root.GetBool("isSidechain"))
            return null;
        MainLineKind kind;
        switch (root.GetString("type"))
        {
            case "assistant":
                kind = MainLineKind.Assistant;
                break;
            case "user" when IsInterrupt(root):
                kind = MainLineKind.Interrupt;
                break;
            default:
                return null;
        }
        return DateTimeOffset.TryParse(root.GetString("timestamp"), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out DateTimeOffset at) ? new MainLine(kind, at) : null;
    }

    private static bool IsInterrupt(JsonObject root)
    {
        JsonNode? content = (root["message"] as JsonObject)?["content"];
        if (content is JsonValue value)
            return value.TryGetValue(out string? text) && text.StartsWith(InterruptMarker, StringComparison.Ordinal);
        if (content is JsonArray items)
        {
            foreach (JsonNode? item in items)
            {
                if (item is JsonObject obj && obj.GetString("type") == "text"
                    && obj.GetString("text") is { } t && t.StartsWith(InterruptMarker, StringComparison.Ordinal))
                    return true;
            }
        }
        return false;
    }

    private void ProcessBytes(FileState state, ReadOnlySpan<byte> data, Action<string> onLine)
    {
        while (data.Length > 0)
        {
            int newline = data.IndexOf((byte)'\n');
            if (newline < 0)
            {
                if (!state.SkipToNewline)
                {
                    state.Pending.Write(data);
                    if (state.Pending.Length > MaxPendingBytes)
                    {
                        state.Pending.SetLength(0);
                        state.SkipToNewline = true;
                    }
                }
                return;
            }
            ReadOnlySpan<byte> part = data[..newline];
            data = data[(newline + 1)..];
            if (state.SkipToNewline)
            {
                state.SkipToNewline = false;
                continue;
            }
            string line;
            if (state.Pending.Length > 0)
            {
                state.Pending.Write(part);
                line = Encoding.UTF8.GetString(state.Pending.GetBuffer(), 0, (int)state.Pending.Length);
                state.Pending.SetLength(0);
            }
            else
            {
                line = Encoding.UTF8.GetString(part);
            }
            onLine(line);
        }
    }

    private void ProcessMainLine(string sessionId, string line)
    {
        foreach (TaskNotification notification in ParseLine(line))
        {
            _log?.Info($"Task {notification.TaskId} ended ({notification.Status})");
            _registry.CompleteTask(sessionId, notification.TaskId);
        }
        if (ParseMainLine(line) is MainLine main)
        {
            if (main.Kind == MainLineKind.Interrupt)
                _registry.MarkMainWaiting(sessionId, main.At);
            else
                _registry.MarkMainActive(sessionId, main.At);
        }
        if (ParseTitle(line) is { } title)
            _registry.SetTitle(sessionId, title.Kind, title.Text);
        if (ParseContextTokens(line, sidechain: false) is long tokens)
            _registry.SetContextTokens(sessionId, tokens);
        if (ParseAgentActivity(line, sidechain: false) is { Activity: { } activity } parsed)
            _registry.SetMainActivity(sessionId, activity, parsed.Text);
    }

    private void PollSafe()
    {
        if (_stopped)
            return;
        try
        {
            Poll();
        }
        catch (Exception ex)
        {
            _log?.Error("Transcript poll failed", ex);
        }
    }

    private sealed class FileState(string path)
    {
        public string Path { get; } = path;

        public long Offset { get; set; }

        /// <summary>Bytes of the last line read, still waiting for its newline.</summary>
        public MemoryStream Pending { get; } = new();

        /// <summary>Started in the middle of a line (tail read or dropped long line): ignore up to the next newline.</summary>
        public bool SkipToNewline { get; set; }

        /// <summary>Last read of a subagent's meta file for <c>finished</c> (subagent transcripts only).</summary>
        public DateTimeOffset MetaCheckedAt { get; set; } = DateTimeOffset.MinValue;
    }
}
