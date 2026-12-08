using System.Text.Json.Nodes;
using ClaudeUsageTray.Config;
using ClaudeUsageTray.Config.Enums;
using ClaudeUsageTray.Config.Models;
using ClaudeUsageTray.Mcp;
using ClaudeUsageTray.Tasks;
using ClaudeUsageTray.Usage;

namespace ClaudeUsageTray.Tests.Mcp;

public sealed class McpRequestHandlerSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cut-tests-" + Guid.NewGuid().ToString("N"));
    private readonly UsageProvider _usage = new(new UsageApiClient(new CredentialReader()));
    private readonly AppConfig _config;
    private readonly McpRequestHandler _handler;
    private int _uiCalls;

    public McpRequestHandlerSettingsTests()
    {
        _config = new AppConfig(Path.Combine(_dir, "config.json"));
        _config.Load();
        _handler = new McpRequestHandler(_usage, settings: new McpSettingsTools(_config, action =>
        {
            _uiCalls++;
            action();
        }));
    }

    public void Dispose()
    {
        _usage.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private void EnableBoth() => _config.Update(c => c with { McpTrayIconsToolEnabled = true, McpTaskMonitorToolEnabled = true });

    private async Task<JsonObject> SendCallAsync(string name, JsonObject? args)
        => (await _handler.HandleAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = name, ["arguments"] = args ?? new JsonObject() },
        }))!;

    private async Task<JsonObject> CallAsync(string name, JsonObject? args = null)
        => (JsonObject)(await SendCallAsync(name, args))["result"]!;

    private async Task<string[]> ToolNamesAsync()
    {
        JsonObject? response = await _handler.HandleAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/list" });
        return response!["result"]!["tools"]!.AsArray().Select(x => x!["name"]!.GetValue<string>()).ToArray();
    }

    [Fact]
    public void Switches_AreOffByDefault()
    {
        Assert.False(_config.Current.McpTrayIconsToolEnabled);
        Assert.False(_config.Current.McpTaskMonitorToolEnabled);
    }

    [Fact]
    public async Task ToolsList_FollowsSwitches_Live()
    {
        Assert.Equal(["get_usage"], await ToolNamesAsync());
        _config.Update(c => c with { McpTaskMonitorToolEnabled = true });
        Assert.Equal(["get_usage", "set_task_monitor"], await ToolNamesAsync());
        EnableBoth();
        Assert.Equal(["get_usage", "set_tray_icons", "set_task_monitor"], await ToolNamesAsync());
    }

    [Theory]
    [InlineData("set_tray_icons")]
    [InlineData("set_task_monitor")]
    public async Task Call_WhileOff_IsUnknownTool(string name)
    {
        JsonObject response = await SendCallAsync(name, new JsonObject { ["font_bold"] = false });
        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal($"Unknown tool: {name}", response["error"]!["message"]!.GetValue<string>());
        Assert.Equal(0, _uiCalls);
    }

    [Fact]
    public async Task NoArguments_ReturnsCurrentValues_WithoutWriting()
    {
        EnableBoth();
        JsonObject tray = await CallAsync("set_tray_icons");
        Assert.Null(tray["isError"]);
        Assert.Equal(ConfigData.DefaultFontFamily, tray["structuredContent"]!["font_family"]!.GetValue<string>());
        Assert.Equal(50, tray["structuredContent"]!["session"]!["low_threshold"]!.GetValue<int>());
        Assert.False(tray["structuredContent"]!["fable"]!["visible"]!.GetValue<bool>());

        JsonObject monitor = await CallAsync("set_task_monitor");
        Assert.False(monitor["structuredContent"]!["enabled"]!.GetValue<bool>());
        Assert.Equal("Theme", monitor["structuredContent"]!["background_mode"]!.GetValue<string>());
        Assert.Contains("\"font_size\": 12", monitor["content"]![0]!["text"]!.GetValue<string>());
        Assert.Equal(0, _uiCalls);
    }

    [Fact]
    public async Task TrayIcons_ValidSet_AppliesAndReturnsNewValues()
    {
        EnableBoth();
        JsonObject result = await CallAsync("set_tray_icons", new JsonObject
        {
            ["weekly"] = new JsonObject { ["low_threshold"] = 30, ["high_threshold"] = 90, ["high_color"] = "#ff0000" },
            ["fable"] = new JsonObject { ["visible"] = true },
            ["font_bold"] = false,
            ["icon_order"] = new JsonArray("fable", "Weekly"),
            ["refresh_seconds"] = 120,
        });
        Assert.Null(result["isError"]);
        ConfigData c = _config.Current;
        Assert.Equal(30, c.Weekly.LowThreshold);
        Assert.Equal(90, c.Weekly.HighThreshold);
        Assert.Equal("#FFFF0000", c.Weekly.HighColor);
        Assert.True(c.Fable.Visible);
        Assert.False(c.FontBold);
        Assert.Equal(["Fable", "Weekly", "Session"], c.IconOrder);
        Assert.Equal(120, c.RefreshSeconds);
        Assert.Equal(50, c.Session.LowThreshold); // untouched
        Assert.Equal(1, _uiCalls);
        Assert.Equal("#FFFF0000", result["structuredContent"]!["weekly"]!["high_color"]!.GetValue<string>());
    }

    [Fact]
    public async Task TaskMonitor_ValidSet_AppliesAndReturnsNewValues()
    {
        EnableBoth();
        JsonObject result = await CallAsync("set_task_monitor", new JsonObject
        {
            ["enabled"] = true,
            ["background_mode"] = "custom",
            ["background_color"] = "#112233",
            ["activity_source"] = "textonly",
            ["font_size"] = 14,
            ["width"] = 400,
            ["auto_hide"] = true,
        });
        Assert.Null(result["isError"]);
        ConfigData c = _config.Current;
        Assert.True(c.TaskMonitorEnabled);
        Assert.Equal(TaskMonitorBackgroundMode.Custom, c.TaskMonitorBackgroundMode);
        Assert.Equal("#112233", c.TaskMonitorBackgroundColor);
        Assert.Equal(AgentActivitySource.TextOnly, c.AgentActivitySource);
        Assert.Equal(14, c.TaskMonitorFontSize);
        Assert.Equal(400, c.TaskMonitorWidth);
        Assert.True(c.TaskMonitorAutoHide);
        Assert.Equal("Custom", result["structuredContent"]!["background_mode"]!.GetValue<string>());

        await CallAsync("set_task_monitor", new JsonObject { ["width"] = null });
        Assert.Null(_config.Current.TaskMonitorWidth);
    }

    [Fact]
    public async Task InvalidArguments_ApplyNothing_AndListEveryProblem()
    {
        EnableBoth();
        ConfigData before = _config.Current;
        JsonObject tray = await CallAsync("set_tray_icons", new JsonObject
        {
            ["font_bold"] = false, // valid, but must not be applied either
            ["session"] = new JsonObject { ["low_color"] = "red" },
            ["refresh_seconds"] = 5,
            ["bogus"] = 1,
        });
        Assert.True(tray["isError"]!.GetValue<bool>());
        string text = tray["content"]![0]!["text"]!.GetValue<string>();
        Assert.Contains("session.low_color", text);
        Assert.Contains("refresh_seconds", text);
        Assert.Contains("bogus", text);

        JsonObject monitor = await CallAsync("set_task_monitor", new JsonObject
        {
            ["enabled"] = true,
            ["text_opacity"] = 0.1,
            ["text_mode"] = "Rainbow",
            ["height"] = 10,
        });
        Assert.True(monitor["isError"]!.GetValue<bool>());
        string monitorText = monitor["content"]![0]!["text"]!.GetValue<string>();
        Assert.Contains("text_opacity", monitorText);
        Assert.Contains("text_mode", monitorText);
        Assert.Contains("height", monitorText);

        Assert.Same(before, _config.Current);
        Assert.Equal(0, _uiCalls);
    }

    [Fact]
    public async Task Thresholds_LowAboveHigh_IsRejected_AlsoAgainstTheStoredValue()
    {
        EnableBoth();
        JsonObject both = await CallAsync("set_tray_icons", new JsonObject { ["session"] = new JsonObject { ["low_threshold"] = 70, ["high_threshold"] = 60 } });
        Assert.True(both["isError"]!.GetValue<bool>());
        Assert.Contains("must not exceed", both["content"]![0]!["text"]!.GetValue<string>());

        // Stored high is 80.
        JsonObject lowOnly = await CallAsync("set_tray_icons", new JsonObject { ["session"] = new JsonObject { ["low_threshold"] = 85 } });
        Assert.True(lowOnly["isError"]!.GetValue<bool>());
        Assert.Equal(50, _config.Current.Session.LowThreshold);

        JsonObject equal = await CallAsync("set_tray_icons", new JsonObject { ["session"] = new JsonObject { ["low_threshold"] = 80 } });
        Assert.Null(equal["isError"]);
        Assert.Equal(80, _config.Current.Session.LowThreshold);
    }

    private static async Task<string[]> ToolNamesAsync(McpRequestHandler handler)
    {
        JsonObject? response = await handler.HandleAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/list" });
        return response!["result"]!["tools"]!.AsArray().Select(x => x!["name"]!.GetValue<string>()).ToArray();
    }

    private static async Task<JsonObject> SendCallAsync(McpRequestHandler handler, string name)
        => (await handler.HandleAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = name, ["arguments"] = new JsonObject() },
        }))!;

    [Fact]
    public void TasksAndUsageSwitches_AreOnByDefault()
    {
        Assert.True(_config.Current.McpTasksToolEnabled);
        Assert.True(_config.Current.UsageEnabled);
    }

    [Fact]
    public async Task GetTasks_SwitchedOff_IsNotListed_AndIsUnknownTool()
    {
        McpRequestHandler handler = new(_usage, new TaskRegistry(TimeProvider.System), () => true, settings: new McpSettingsTools(_config, a => a()));
        Assert.Contains("get_tasks", await ToolNamesAsync(handler));
        Assert.Null((await SendCallAsync(handler, "get_tasks"))["error"]);

        _config.Update(c => c with { McpTasksToolEnabled = false });
        Assert.DoesNotContain("get_tasks", await ToolNamesAsync(handler));
        JsonObject response = await SendCallAsync(handler, "get_tasks");
        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal("Unknown tool: get_tasks", response["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task UsageOff_HidesGetUsageAndSetTrayIcons_ButNotSetTaskMonitor()
    {
        EnableBoth();
        _config.Update(c => c with { UsageEnabled = false });
        Assert.Equal(["set_task_monitor"], await ToolNamesAsync());
        foreach (string name in new[] { "get_usage", "set_tray_icons" })
        {
            JsonObject response = await SendCallAsync(name, null);
            Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
            Assert.Equal($"Unknown tool: {name}", response["error"]!["message"]!.GetValue<string>());
        }
        Assert.Equal(0, _uiCalls);

        _config.Update(c => c with { UsageEnabled = true });
        Assert.Equal(["get_usage", "set_tray_icons", "set_task_monitor"], await ToolNamesAsync());
    }
}
