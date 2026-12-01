using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ClaudeUsageTray.Diagnostics;
using ClaudeUsageTray.Tasks.Models;

namespace ClaudeUsageTray.Tasks;

/// <summary>
/// Polls the transcript (<c>.jsonl</c>) of every session in the <see cref="TaskRegistry"/> and reads only what was
/// appended since the last poll. A <c>queue-operation</c> line carrying a <c>&lt;task-notification&gt;</c> ends that
/// task (no hook reports the end of a background shell). A line still being written is kept until its newline
/// arrives. The transcript write time counts as session activity; sessions idle longer than the timeout and without
/// tasks are dropped (closed terminal, crash: no <c>SessionEnd</c>).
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
    private ITimer? _timer;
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
        _timer = _time.CreateTimer(_ => PollSafe(), null, interval, interval);
    }

    public void Stop()
    {
        _stopped = true;
        _timer?.Dispose();
        _timer = null;
        lock (_pollLock)
            _files.Clear();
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
            foreach (string gone in _files.Keys.Except(sessions.Select(x => x.SessionId)).ToList())
                _files.Remove(gone);
            foreach (ClaudeSession session in sessions)
            {
                if (_stopped)
                    return;
                if (string.IsNullOrEmpty(session.TranscriptPath))
                    continue;
                try
                {
                    PollFile(session.SessionId, session.TranscriptPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Being rotated, locked or deleted: try again next time.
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
        if (root is null || GetString(root, "type") != "queue-operation" || GetString(root, "operation") != "enqueue"
            || GetString(root, "content") is not { } content)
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

    private void PollFile(string sessionId, string path)
    {
        FileInfo info = new(path);
        if (!info.Exists)
            return;
        _registry.Touch(sessionId, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero));

        if (!_files.TryGetValue(sessionId, out FileState? state) || state.Path != path)
        {
            long start = Math.Max(0, info.Length - InitialTailBytes);
            state = new FileState(path) { Offset = start, SkipToNewline = start > 0 };
            _files[sessionId] = state;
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
        ProcessBytes(sessionId, state, buffer.AsSpan(0, read));
    }

    private void ProcessBytes(string sessionId, FileState state, ReadOnlySpan<byte> data)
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
            foreach (TaskNotification notification in ParseLine(line))
            {
                _log?.Info($"Task {notification.TaskId} ended ({notification.Status})");
                _registry.CompleteTask(sessionId, notification.TaskId);
            }
        }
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

    private static string? GetString(JsonObject obj, string name)
        => obj[name] is JsonValue value && value.TryGetValue(out string? s) ? s : null;

    private sealed class FileState(string path)
    {
        public string Path { get; } = path;

        public long Offset { get; set; }

        /// <summary>Bytes of the last line read, still waiting for its newline.</summary>
        public MemoryStream Pending { get; } = new();

        /// <summary>Started in the middle of a line (tail read or dropped long line): ignore up to the next newline.</summary>
        public bool SkipToNewline { get; set; }
    }
}
