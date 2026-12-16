using ClaudeUsageTray.Tasks.Enums;
using ClaudeUsageTray.Tasks.Models;

namespace ClaudeUsageTray.Tasks;

/// <summary>
/// Open Claude Code sessions and their background tasks, fed by hook calls (<see cref="Apply"/>) and transcript
/// notifications (<see cref="CompleteTask"/>). A session is created lazily by the first event carrying its
/// <c>session_id</c> (<c>SessionStart</c> does not reach <c>http</c> hooks). Thread-safe; <see cref="Changed"/> is
/// raised outside the lock on the thread that made the change.
/// </summary>
public sealed class TaskRegistry
{
    /// <summary>Per session, how many stopped/pending agent IDs are remembered before the oldest are forgotten.</summary>
    private const int MaxRememberedAgents = 256;

    /// <summary>
    /// A session whose transcript and hooks have been quiet this long is dropped even if it still lists tasks: its
    /// Claude Code process is gone and the end notice of those tasks will never arrive.
    /// </summary>
    public static readonly TimeSpan StaleSessionTimeout = TimeSpan.FromHours(4);

    /// <summary>
    /// Shorter <see cref="StaleSessionTimeout"/> for a session holding cron jobs: a cron job only lives in its session
    /// and fires at least hourly in practice (each run brings hooks), so an hour of silence means the session is gone.
    /// </summary>
    public static readonly TimeSpan CronSessionTimeout = TimeSpan.FromHours(1);

    private readonly object _lock = new();
    private readonly TimeProvider _time;
    private readonly Dictionary<string, SessionState> _sessions = new(StringComparer.Ordinal);
    private long _nextOrder;
    /// <summary>Sessions ended by <c>SessionEnd</c> and when (tray clock): a transcript write right after the end must not bring them back.</summary>
    private readonly Dictionary<string, DateTimeOffset> _ended = new(StringComparer.Ordinal);

    /// <summary>How long after <c>SessionEnd</c> <see cref="DiscoverSession"/> ignores the session.</summary>
    public static readonly TimeSpan EndedDiscoveryGrace = TimeSpan.FromMinutes(2);

    public TaskRegistry(TimeProvider time)
    {
        _time = time;
    }

    /// <summary>Raised after any visible change (tasks, sessions, cwd); not for a mere activity timestamp.</summary>
    public event EventHandler? Changed;

