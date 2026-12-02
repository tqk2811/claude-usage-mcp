using System.Text;
using ClaudeUsageTray.Tasks;
using ClaudeUsageTray.Tasks.Enums;
using ClaudeUsageTray.Tasks.Models;
using ClaudeUsageTray.Tests.Helpers;

namespace ClaudeUsageTray.Tests.Tasks;

public class HookEventParserTests
{
    private readonly HookEventParser _parser = new(null);

    private HookEvent ParseFixture(int index) => _parser.Parse(Fixtures.HookBodies[index])!;

    private HookEvent? Parse(string json) => _parser.Parse(Encoding.UTF8.GetBytes(json));

    [Fact]
    public void BackgroundBash_IsShellTaskWithBackgroundTaskId()
    {
        HookEvent e = ParseFixture(0);
        Assert.Equal(HookEventKind.TaskStarted, e.Kind);
        Assert.Equal(TaskKind.Shell, e.TaskKind);
        Assert.Equal("bfecdayx2", e.TaskId);
        Assert.Equal("Sleep 15 seconds in background", e.Description);
        Assert.Equal(Fixtures.SessionId, e.SessionId);
        Assert.EndsWith("work", e.Cwd);
        Assert.EndsWith(".jsonl", e.TranscriptPath);
    }

    [Fact]
    public void SubagentStart_CarriesAgentId()
    {
        HookEvent e = ParseFixture(1);
        Assert.Equal(HookEventKind.SubagentStarted, e.Kind);
        Assert.Equal("aea351f52fcf65303", e.TaskId);
    }

    [Fact]
    public void AsyncAgent_IsSubagentTaskWithModel()
    {
        HookEvent e = ParseFixture(2);
        Assert.Equal(HookEventKind.TaskStarted, e.Kind);
        Assert.Equal(TaskKind.Subagent, e.TaskKind);
        Assert.Equal("aea351f52fcf65303", e.TaskId);
        Assert.Equal("spike agent", e.Description);
        Assert.Equal("claude-haiku-5-5", e.Model);
    }

    [Fact]
    public void TaskStop_TakesTaskIdFromInput()
    {
        HookEvent e = ParseFixture(4);
        Assert.Equal(HookEventKind.TaskStopped, e.Kind);
        Assert.Equal("bcvk2dqhy", e.TaskId);
    }

    [Fact]
    public void SubagentStop_CarriesAgentId()
    {
        HookEvent e = ParseFixture(5);
        Assert.Equal(HookEventKind.SubagentStopped, e.Kind);
        Assert.Equal("aea351f52fcf65303", e.TaskId);
    }

    [Fact]
    public void Stop_ListsBackgroundTasks()
    {
        HookEvent e = ParseFixture(6);
        Assert.Equal(HookEventKind.Stop, e.Kind);
        BackgroundTaskInfo task = Assert.Single(e.BackgroundTasks!);
        Assert.Equal(new BackgroundTaskInfo("bfecdayx2", "shell"), task);
        Assert.Empty(ParseFixture(8).BackgroundTasks!);
    }

    [Fact]
    public void SessionEnd_IsSessionEnded()
        => Assert.Equal(HookEventKind.SessionEnded, ParseFixture(9).Kind);

    [Fact]
    public void ForegroundBash_IsOnlyActivity()
    {
        HookEvent? e = Parse("""{"session_id":"s","hook_event_name":"PostToolUse","tool_name":"Bash","tool_input":{"command":"ls"},"tool_response":{"stdout":"x"}}""");
        Assert.Equal(HookEventKind.Activity, e!.Kind);
    }

    [Fact]
    public void ForegroundAgent_IsOnlyActivity()
    {
        HookEvent? e = Parse("""{"session_id":"s","hook_event_name":"PostToolUse","tool_name":"Agent","tool_input":{"description":"d"},"tool_response":{"status":"completed","agentId":"a1"}}""");
        Assert.Equal(HookEventKind.Activity, e!.Kind);
    }

