using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;
using ClaudeUsageTray.Helpers;
using ClaudeUsageTray.Tasks;
using ClaudeUsageTray.Tasks.Enums;
using ClaudeUsageTray.Tasks.Models;
using ClaudeUsageTray.UI.Helpers;
using ClaudeUsageTray.Usage;
using ClaudeUsageTray.Usage.Models;

namespace ClaudeUsageTray.Mcp;

/// <summary>
/// Transport-independent MCP core equivalent to <c>src/node/index.js</c>: answers one JSON-RPC message, tool
/// <c>get_usage</c> (<c>raw</c>, <c>force</c>), same text output. Thread-safe; does not own the provider.
/// </summary>
public sealed class McpRequestHandler
{
    private const string DefaultProtocolVersion = "2025-06-18";

    /// <summary>Like JSON.stringify: non-ASCII kept as is. Transports serialize responses with it.</summary>
    public static readonly JsonSerializerOptions CompactJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonSerializerOptions _indented = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true };

    private readonly UsageProvider _usage;
    private readonly TaskRegistry? _tasks;
    private readonly Func<bool> _isTaskMonitorEnabled;
    private readonly TimeProvider _time;
    private readonly McpSettingsTools? _settings;
    private readonly CostRatioEstimator? _costRatio;

    /// <param name="tasks">Source of <c>get_tasks</c>; <c>null</c> hides the tool.</param>
    /// <param name="isTaskMonitorEnabled">Whether the Task monitor is on; <c>get_tasks</c> returns an error while off. Default: always on.</param>
    /// <param name="settings">Settings tools (<c>set_tray_icons</c>, <c>set_task_monitor</c>), each offered only while its switch is on; <c>null</c> hides both.
    /// Also carries the switches of <c>get_tasks</c> and the usage master switch (<c>get_usage</c>); <c>null</c> = both always on.</param>
    /// <param name="costRatio">Source of <c>get_cost_ratio</c> (gated by the usage master switch); <c>null</c> hides the tool.</param>
    public McpRequestHandler(UsageProvider usage, TaskRegistry? tasks = null, Func<bool>? isTaskMonitorEnabled = null, TimeProvider? time = null,
        McpSettingsTools? settings = null, CostRatioEstimator? costRatio = null)
    {
        _costRatio = costRatio;
        _usage = usage;
        _tasks = tasks;
        _isTaskMonitorEnabled = isTaskMonitorEnabled ?? (() => true);
        _time = time ?? TimeProvider.System;
        _settings = settings;
    }

    /// <summary>The response to a body that is not valid JSON.</summary>
    public static JsonObject ParseError()
        => new() { ["jsonrpc"] = "2.0", ["id"] = null, ["error"] = new JsonObject { ["code"] = -32700, ["message"] = "Parse error" } };

    /// <summary>Handles one parsed message.</summary>
    /// <returns>The response; <c>null</c> for notifications and client responses (nothing to send).</returns>
    public async Task<JsonObject?> HandleAsync(JsonNode? msg)
    {
        JsonObject? obj = msg as JsonObject;
        bool hasId = obj?.ContainsKey("id") == true;
        try
        {
            JsonNode? result = await HandleAsync(obj, hasId);
            if (hasId && result is not null)
                return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = obj!["id"]?.DeepClone(), ["result"] = result };
            return null;
        }
        catch (Exception ex)
        {
            if (!hasId)
                return null;
            int code = ex is JsonRpcException rpc ? rpc.Code : -32603;
            return new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = obj!["id"]?.DeepClone(),
                ["error"] = new JsonObject { ["code"] = code, ["message"] = ex.Message },
            };
        }
    }

    /// <returns><c>null</c> for notifications (nothing is sent).</returns>
    private async Task<JsonNode?> HandleAsync(JsonObject? msg, bool hasId)
    {
        string? method = msg?["method"] is JsonValue m && m.GetValueKind() == JsonValueKind.String ? m.GetValue<string>() : null;
        JsonNode? parameters = msg?["params"];
        switch (method)
        {
            case "initialize":
                JsonNode? requested = parameters?["protocolVersion"];
                bool truthy = requested is JsonValue v && v.GetValueKind() == JsonValueKind.String && v.GetValue<string>().Length > 0;
                return new JsonObject
                {
                    ["protocolVersion"] = truthy ? requested!.DeepClone() : DefaultProtocolVersion,
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "claude-usage", ["version"] = UsageApiClient.ClientVersion },
                };
            case "ping":
                return new JsonObject();
            case "tools/list":
                return new JsonObject { ["tools"] = BuildToolList() };
            case "tools/call":
                string? name = parameters?["name"] is JsonValue n && n.GetValueKind() == JsonValueKind.String ? n.GetValue<string>() : null;
                return await CallToolAsync(name, parameters?["arguments"] as JsonObject);
            default:
                if (!hasId)
                    return null;
                throw new JsonRpcException(-32601, $"Method not found: {method}");
        }
    }

    private async Task<JsonNode> CallToolAsync(string? name, JsonObject? args)
    {
        if (name == "get_tasks" && IsTasksToolAvailable)
            return CallGetTasks(args);
        // Switch read per call: a disabled settings tool is as unknown as a misspelled one.
        if (_settings?.TryCall(name, args) is JsonObject settingsResult)
            return settingsResult;
        if (name == "get_cost_ratio" && IsCostRatioToolAvailable)
            return await CallGetCostRatioAsync(args);
        if (name != "get_usage" || !IsUsageEnabled)
            throw new JsonRpcException(-32602, $"Unknown tool: {name ?? "undefined"}");
        try
        {
            UsageResult usage = await _usage.GetAsync(args.GetBool("force"));
            List<UsageWindow> windows = UsageFormatter.Summarize(usage.Data);
            JsonObject summary = UsageFormatter.ToSummaryJson(windows);
            JsonObject payload = args.GetBool("raw")
                ? new JsonObject { ["summary"] = summary.DeepClone(), ["raw"] = usage.Data.DeepClone() }
                : (JsonObject)summary.DeepClone();
            // .NET 8 indents with Environment.NewLine; JSON.stringify uses "\n" (string values never hold a raw CR).
            string json = payload.ToJsonString(_indented).Replace("\r\n", "\n");
            string text = UsageFormatter.ToText(windows, usage.Data) + "\n\n" + json;

            return new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
                ["structuredContent"] = payload,
            };
        }
        catch (Exception ex)
        {
            return new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = $"Error: {ex.Message}" }),
                ["isError"] = true,
            };
        }
    }

    /// <summary>Master usage switch (Settings > Usage); without settings tools always on.</summary>
    private bool IsUsageEnabled => _settings?.IsUsageEnabled ?? true;

    private bool IsCostRatioToolAvailable => _costRatio is not null && IsUsageEnabled;

    private async Task<JsonNode> CallGetCostRatioAsync(JsonObject? args)
    {
        long days = args.GetInt64("days") ?? CostRatioEstimator.DefaultDays;
        if (days is < 1 or > 3650)
            return ErrorResult("Error: days must be between 1 and 3650.");
        try
        {
            // Reads the history and transcripts from disk: keep it off the caller's thread.
            CostRatioEstimate estimate = await Task.Run(() => _costRatio!.Estimate((int)days));
            JsonObject payload = BuildCostRatioJson(estimate);
            return new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = payload.ToJsonString(CompactJson) }),
                ["structuredContent"] = payload,
            };
        }
        catch (Exception ex)
        {
            return ErrorResult($"Error: {ex.Message}");
        }
    }

    private static JsonObject BuildCostRatioJson(CostRatioEstimate estimate)
    {
        static JsonNode? Round(double? v, int digits = 4) => v is double d ? Math.Round(d, digits) : null;
        JsonObject windows = new();
        foreach (WindowCostRatio w in estimate.Report.Windows)
        {
            windows[w.Key] = new JsonObject
            {
                ["usd_per_percent"] = Round(w.UsdPerPercent),
                ["median_usd_per_percent"] = Round(w.MedianUsdPerPercent),
                ["samples"] = w.Samples,
                ["delta_percent"] = Round(w.DeltaPercent),
                ["usd"] = Round(w.Usd),
                ["from"] = w.From is { } f ? Iso(f) : null,
                ["to"] = w.To is { } t ? Iso(t) : null,
            };
        }
        return new JsonObject
        {
            ["days"] = estimate.Days,
            ["history_samples"] = estimate.HistorySamples,
            ["windows"] = windows,
            ["five_hour_to_week"] = Round(estimate.Report.FiveHourToWeek),
            ["week_usd_per_percent_via_five_hour"] = Round(estimate.Report.WeekUsdPerPercentViaFiveHour),
            ["unpriced_models"] = new JsonArray(estimate.UnpricedModels.Select(m => (JsonNode?)m).ToArray()),
            ["history_file"] = estimate.HistoryFile,
            ["note"] = "Estimate at API list prices (USD) of Claude Code transcript messages between usage samples. "
                + "History is recorded only while the tray fetches usage (it starts empty), so results improve as it accumulates. "
                + "five_hour_to_week = observed % of seven_day per 1% of five_hour. Usage from other clients (claude.ai, other machines) inflates usage without cost.",
        };
    }

    private bool IsTasksToolAvailable => _tasks is not null && (_settings?.IsTasksToolEnabled ?? true);

    private JsonArray BuildToolList()
    {
        JsonArray list = new();
        if (IsUsageEnabled)
            list.Add(BuildTool());
        if (IsCostRatioToolAvailable)
            list.Add(BuildCostRatioTool());
        // Listed even while the monitor is off: clients cache tools/list at connect time; the call reports the state.
        // Its own switch (Settings > MCP) removes it, like the settings tools.
        if (IsTasksToolAvailable)
            list.Add(BuildTasksTool());
        // Unlike get_tasks these are left out while switched off: off means the client must not be able to change settings.
        foreach (JsonObject tool in _settings?.BuildEnabledTools() ?? [])
            list.Add(tool);
        return list;
    }

    private static JsonObject BuildCostRatioTool() => new()
    {
        ["name"] = "get_cost_ratio",
        ["description"] = "Estimate how many USD at API prices 1% of each usage window (5-hour, weekly...) is worth, from the tray's usage history and Claude Code transcripts.",
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["days"] = new JsonObject { ["type"] = "integer", ["description"] = "Lookback in days (default 30)." },
            },
        },
    };

    private static JsonObject BuildTasksTool() => new()
    {
        ["name"] = "get_tasks",
        ["description"] = "Get the running subagents and background tasks of open Claude Code sessions, with context tokens and elapsed time. Requires the tray Task monitor to be on.",
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["cwd"] = new JsonObject { ["type"] = "string", ["description"] = "Only sessions started in this folder (case-insensitive)." },
                ["session_id"] = new JsonObject { ["type"] = "string", ["description"] = "Only the session with this id." },
                ["include_crons"] = new JsonObject { ["type"] = "boolean", ["description"] = "Also list the cron jobs of each session (default false)." },
            },
        },
    };

    private static JsonObject ErrorResult(string message) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = message }),
        ["isError"] = true,
    };

    private static string? GetString(JsonObject? obj, string name)
        => obj?[name] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    private static string NormalizePath(string path)
    {
        string p = path.Trim().Replace('\\', '/');
        while (p.Length > 1 && p.EndsWith('/'))
            p = p[..^1];
        return p;
    }

    private static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static long Seconds(TimeSpan span) => (long)Math.Max(0, Math.Floor(span.TotalSeconds));

    private JsonNode CallGetTasks(JsonObject? args)
    {
        if (!_isTaskMonitorEnabled())
            return ErrorResult("Task monitor is off: turn it on in the tray menu (Task monitor) or Settings.");
        try
        {
            string? cwd = GetString(args, "cwd");
            string? cwdKey = string.IsNullOrWhiteSpace(cwd) ? null : NormalizePath(cwd);
            string? sessionId = GetString(args, "session_id");
            bool includeCrons = args.GetBool("include_crons");
            DateTimeOffset now = _time.GetUtcNow();

            List<ClaudeSession> sessions = _tasks!.GetSnapshot()
                .Where(x => cwdKey is null || (x.Cwd is not null && string.Equals(NormalizePath(x.Cwd), cwdKey, StringComparison.OrdinalIgnoreCase)))
                .Where(x => string.IsNullOrEmpty(sessionId) || x.SessionId == sessionId)
                .ToList();

            JsonArray sessionsJson = new();
            foreach (ClaudeSession s in sessions)
            {
                JsonArray tasksJson = new();
                foreach (RunningTask t in s.Tasks)
                {
                    tasksJson.Add(new JsonObject
                    {
                        ["id"] = t.Id,
                        ["kind"] = t.Kind.ToString().ToLowerInvariant(),
                        ["description"] = t.Description,
                        ["model"] = t.Model,
                        ["started_at"] = Iso(t.StartedAt),
                        ["elapsed_seconds"] = Seconds(now - t.StartedAt),
                        ["context_tokens"] = t.ContextTokens,
                        ["last_activity"] = t.LastActivity,
                        ["last_text"] = t.LastText,
                    });
                }
                JsonObject sessionJson = new()
                {
                    ["session_id"] = s.SessionId,
                    ["cwd"] = s.Cwd,
                    ["title"] = s.Title,
                    ["main_state"] = s.MainState.ToString().ToLowerInvariant(),
                    ["main_state_since"] = s.MainState == MainSessionState.Unknown ? null : Iso(s.MainStateSince),
                    ["main_state_seconds"] = s.MainState == MainSessionState.Unknown ? null : Seconds(now - s.MainStateSince),
                    ["context_tokens"] = s.ContextTokens,
                    ["main_activity"] = s.MainActivity,
                    ["last_activity"] = Iso(s.LastActivity),
                    ["tasks"] = tasksJson,
                };
                if (includeCrons)
                {
                    JsonArray cronsJson = new();
                    foreach (CronJob c in s.Crons)
                    {
                        cronsJson.Add(new JsonObject
                        {
                            ["id"] = c.Id,
                            ["schedule"] = c.Schedule,
                            ["prompt"] = c.Prompt,
                            ["recurring"] = c.IsRecurring,
                            ["next_fire_at"] = Iso(c.NextFireAt),
                        });
                    }
                    sessionJson["crons"] = cronsJson;
                }
                sessionsJson.Add(sessionJson);
            }

            int agents = sessions.Sum(s => s.Tasks.Count(t => t.Kind == TaskKind.Subagent));
            int total = sessions.Sum(s => s.Tasks.Count);
            JsonObject payload = new()
            {
                ["running_agents"] = agents,
                ["running_tasks"] = total,
                ["sessions"] = sessionsJson,
            };

            string json = payload.ToJsonString(_indented).Replace("\r\n", "\n");
            string text = BuildTasksText(sessions, agents, total, now) + "\n\n" + json;
            return new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
                ["structuredContent"] = payload,
            };
        }
        catch (Exception ex)
        {
            return ErrorResult($"Error: {ex.Message}");
        }
    }

    private static string BuildTasksText(List<ClaudeSession> sessions, int agents, int total, DateTimeOffset now)
    {
        System.Text.StringBuilder sb = new();
        sb.Append(CultureInfo.InvariantCulture, $"{agents} {(agents == 1 ? "agent" : "agents")} running ({total} {(total == 1 ? "task" : "tasks")}) in {sessions.Count} {(sessions.Count == 1 ? "session" : "sessions")}");
        if (sessions.Count == 0)
            sb.Append("\nNo sessions seen. The Task monitor must be enabled (hooks installed) for data to appear.");
        foreach (ClaudeSession s in sessions)
        {
            foreach (RunningTask t in s.Tasks)
            {
                List<string> parts = [t.Description];
                string model = ModelNameFormatter.Short(t.Model);
                if (model.Length > 0)
                    parts.Add(model);
                parts.Add(ElapsedFormatter.Format(now - t.StartedAt));
                if (t.ContextTokens is long tokens)
                    parts.Add(TokenCountFormatter.Format(tokens) + " ctx");
                string label = t.Kind == TaskKind.Subagent ? "agent" : t.Kind.ToString().ToLowerInvariant();
                sb.Append("\n- [").Append(label).Append("] ").Append(string.Join(" \u00b7 ", parts));
            }
        }
        return sb.ToString();
    }

    private static JsonObject BuildTool() => new()
    {
        ["name"] = "get_usage",
        ["description"] = "Get current Claude subscription usage: 5-hour session and weekly limits (percent used and reset time).",
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["raw"] = new JsonObject { ["type"] = "boolean", ["description"] = "Also return the raw API response." },
                ["force"] = new JsonObject { ["type"] = "boolean", ["description"] = "Bypass the 30s cache." },
            },
        },
    };
}