    public void Apply(HookEvent e)
    {
        bool changed;
        lock (_lock)
            changed = ApplyLocked(e);
        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The folder the session was started in, read from its transcript: becomes <see cref="ClaudeSession.Cwd"/> and
    /// is never overwritten by a hook again.
    /// </summary>
    public void SetLaunchCwd(string sessionId, string cwd)
    {
        bool changed = false;
        lock (_lock)
        {
            if (!string.IsNullOrEmpty(cwd) && _sessions.TryGetValue(sessionId, out SessionState? session) && !session.LaunchCwdKnown)
            {
                session.LaunchCwdKnown = true;
                changed = session.Cwd != cwd;
                session.Cwd = cwd;
            }
        }
        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A transcript said the task ended (completed, failed or killed).</summary>
    public void CompleteTask(string sessionId, string taskId)
    {
        bool changed = false;
        lock (_lock)
        {
            if (_sessions.TryGetValue(sessionId, out SessionState? session))
            {
                changed = session.RemoveTask(taskId);
                // DiscoverSubagent must not bring an agent back from its last transcript writes.
                Remember(session.StoppedAgents, taskId, _time.GetUtcNow());
            }
        }
        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The main transcript got an assistant message written at <paramref name="at"/>: a turn not started by a user
    /// prompt (e.g. resumed by a background task notification) is running. Only flips a <see cref="MainSessionState.Waiting"/>
    /// session whose wait began before <paramref name="at"/>, so the last reply of the turn that just ended does not count.
    /// Also flips <see cref="MainSessionState.AwaitingUser"/> back to running: a granted permission has no hook of its own,
    /// the next assistant message is the first sign the turn went on.
    /// </summary>
    public void MarkMainActive(string sessionId, DateTimeOffset at)
    {
        bool changed = false;
        lock (_lock)
        {
            if (_sessions.TryGetValue(sessionId, out SessionState? session)
                && session.MainState is MainSessionState.Waiting or MainSessionState.AwaitingUser && at > session.MainStateSince)
            {
                session.SetMainState(MainSessionState.Running, _time.GetUtcNow()); // tray clock: transcript time may differ
                if (at > session.LastActivity)
                    session.LastActivity = at;
                changed = true;
            }
        }
        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The user interrupted the main turn (Esc sends no <c>Stop</c> hook); the transcript line was written at <paramref name="at"/>.
    /// Only flips a <see cref="MainSessionState.Running"/> or <see cref="MainSessionState.AwaitingUser"/> session whose state began before <paramref name="at"/>,
    /// so an interrupt of an earlier turn does not end a newer one.
    /// </summary>
    public void MarkMainWaiting(string sessionId, DateTimeOffset at)
    {
        bool changed = false;
        lock (_lock)
        {
            if (_sessions.TryGetValue(sessionId, out SessionState? session)
                && session.MainState is MainSessionState.Running or MainSessionState.AwaitingUser && at > session.MainStateSince)
            {
                session.SetMainState(MainSessionState.Waiting, _time.GetUtcNow());
                changed = true;
            }
        }
        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Sets the context window size of the main conversation, read from its transcript.</summary>
    public void SetContextTokens(string sessionId, long tokens)
    {
        bool changed = false;
        lock (_lock)
        {
            if (_sessions.TryGetValue(sessionId, out SessionState? session) && session.ContextTokens != tokens)
            {
                session.ContextTokens = tokens;
                changed = true;
            }
        }
        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Sets the context window size of a running task (a subagent), read from its own transcript.</summary>
    public void SetTaskContextTokens(string sessionId, string taskId, long tokens)
    {
        bool changed = false;
        lock (_lock)
        {
            if (_sessions.TryGetValue(sessionId, out SessionState? session))
            {
                int index = session.Tasks.FindIndex(x => x.Id == taskId);
                if (index >= 0 && session.Tasks[index].ContextTokens != tokens)
                {
                    session.Tasks[index] = session.Tasks[index] with { ContextTokens = tokens };
                    changed = true;
                }
            }
        }
        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Sets the latest activity of a running task (a subagent), read from its own transcript; <paramref name="text"/>,
    /// the latest text block, is kept unchanged when <c>null</c> (a tool call).
    /// </summary>
    public void SetTaskLastActivity(string sessionId, string taskId, string activity, string? text = null)
    {
        bool changed = false;
        lock (_lock)
        {
            if (_sessions.TryGetValue(sessionId, out SessionState? session))
            {
                int index = session.Tasks.FindIndex(x => x.Id == taskId);
                RunningTask? task = index >= 0 ? session.Tasks[index] : null;
                if (task is not null && (task.LastActivity != activity || (text is not null && task.LastText != text)))
                {
                    session.Tasks[index] = task with { LastActivity = activity, LastText = text ?? task.LastText };
                    changed = true;
                }
            }
        }
        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Sets the latest activity of the main conversation, read from its transcript; <paramref name="text"/>, the latest text block,
    /// is kept unchanged when <c>null</c> (a tool call). Cleared when the next user prompt starts a turn.
    /// </summary>
    public void SetMainActivity(string sessionId, string activity, string? text = null)
    {
        bool changed = false;
        lock (_lock)
        {
            if (_sessions.TryGetValue(sessionId, out SessionState? session)
                && (session.MainActivity != activity || (text is not null && session.MainActivityText != text)))
            {
                session.MainActivity = activity;
                session.MainActivityText = text ?? session.MainActivityText;
                changed = true;
            }
        }
        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Stores the session title read from its transcript; <see cref="TitleKind.Custom"/> wins over <see cref="TitleKind.Ai"/>.</summary>
    public void SetTitle(string sessionId, TitleKind kind, string title)
    {
        bool changed = false;
        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(title) && _sessions.TryGetValue(sessionId, out SessionState? session))
            {
                string? before = session.CustomTitle ?? session.AiTitle;
                if (kind == TitleKind.Custom)
                    session.CustomTitle = title;
                else
                    session.AiTitle = title;
                changed = before != (session.CustomTitle ?? session.AiTitle);
            }
        }
        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Marks activity seen outside hooks (transcript written at <paramref name="at"/>).</summary>
    public void Touch(string sessionId, DateTimeOffset at)
    {
        lock (_lock)
        {
            if (_sessions.TryGetValue(sessionId, out SessionState? session) && at > session.LastActivity)
                session.LastActivity = at;
        }
    }

    /// <summary>Whether the session is in the registry.</summary>
    public bool Contains(string sessionId)
    {
        lock (_lock)
            return _sessions.ContainsKey(sessionId);
    }

    /// <summary>
    /// Adds a session found by its transcript being written (no hook seen yet), with its transcript path and
    /// <paramref name="at"/> as activity. Does nothing when the session is already known: hook data wins.
    /// Returns whether it was added.
    /// </summary>
    public bool DiscoverSession(string sessionId, string transcriptPath, DateTimeOffset at)
    {
        lock (_lock)
        {
            if (_sessions.ContainsKey(sessionId))
                return false;
            DateTimeOffset now = _time.GetUtcNow();
            foreach (string old in _ended.Where(x => now - x.Value >= EndedDiscoveryGrace).Select(x => x.Key).ToList())
                _ended.Remove(old);
            if (_ended.ContainsKey(sessionId))
                return false; // Claude Code may still append to the transcript just after SessionEnd
            _sessions.Add(sessionId, new SessionState(sessionId, _nextOrder++) { TranscriptPath = transcriptPath, LastActivity = at, Discovered = true });
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Whether the session's main state is still <see cref="MainSessionState.Unknown"/> (no prompt or <c>Stop</c> hook
    /// told it yet, e.g. created by a tool hook after a tray restart): the transcript should tell it (<see cref="InferMainState"/>).
    /// <paramref name="discovered"/>: the session was added by <see cref="DiscoverSession"/> (a transcript write).
    /// </summary>
    public bool NeedsInferredMainState(string sessionId, out bool discovered)
    {
        lock (_lock)
        {
            bool found = _sessions.TryGetValue(sessionId, out SessionState? session);
            discovered = found && session!.Discovered;
            return found && session!.MainState == MainSessionState.Unknown;
        }
    }

    /// <summary>
    /// Main state of a discovered session read from its transcript (<paramref name="since"/>: transcript time of the line
    /// that told it). Only sets a session still <see cref="MainSessionState.Unknown"/>: a state set by hooks wins.
    /// </summary>
    public void InferMainState(string sessionId, MainSessionState state, DateTimeOffset since)
    {
        bool changed = false;
        lock (_lock)
        {
            if (state != MainSessionState.Unknown && _sessions.TryGetValue(sessionId, out SessionState? session)
                && session.MainState == MainSessionState.Unknown)
                changed = session.SetMainState(state, since);
        }
        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Whether the session lists a task with this id.</summary>
    public bool HasTask(string sessionId, string taskId)
    {
        lock (_lock)
            return _sessions.TryGetValue(sessionId, out SessionState? session) && session.Tasks.Any(x => x.Id == taskId);
    }

    /// <summary>
    /// Whether the session knows the agent: listed as a task, already ended or stopped (its last transcript writes
    /// must not add it again), or <c>SubagentStart</c> seen so its <c>PostToolUse</c> will add it.
    /// <c>false</c> for an unknown session.
    /// </summary>
    public bool IsAgentKnown(string sessionId, string agentId)
    {
        lock (_lock)
            return _sessions.TryGetValue(sessionId, out SessionState? session) && IsAgentKnownLocked(session, agentId);
    }

    /// <summary>
    /// Adds a running background subagent found by its transcript being written (launched before the tray started,
    /// so its <c>PostToolUse</c> hook was missed). The id is the agent id, as the hook and <c>&lt;task-notification&gt;</c>
    /// use, so their end signals remove it. Does nothing for an unknown session or a known agent (<see cref="IsAgentKnown"/>):
    /// hook data wins. Returns whether it was added.
    /// </summary>
    public bool DiscoverSubagent(string sessionId, string agentId, string description, string? model, DateTimeOffset startedAt)
    {
        lock (_lock)
        {
            if (!_sessions.TryGetValue(sessionId, out SessionState? session) || IsAgentKnownLocked(session, agentId))
                return false;
            session.PendingAgents.Remove(agentId);
            session.Tasks.Add(new RunningTask
            {
                Id = agentId,
                Kind = TaskKind.Subagent,
                Description = description,
                Model = model,
                StartedAt = startedAt,
            });
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Whether the agent is remembered as ended or stopped (<see cref="CompleteTask"/>, <c>SubagentStop</c>, <c>TaskStop</c>).</summary>
    public bool IsAgentStopped(string sessionId, string agentId)
    {
        lock (_lock)
            return _sessions.TryGetValue(sessionId, out SessionState? session) && session.StoppedAgents.ContainsKey(agentId);
    }

    /// <summary>
    /// Lists again an ended background subagent that was resumed (<c>SendMessage</c> to a finished agent keeps its id),
    /// found by its transcript being written again while its meta file no longer says <c>finished</c>. Writes within
    /// <see cref="ReviveGrace"/> of the end are the ended run's last lines, not a resume. The next end signal of the
    /// same id removes it again. Returns whether it was added.
    /// </summary>
    public bool ReviveSubagent(string sessionId, string agentId, string description, string? model)
    {
        DateTimeOffset now = _time.GetUtcNow();
        lock (_lock)
        {
            if (!_sessions.TryGetValue(sessionId, out SessionState? session)
                || !session.StoppedAgents.TryGetValue(agentId, out DateTimeOffset stoppedAt)
                || now - stoppedAt < ReviveGrace
                || session.Tasks.Any(x => x.Id == agentId))
                return false;
            session.StoppedAgents.Remove(agentId);
            session.Tasks.Add(new RunningTask
            {
                Id = agentId,
                Kind = TaskKind.Subagent,
                Description = description,
                Model = model,
                StartedAt = now,
            });
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>How long after an agent ended its transcript writes are still taken as that run's last lines.</summary>
    public static readonly TimeSpan ReviveGrace = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How long a <c>SubagentStart</c> waits for its <c>PostToolUse</c> before transcript discovery may list the agent.
    /// A <c>SendMessage</c> resume of an agent the registry no longer remembers (e.g. tray restarted) fires
    /// <c>SubagentStart</c> but never the <c>Agent</c> <c>PostToolUse</c>: without this the pending entry hid it for good.
    /// </summary>
    public static readonly TimeSpan PendingGrace = TimeSpan.FromSeconds(15);

    private bool IsAgentKnownLocked(SessionState session, string agentId)
        => session.StoppedAgents.ContainsKey(agentId)
           || (session.PendingAgents.TryGetValue(agentId, out DateTimeOffset pendingAt) && _time.GetUtcNow() - pendingAt < PendingGrace)
           || session.Tasks.Any(x => x.Id == agentId);

    /// <summary>
    /// Forgets cron jobs no longer alive (<see cref="CronJob.IsAlive"/>), then drops sessions with no task or cron job left, not running a main turn (nor awaiting the user's answer) and no activity since <paramref name="cutoff"/>, and
    /// any session (tasks or a running turn) with no activity for <see cref="StaleSessionTimeout"/> (<see cref="CronSessionTimeout"/> when it holds cron jobs; closed without
    /// <c>SessionEnd</c>).
    /// </summary>
    public int RemoveIdleSessions(DateTimeOffset cutoff)
    {
        int removed;
        bool prunedCrons = false;
        lock (_lock)
        {
            DateTimeOffset now = _time.GetUtcNow();
            DateTimeOffset staleCutoff = now - StaleSessionTimeout;
            foreach (SessionState session in _sessions.Values)
                prunedCrons |= session.PruneCrons(now);
            List<string> idle = _sessions.Values
                .Where(x => x.LastActivity < (x.Tasks.Count == 0 && x.Crons.Count == 0 && x.MainState is not (MainSessionState.Running or MainSessionState.AwaitingUser) ? cutoff : DateTimeOffset.MinValue) || x.LastActivity < (x.Crons.Count > 0 ? now - CronSessionTimeout : staleCutoff))
                .Select(x => x.SessionId).ToList();
            foreach (string id in idle)
                _sessions.Remove(id);
            removed = idle.Count;
        }
        if (removed > 0 || prunedCrons)
            Changed?.Invoke(this, EventArgs.Empty);
        return removed;
    }

    public void Clear()
    {
        bool changed;
        lock (_lock)
        {
            changed = _sessions.Count > 0;
            _sessions.Clear();
        }
        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Sessions ordered by first appearance, tasks oldest first.</summary>
    public IReadOnlyList<ClaudeSession> GetSnapshot()
    {
        DateTimeOffset now = _time.GetUtcNow();
        lock (_lock)
            return _sessions.Values.OrderBy(x => x.CreatedOrder).Select(x => x.ToSnapshot(now)).ToList();
    }

    private bool ApplyLocked(HookEvent e)
    {
        if (e.Kind == HookEventKind.SessionEnded)
        {
            _ended[e.SessionId] = _time.GetUtcNow();
            return _sessions.Remove(e.SessionId);
        }

        DateTimeOffset now = _time.GetUtcNow();
        bool changed = false;
        if (!_sessions.TryGetValue(e.SessionId, out SessionState? session))
        {
            session = new SessionState(e.SessionId, _nextOrder++) { LastActivity = now };
            _sessions.Add(e.SessionId, session);
            changed = true;
        }
        session.LastActivity = now;
        // Only the first hook cwd is kept (a later `cd` must not move the session); SetLaunchCwd replaces it for good.
        if (!string.IsNullOrEmpty(e.Cwd) && string.IsNullOrEmpty(session.Cwd))
        {
            session.Cwd = e.Cwd;
            changed = true;
        }
        if (!string.IsNullOrEmpty(e.TranscriptPath))
            session.TranscriptPath = e.TranscriptPath;

        switch (e.Kind)
        {
            case HookEventKind.TaskStarted when e.TaskId is not null && e.TaskKind is TaskKind kind:
                changed |= StartTask(session, e, kind, now);
                break;
            case HookEventKind.TaskStopped when e.TaskId is not null:
                Remember(session.StoppedAgents, e.TaskId, now);
                changed |= session.RemoveTask(e.TaskId);
                break;
            case HookEventKind.SubagentStarted when e.TaskId is not null:
                Remember(session.PendingAgents, e.TaskId, now);
                break;
            case HookEventKind.SubagentStopped when e.TaskId is not null:
                session.PendingAgents.Remove(e.TaskId);
                // PostToolUse of Agent may arrive after a very short agent already stopped: remember it to ignore that.
                Remember(session.StoppedAgents, e.TaskId, now);
                changed |= session.RemoveTask(e.TaskId);
                break;
            case HookEventKind.Stop:
                changed |= session.SetMainState(MainSessionState.Waiting, now);
                if (e.BackgroundTasks is not null)
                    changed |= Reconcile(session, e.BackgroundTasks);
                break;
            case HookEventKind.PromptSubmitted:
                changed |= session.ClearMainActivity(); // a new turn: the previous turn's last line is stale
                changed |= session.SetMainState(MainSessionState.Running, now);
                break;
            case HookEventKind.UserAnswered:
                changed |= session.SetMainState(MainSessionState.Running, now);
                break;
            case HookEventKind.AwaitingUser:
                changed |= session.SetMainState(MainSessionState.AwaitingUser, now);
                break;
            case HookEventKind.CronCreated when e.Cron is not null:
                session.PutCron(e.Cron, now);
                changed = true;
                break;
            case HookEventKind.CronDeleted when e.TaskId is not null:
                changed |= session.Crons.Remove(e.TaskId);
                break;
            case HookEventKind.CronsListed when e.CronJobs is not null:
                changed |= session.SyncCrons(e.CronJobs, now);
                break;
        }
        return changed;
    }

    private static bool StartTask(SessionState session, HookEvent e, TaskKind kind, DateTimeOffset now)
    {
        string id = e.TaskId!;
        DateTimeOffset startedAt = now;
        if (kind == TaskKind.Subagent)
        {
            if (session.StoppedAgents.ContainsKey(id))
                return false;
            if (session.PendingAgents.Remove(id, out DateTimeOffset pendingAt))
                startedAt = pendingAt;
        }
        if (session.Tasks.Any(x => x.Id == id))
            return false;
        session.Tasks.Add(new RunningTask
        {
            Id = id,
            Kind = kind,
            Description = e.Description ?? id,
            Model = e.Model,
            StartedAt = startedAt,
        });
        return true;
    }

    /// <summary>
    /// <c>Stop</c> lists every background task still running: shell tasks missing from it ended without a transcript
    /// notification we saw. Other kinds are left to their own end signals.
    /// </summary>
    private static bool Reconcile(SessionState session, IReadOnlyList<BackgroundTaskInfo> running)
    {
        HashSet<string> ids = running.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        return session.Tasks.RemoveAll(x => x.Kind == TaskKind.Shell && !ids.Contains(x.Id)) > 0;
    }

    private static void Remember(Dictionary<string, DateTimeOffset> set, string id, DateTimeOffset at)
    {
        set[id] = at;
        if (set.Count <= MaxRememberedAgents)
            return;
        foreach (string old in set.OrderBy(x => x.Value).Take(set.Count - MaxRememberedAgents).Select(x => x.Key).ToList())
            set.Remove(old);
    }

    private sealed class SessionState(string sessionId, long createdOrder)
    {
        public string SessionId { get; } = sessionId;

        public long CreatedOrder { get; } = createdOrder;

        public string? Cwd { get; set; }

        /// <summary><see cref="Cwd"/> is the launch folder from the transcript, not a hook guess.</summary>
        public bool LaunchCwdKnown { get; set; }

        public string? TranscriptPath { get; set; }

        /// <summary>Added by <see cref="DiscoverSession"/> (transcript write), not by a hook.</summary>
        public bool Discovered { get; init; }

        /// <summary>Latest <c>custom-title</c> (user rename); shown in preference to <see cref="AiTitle"/>.</summary>
        public string? CustomTitle { get; set; }

        public string? AiTitle { get; set; }

        public DateTimeOffset LastActivity { get; set; }

        public List<RunningTask> Tasks { get; } = [];

        /// <summary><c>SubagentStart</c> seen, waiting for <c>PostToolUse</c> of <c>Agent</c> (internal agents never get one).</summary>
        public Dictionary<string, DateTimeOffset> PendingAgents { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, DateTimeOffset> StoppedAgents { get; } = new(StringComparer.Ordinal);

        public MainSessionState MainState { get; private set; }

        public DateTimeOffset MainStateSince { get; private set; }

        public long? ContextTokens { get; set; }

        /// <summary>Latest text or tool call of the main conversation (transcript).</summary>
        public string? MainActivity { get; set; }

        /// <summary>Latest text block of the main conversation.</summary>
        public string? MainActivityText { get; set; }

        public bool ClearMainActivity()
        {
            bool had = MainActivity is not null || MainActivityText is not null;
            MainActivity = null;
            MainActivityText = null;
            return had;
        }

        /// <summary>Cron jobs by ID, in the order they were added.</summary>
        public Dictionary<string, CronJob> Crons { get; } = new(StringComparer.Ordinal);

        public bool RemoveTask(string id) => Tasks.RemoveAll(x => x.Id == id) > 0;

        /// <summary>Adds or replaces a job, keeping when it was first seen and a recurring flag the new data lacks.</summary>
        public void PutCron(CronJob job, DateTimeOffset now)
        {
            Crons.TryGetValue(job.Id, out CronJob? old);
            Crons[job.Id] = job with
            {
                FirstSeenAt = old?.FirstSeenAt ?? now,
                Recurring = job.Recurring ?? old?.Recurring,
            };
        }

        /// <summary><c>CronList</c> is the full list of the session: jobs missing from it are gone.</summary>
        public bool SyncCrons(IReadOnlyList<CronJob> jobs, DateTimeOffset now)
        {
            List<CronJob> before = Crons.Values.ToList();
            HashSet<string> ids = jobs.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
            foreach (string gone in Crons.Keys.Where(x => !ids.Contains(x)).ToList())
                Crons.Remove(gone);
            foreach (CronJob job in jobs)
                PutCron(job, now);
            return !before.SequenceEqual(Crons.Values);
        }

        public bool PruneCrons(DateTimeOffset now)
        {
            List<string> dead = Crons.Values.Where(x => !x.IsAlive(now)).Select(x => x.Id).ToList();
            foreach (string id in dead)
                Crons.Remove(id);
            return dead.Count > 0;
        }

        /// <returns><c>true</c> when the state changed (the same state again keeps its start time).</returns>
        public bool SetMainState(MainSessionState state, DateTimeOffset since)
        {
            if (state == MainState)
                return false;
            MainState = state;
            MainStateSince = since;
            return true;
        }

        public ClaudeSession ToSnapshot(DateTimeOffset now) => new()
        {
            SessionId = SessionId,
            Cwd = Cwd,
            TranscriptPath = TranscriptPath,
            LastActivity = LastActivity,
            Tasks = Tasks.ToList(),
            Crons = Crons.Values.Where(x => x.IsAlive(now)).OrderBy(x => x.NextFireAt).ToList(),
            MainState = MainState,
            MainStateSince = MainStateSince,
            ContextTokens = ContextTokens,
            MainActivity = MainActivity,
            MainActivityText = MainActivityText,
            Title = CustomTitle ?? AiTitle,
        };
    }
}