    [Fact]
    public void BackgroundBash_FallsBackToTextAnswer()
    {
        HookEvent? e = Parse("""{"session_id":"s","hook_event_name":"PostToolUse","tool_name":"PowerShell","tool_input":{"command":"Start-Sleep 9","run_in_background":true},"tool_response":"Command running in background with ID: b123. Output is being written to: C:\\x"}""");
        Assert.Equal(HookEventKind.TaskStarted, e!.Kind);
        Assert.Equal("b123", e.TaskId);
        Assert.Equal("Start-Sleep 9", e.Description);
    }

    [Theory]
    [InlineData("Workflow", TaskKind.Workflow)]
    [InlineData("Monitor", TaskKind.Monitor)]
    public void WorkflowAndMonitor_UseAnyKnownIdField(string tool, TaskKind kind)
    {
        HookEvent? e = Parse($$$"""{"session_id":"s","hook_event_name":"PostToolUse","tool_name":"{{{tool}}}","tool_input":{"description":"watch"},"tool_response":{"taskId":"w9"}}""");
        Assert.Equal(HookEventKind.TaskStarted, e!.Kind);
        Assert.Equal(kind, e.TaskKind);
        Assert.Equal("w9", e.TaskId);
        Assert.Equal("watch", e.Description);
    }

    [Fact]
    public void Workflow_WithoutId_IsOnlyActivity()
    {
        HookEvent? e = Parse("""{"session_id":"s","hook_event_name":"PostToolUse","tool_name":"Workflow","tool_input":{},"tool_response":{"ok":true}}""");
        Assert.Equal(HookEventKind.Activity, e!.Kind);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("""{"hook_event_name":"Stop"}""")]
    public void InvalidOrSessionless_IsNull(string body) => Assert.Null(Parse(body));

    [Fact]
    public void UnknownEvent_IsActivity()
        => Assert.Equal(HookEventKind.Activity, Parse("""{"session_id":"s","hook_event_name":"Notification"}""")!.Kind);
    [Fact]
    public void UserPromptSubmit_IsPromptSubmitted_WithoutPromptText()
    {
        HookEvent e = Parse("""{"session_id":"s","hook_event_name":"UserPromptSubmit","prompt":"secret text"}""")!;
        Assert.Equal(HookEventKind.PromptSubmitted, e.Kind);
        Assert.DoesNotContain("secret", e.ToString());
    }

    [Fact]
    public void Stop_WithoutBackgroundTasks_IsStopWithNullList()
    {
        HookEvent e = Parse("""{"session_id":"s","hook_event_name":"Stop"}""")!;
        Assert.Equal(HookEventKind.Stop, e.Kind);
        Assert.Null(e.BackgroundTasks);
    }

    [Fact]
    public void PreToolUseAskUserQuestion_IsAwaitingUser()
    {
        HookEvent e = Parse("""{"session_id":"s","hook_event_name":"PreToolUse","tool_name":"AskUserQuestion","tool_input":{"questions":[{"question":"secret?"}]}}""")!;
        Assert.Equal(HookEventKind.AwaitingUser, e.Kind);
        Assert.Null(e.Description);
    }

    [Fact]
    public void PreToolUseOtherTool_IsOnlyActivity()
        => Assert.Equal(HookEventKind.Activity, Parse("""{"session_id":"s","hook_event_name":"PreToolUse","tool_name":"Bash","tool_input":{"command":"ls"}}""")!.Kind);

    [Fact]
    public void PermissionRequest_IsAwaitingUser()
    {
        HookEvent e = Parse("""{"session_id":"s","hook_event_name":"PermissionRequest","tool_name":"Bash","tool_input":{"command":"rm -rf x"}}""")!;
        Assert.Equal(HookEventKind.AwaitingUser, e.Kind);
        Assert.Null(e.Description);
    }

    [Fact]
    public void PostToolUseAskUserQuestion_IsUserAnswered()
        => Assert.Equal(HookEventKind.UserAnswered, Parse("""{"session_id":"s","hook_event_name":"PostToolUse","tool_name":"AskUserQuestion","tool_input":{},"tool_response":{"answers":{}}}""")!.Kind);
}
