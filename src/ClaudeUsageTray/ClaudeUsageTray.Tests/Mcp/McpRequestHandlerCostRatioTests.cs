using System.Text.Json.Nodes;
using ClaudeUsageTray.Config;
using ClaudeUsageTray.Mcp;
using ClaudeUsageTray.Tests.Helpers;
using ClaudeUsageTray.Usage;

namespace ClaudeUsageTray.Tests.Mcp;

public sealed class McpRequestHandlerCostRatioTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cut-cost-" + Guid.NewGuid().ToString("N"));
    private readonly UsageProvider _usage = new(new UsageApiClient(new CredentialReader()));
    private readonly ManualTimeProvider _time = new();
    private readonly AppConfig _config;
    private readonly McpRequestHandler _handler;

    public McpRequestHandlerCostRatioTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "projects", "p"));
        _config = new AppConfig(Path.Combine(_dir, "config.json"));
        _config.Load();
        UsageHistoryLog history = new(Path.Combine(_dir, "usage-history.jsonl"));
        DateTimeOffset now = _time.GetUtcNow();
        string reset = now.AddHours(3).UtcDateTime.ToString("O");
        history.Append(JsonNode.Parse($$$"""{"five_hour":{"utilization":10,"resets_at":"{{{reset}}}"}}""")!.AsObject(), now.AddMinutes(-20));
        history.Append(JsonNode.Parse($$$"""{"five_hour":{"utilization":12,"resets_at":"{{{reset}}}"}}""")!.AsObject(), now.AddMinutes(-10));
        File.WriteAllText(Path.Combine(_dir, "projects", "p", "s.jsonl"),
            "{\"type\":\"assistant\",\"timestamp\":\"" + now.AddMinutes(-15).UtcDateTime.ToString("O")
            + "\",\"message\":{\"id\":\"m\",\"model\":\"claude-opus-5-5\",\"usage\":{\"output_tokens\":100000}}}\n");
        _handler = new McpRequestHandler(_usage, time: _time, settings: new McpSettingsTools(_config, a => a()),
            costRatio: new CostRatioEstimator(history, new TranscriptCostScanner(Path.Combine(_dir, "projects")), _time));
    }

    public void Dispose()
    {
        _usage.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private async Task<JsonObject> SendAsync(string method, JsonObject? @params = null)
        => (await _handler.HandleAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = @params }))!;

    private async Task<string[]> ToolNamesAsync()
        => (await SendAsync("tools/list"))["result"]!["tools"]!.AsArray().Select(x => x!["name"]!.GetValue<string>()).ToArray();

    [Fact]
    public async Task GetCostRatio_ReportsUsdPerPercent()
    {
        Assert.Contains("get_cost_ratio", await ToolNamesAsync());
        JsonObject result = (JsonObject)(await SendAsync("tools/call", new JsonObject { ["name"] = "get_cost_ratio", ["arguments"] = JsonNode.Parse("{\"days\":1}") }))["result"]!;
        Assert.Null(result["isError"]);
        JsonNode five = result["structuredContent"]!["windows"]!["five_hour"]!;
        // 100k output tokens of Opus 5.5 = 2 USD over +2%.
        Assert.Equal(1, five["usd_per_percent"]!.GetValue<double>(), 6);
        Assert.Equal(1, five["samples"]!.GetValue<int>());
        Assert.Equal(2, result["structuredContent"]!["history_samples"]!.GetValue<int>());
    }

    [Fact]
    public async Task GetCostRatio_UsageOff_HiddenAndUnknown()
    {
        _config.Update(c => c with { UsageEnabled = false });
        Assert.DoesNotContain("get_cost_ratio", await ToolNamesAsync());
        JsonObject response = await SendAsync("tools/call", new JsonObject { ["name"] = "get_cost_ratio" });
        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task GetCostRatio_InvalidDays_IsError()
    {
        JsonObject result = (JsonObject)(await SendAsync("tools/call", new JsonObject { ["name"] = "get_cost_ratio", ["arguments"] = JsonNode.Parse("{\"days\":0}") }))["result"]!;
        Assert.True(result["isError"]!.GetValue<bool>());
    }
}
