using System.Text.Json.Nodes;
using ClaudeUsageTray.Mcp;
using ClaudeUsageTray.Tasks;
using ClaudeUsageTray.Tasks.Enums;
using ClaudeUsageTray.Tasks.Models;
using ClaudeUsageTray.Tests.Helpers;
using ClaudeUsageTray.Usage;

namespace ClaudeUsageTray.Tests.Mcp;

public sealed class McpRequestHandlerTasksTests : IDisposable
{
    private readonly ManualTimeProvider _time = new();
    private readonly TaskRegistry _registry;
    private readonly UsageProvider _usage = new(new UsageApiClient(new CredentialReader()));
    private bool _enabled = true;

    public McpRequestHandlerTasksTests()
    {
        _registry = new TaskRegistry(_time);
    }

    public void Dispose() => _usage.Dispose();

    private McpRequestHandler Handler(bool withRegistry = true)
        => new(_usage, withRegistry ? _registry : null, () => _enabled, _time);

    private void Start(string session, string cwd, string id, TaskKind kind)
        => _registry.Apply(new HookEvent
        {
            Kind = HookEventKind.TaskStarted,
            SessionId = session,
            Cwd = cwd,
            TaskId = id,
            TaskKind = kind,
            Description = "d-" + id,
        });

    private static async Task<JsonObject> CallAsync(McpRequestHandler handler, JsonObject? args = null)
    {
        JsonObject? response = await handler.HandleAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = "get_tasks", ["arguments"] = args ?? new JsonObject() },
        });
        return (JsonObject)response!["result"]!;
    }

    private static async Task<string[]> ToolNamesAsync(McpRequestHandler handler)
    {
        JsonObject? response = await handler.HandleAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/list" });
        return response!["result"]!["tools"]!.AsArray().Select(x => x!["name"]!.GetValue<string>()).ToArray();
    }

    [Fact]
    public async Task ToolsList_IncludesGetTasks_OnlyWithRegistry()
    {
        Assert.Equal(["get_usage", "get_tasks"], await ToolNamesAsync(Handler()));
        Assert.Equal(["get_usage"], await ToolNamesAsync(Handler(withRegistry: false)));
        _enabled = false;
        Assert.Equal(["get_usage", "get_tasks"], await ToolNamesAsync(Handler())); // still listed while off
    }

    [Fact]
    public async Task Disabled_CallReturnsError()
    {
        _enabled = false;
        JsonObject result = await CallAsync(Handler());
        Assert.True(result["isError"]!.GetValue<bool>());
        Assert.Contains("Task monitor is off", result["content"]![0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task CountsAgentsAndOtherTasks()
    {
        Start("s1", "C:\\a", "sh1", TaskKind.Shell);
        Start("s1", "C:\\a", "ag1", TaskKind.Subagent);
        Start("s1", "C:\\a", "mon1", TaskKind.Monitor);
        JsonObject structured = (JsonObject)(await CallAsync(Handler()))["structuredContent"]!;
        Assert.Equal(1, structured["running_agents"]!.GetValue<int>());
        Assert.Equal(3, structured["running_tasks"]!.GetValue<int>());
        JsonArray tasks = structured["sessions"]![0]!["tasks"]!.AsArray();
        Assert.Contains(tasks, x => x!["kind"]!.GetValue<string>() == "subagent");
        Assert.Contains(tasks, x => x!["kind"]!.GetValue<string>() == "shell");
    }

    [Fact]
    public async Task CwdFilter_IgnoresCaseAndTrailingSeparators()
    {
        Start("s1", "C:\\Work\\A", "t1", TaskKind.Shell);
        Start("s2", "C:\\Work\\B", "t2", TaskKind.Shell);
        JsonObject result = await CallAsync(Handler(), new JsonObject { ["cwd"] = "c:/work/a/" });
        JsonArray sessions = result["structuredContent"]!["sessions"]!.AsArray();
        Assert.Equal("s1", Assert.Single(sessions)!["session_id"]!.GetValue<string>());
        Assert.Equal(1, result["structuredContent"]!["running_tasks"]!.GetValue<int>());

        result = await CallAsync(Handler(), new JsonObject { ["session_id"] = "s2" });
        Assert.Equal("s2", Assert.Single(result["structuredContent"]!["sessions"]!.AsArray())!["session_id"]!.GetValue<string>());
    }

    [Fact]
    public async Task ElapsedSeconds_UsesTimeProvider()
    {
        Start("s1", "C:\\a", "t1", TaskKind.Subagent);
        _time.Advance(TimeSpan.FromSeconds(252));
        JsonObject result = await CallAsync(Handler());
        JsonObject task = (JsonObject)result["structuredContent"]!["sessions"]![0]!["tasks"]![0]!;
        Assert.Equal(252, task["elapsed_seconds"]!.GetValue<long>());
        Assert.Contains("4:12", result["content"]![0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task Crons_OnlyWhenRequested()
    {
        _registry.Apply(new HookEvent
        {
            Kind = HookEventKind.CronCreated,
            SessionId = "s1",
            Cron = new CronJob { Id = "c1", Schedule = "every 5 min", Prompt = "ping", Recurring = true, NextFireAt = _time.GetUtcNow().AddMinutes(5) },
        });
        JsonObject without = (JsonObject)(await CallAsync(Handler()))["structuredContent"]!["sessions"]![0]!;
        Assert.False(without.ContainsKey("crons"));
        JsonObject with = (JsonObject)(await CallAsync(Handler(), new JsonObject { ["include_crons"] = true }))["structuredContent"]!["sessions"]![0]!;
        JsonObject cron = (JsonObject)with["crons"]![0]!;
        Assert.Equal("c1", cron["id"]!.GetValue<string>());
        Assert.True(cron["recurring"]!.GetValue<bool>());
    }

    [Fact]
    public async Task EmptyRegistry_ReturnsZeroCountsAndNote()
    {
        JsonObject result = await CallAsync(Handler());
        JsonObject structured = (JsonObject)result["structuredContent"]!;
        Assert.Equal(0, structured["running_agents"]!.GetValue<int>());
        Assert.Equal(0, structured["running_tasks"]!.GetValue<int>());
        Assert.Empty(structured["sessions"]!.AsArray());
        Assert.Contains("Task monitor must be enabled", result["content"]![0]!["text"]!.GetValue<string>());
    }
}
