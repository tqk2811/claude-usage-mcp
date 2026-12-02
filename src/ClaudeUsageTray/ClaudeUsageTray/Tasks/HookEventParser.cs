using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ClaudeUsageTray.Diagnostics;
using ClaudeUsageTray.Helpers;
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
        string? sessionId = root.GetString("session_id");
        if (string.IsNullOrEmpty(sessionId))
            return null;
        HookEvent baseEvent = new()
        {
            Kind = HookEventKind.Activity,
            SessionId = sessionId,
            Cwd = root.GetString("cwd"),
            TranscriptPath = root.GetString("transcript_path"),
        };

        switch (root.GetString("hook_event_name"))
        {
            case "SessionEnd":
                return baseEvent with { Kind = HookEventKind.SessionEnded };
            case "SubagentStart":
                return root.GetString("agent_id") is { Length: > 0 } startedId
                    ? baseEvent with { Kind = HookEventKind.SubagentStarted, TaskId = startedId }
                    : baseEvent;
            case "SubagentStop":
                return root.GetString("agent_id") is { Length: > 0 } stoppedId
                    ? baseEvent with { Kind = HookEventKind.SubagentStopped, TaskId = stoppedId }
                    : baseEvent;
            case "Stop":
                return baseEvent with
                {
                    Kind = HookEventKind.Stop,
                    BackgroundTasks = root["background_tasks"] is JsonArray tasks ? ParseBackgroundTasks(tasks) : null,
                };
            case "UserPromptSubmit":
                // Privacy: only the event matters, the "prompt" field is never read, stored or logged.
                return baseEvent with { Kind = HookEventKind.PromptSubmitted };
            case "PreToolUse":
                // Privacy: only the tool name is read, never the question or the tool input.
                return root.GetString("tool_name") == "AskUserQuestion"
                    ? baseEvent with { Kind = HookEventKind.AwaitingUser }
                    : baseEvent;
            case "PermissionRequest":
                // Privacy: the tool input is never read.
                return baseEvent with { Kind = HookEventKind.AwaitingUser };
            case "PostToolUse":
                return ParsePostToolUse(root, baseEvent);
            default:
                return baseEvent;
        }
    }

    private HookEvent ParsePostToolUse(JsonObject root, HookEvent baseEvent)
    {
        string? toolName = root.GetString("tool_name");
        JsonObject? input = root["tool_input"] as JsonObject;
        JsonNode? response = root["tool_response"];
        switch (toolName)
        {
            case "Bash":
            case "PowerShell":
            {
                if (input is null || !input.GetBool("run_in_background"))
                    return baseEvent;
                string? id = (response as JsonObject) is { } obj ? obj.GetString("backgroundTaskId") : null;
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
                    Description = FirstNonEmpty(input.GetString("description"), input.GetString("command")) ?? toolName,
                };
            }
            case "Agent":
            {
                // Only background launches; a foreground Agent call has already finished when PostToolUse fires.
                if (response is not JsonObject obj || obj.GetString("status") != "async_launched")
                    return baseEvent;
                string? id = obj.GetString("agentId");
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
                    Description = FirstNonEmpty(obj.GetString("description"), input.GetString("description"))
                        ?? (input.GetString("subagent_type")) ?? "Agent",
                    Model = FirstNonEmpty(obj.GetString("resolvedModel"), input.GetString("model")),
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
                        input.GetString("description"),
                        response is JsonObject r ? r.GetString("description") : null,
                        input.GetString("name")) ?? toolName,
                };
            }
            case "AskUserQuestion":
                return baseEvent with { Kind = HookEventKind.UserAnswered };
            case "TaskStop":
            {
                string? id = FirstNonEmpty(input.GetString("task_id"), input.GetString("shell_id"));
                id ??= response is JsonObject obj ? obj.GetString("task_id") : null;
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
            if (node is JsonObject obj && obj.GetString("id") is { Length: > 0 } id)
                result.Add(new BackgroundTaskInfo(id, obj.GetString("type") ?? ""));
        }
        return result;
    }

    private static string? FindGenericId(JsonObject response)
    {
        foreach (string field in _genericIdFields)
        {
            if (response.GetString(field) is { Length: > 0 } id)
                return id;
        }
        return null;
    }

    private static string? FindBackgroundIdInText(JsonNode? response)
    {
        string? text = response switch
        {
            JsonValue value when value.TryGetValue(out string? s) => s,
            JsonObject obj => obj.GetString("stdout"),
            _ => null,
        };
        if (text is null)
            return null;
        Match match = BackgroundIdRegex().Match(text);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string? FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))?.Trim();
}
