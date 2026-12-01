using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ClaudeUsageTray.Diagnostics;
using ClaudeUsageTray.Tasks.Enums;
using ClaudeUsageTray.Tasks.Models;

namespace ClaudeUsageTray.Tasks;

/// <summary>
/// Turns the JSON body of a Claude Code <c>http</c> hook into a <see cref="HookEvent"/>. Tolerant: unknown events
/// become <see cref="HookEventKind.Activity"/>, and a tool call whose task ID cannot be found is logged (the payload
/// of <c>tool_response</c> is not documented and may change between Claude Code versions).
/// </summary>
public sealed partial class HookEventParser
{
    /// <summary>Text answer of older versions, before <c>tool_response.backgroundTaskId</c> existed.</summary>
    [GeneratedRegex(@"running in background with ID:\s*([A-Za-z0-9_-]+)")]
    private static partial Regex BackgroundIdRegex();

    /// <summary>Fields of <c>tool_response</c> tried, in order, for the ID of a Workflow/Monitor task.</summary>
    private static readonly string[] _genericIdFields = ["backgroundTaskId", "taskId", "task_id", "workflowId", "monitorId", "id"];

    private readonly FileLogger? _log;

    public HookEventParser(FileLogger? log)
    {
        _log = log;
    }

    /// <returns><c>null</c> when the body is not JSON or has no <c>session_id</c>.</returns>
    public HookEvent? Parse(ReadOnlySpan<byte> body)
    {
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(body) as JsonObject;
        }
        catch (JsonException ex)
        {
            _log?.Warn($"Hook body is not JSON: {ex.Message}");
            return null;
        }
        return root is null ? null : Parse(root);
    }

    public HookEvent? Parse(JsonObject root)
    {
        string? sessionId = GetString(root, "session_id");
        if (string.IsNullOrEmpty(sessionId))
            return null;
        HookEvent baseEvent = new()
        {
            Kind = HookEventKind.Activity,
            SessionId = sessionId,
            Cwd = GetString(root, "cwd"),
            TranscriptPath = GetString(root, "transcript_path"),
        };

        switch (GetString(root, "hook_event_name"))
        {
            case "SessionEnd":
                return baseEvent with { Kind = HookEventKind.SessionEnded };
            case "SubagentStart":
                return GetString(root, "agent_id") is { Length: > 0 } startedId
                    ? baseEvent with { Kind = HookEventKind.SubagentStarted, TaskId = startedId }
                    : baseEvent;
            case "SubagentStop":
                return GetString(root, "agent_id") is { Length: > 0 } stoppedId
                    ? baseEvent with { Kind = HookEventKind.SubagentStopped, TaskId = stoppedId }
                    : baseEvent;
            case "Stop":
                return root["background_tasks"] is JsonArray tasks
                    ? baseEvent with { Kind = HookEventKind.Stop, BackgroundTasks = ParseBackgroundTasks(tasks) }
                    : baseEvent;
            case "PostToolUse":
                return ParsePostToolUse(root, baseEvent);
            default:
                return baseEvent;
        }
    }

    private HookEvent ParsePostToolUse(JsonObject root, HookEvent baseEvent)
    {
        string? toolName = GetString(root, "tool_name");
        JsonObject? input = root["tool_input"] as JsonObject;
        JsonNode? response = root["tool_response"];
        switch (toolName)
        {
            case "Bash":
            case "PowerShell":
            {
                if (input is null || !GetBool(input, "run_in_background"))
                    return baseEvent;
                string? id = (response as JsonObject) is { } obj ? GetString(obj, "backgroundTaskId") : null;
                id ??= FindBackgroundIdInText(response);
                if (string.IsNullOrEmpty(id))
                {
                    _log?.Warn($"Background {toolName} call without a recognizable task ID");
                    return baseEvent;
                }
                return baseEvent with
                {
                    Kind = HookEventKind.TaskStarted,
                    TaskId = id,
                    TaskKind = TaskKind.Shell,
                    Description = FirstNonEmpty(GetString(input, "description"), GetString(input, "command")) ?? toolName,
                };
            }
            case "Agent":
            {
                // Only background launches; a foreground Agent call has already finished when PostToolUse fires.
                if (response is not JsonObject obj || GetString(obj, "status") != "async_launched")
                    return baseEvent;
                string? id = GetString(obj, "agentId");
                if (string.IsNullOrEmpty(id))
                {
                    _log?.Warn("Background Agent call without agentId");
                    return baseEvent;
                }
                return baseEvent with
                {
                    Kind = HookEventKind.TaskStarted,
                    TaskId = id,
                    TaskKind = TaskKind.Subagent,
                    Description = FirstNonEmpty(GetString(obj, "description"), input is null ? null : GetString(input, "description"))
                        ?? (input is null ? null : GetString(input, "subagent_type")) ?? "Agent",
                    Model = FirstNonEmpty(GetString(obj, "resolvedModel"), input is null ? null : GetString(input, "model")),
                };
            }
            case "Workflow":
            case "Monitor":
            {
                string? id = response is JsonObject obj ? FindGenericId(obj) : null;
                id ??= FindBackgroundIdInText(response);
                if (string.IsNullOrEmpty(id))
                {
                    _log?.Warn($"{toolName} call without a recognizable task ID");
                    return baseEvent;
                }
                return baseEvent with
                {
                    Kind = HookEventKind.TaskStarted,
                    TaskId = id,
                    TaskKind = toolName == "Workflow" ? TaskKind.Workflow : TaskKind.Monitor,
                    Description = FirstNonEmpty(
                        input is null ? null : GetString(input, "description"),
                        response is JsonObject r ? GetString(r, "description") : null,
                        input is null ? null : GetString(input, "name")) ?? toolName,
                };
            }
            case "TaskStop":
            {
                string? id = input is null ? null : FirstNonEmpty(GetString(input, "task_id"), GetString(input, "shell_id"));
                id ??= response is JsonObject obj ? GetString(obj, "task_id") : null;
                return string.IsNullOrEmpty(id) ? baseEvent : baseEvent with { Kind = HookEventKind.TaskStopped, TaskId = id };
            }
            default:
                return baseEvent;
        }
    }

    private static List<BackgroundTaskInfo> ParseBackgroundTasks(JsonArray tasks)
    {
        List<BackgroundTaskInfo> result = [];
        foreach (JsonNode? node in tasks)
        {
            if (node is JsonObject obj && GetString(obj, "id") is { Length: > 0 } id)
                result.Add(new BackgroundTaskInfo(id, GetString(obj, "type") ?? ""));
        }
        return result;
    }

    private static string? FindGenericId(JsonObject response)
    {
        foreach (string field in _genericIdFields)
        {
            if (GetString(response, field) is { Length: > 0 } id)
                return id;
        }
        return null;
    }

    private static string? FindBackgroundIdInText(JsonNode? response)
    {
        string? text = response switch
        {
            JsonValue value when value.TryGetValue(out string? s) => s,
            JsonObject obj => GetString(obj, "stdout"),
            _ => null,
        };
        if (text is null)
            return null;
        Match match = BackgroundIdRegex().Match(text);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string? FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))?.Trim();

    private static string? GetString(JsonObject obj, string name)
        => obj[name] is JsonValue value && value.TryGetValue(out string? s) ? s : null;

    private static bool GetBool(JsonObject obj, string name)
        => obj[name] is JsonValue value && value.TryGetValue(out bool b) && b;
}
