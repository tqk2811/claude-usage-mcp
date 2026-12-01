using System.Text.Json.Nodes;
using ClaudeUsageTray.Hooks;

namespace ClaudeUsageTray.Tests.Hooks;

public sealed class ClaudeHookInstallerTests : IDisposable
{
    private const string Url = "http://127.0.0.1:52417/hooks";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cut-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string _path;
    private readonly ClaudeHookInstaller _installer;

    public ClaudeHookInstallerTests()
    {
        _path = Path.Combine(_dir, ".claude", "settings.json");
        _installer = new ClaudeHookInstaller(_path, null);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private void WriteSettings(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, json);
    }

    private JsonObject ReadSettings() => (JsonObject)JsonNode.Parse(File.ReadAllText(_path))!;

    private const string UserSettings = """
        {
          "model": "opus",
          "hooks": {
            "PostToolUse": [
              { "matcher": "Edit", "hooks": [ { "type": "command", "command": "fmt.cmd" } ] }
            ],
            "Notification": [ { "hooks": [ { "type": "command", "command": "beep" } ] } ]
          },
          "permissions": { "allow": [ "Bash(git status)" ] },
          "env": { "NOTE": "giữ nguyên <tiếng Việt> & +" }
        }
        """;

    [Fact]
    public void Install_MissingFile_CreatesAllEvents()
    {
        Assert.True(_installer.Install(Url));
        JsonObject hooks = (JsonObject)ReadSettings()["hooks"]!;
        Assert.Equal(["SessionEnd", "SubagentStart", "SubagentStop", "Stop", "PostToolUse"], hooks.Select(x => x.Key));
        JsonObject post = (JsonObject)hooks["PostToolUse"]![0]!;
        Assert.Equal("Bash|PowerShell|Agent|Workflow|Monitor|TaskStop", (string?)post["matcher"]);
        JsonObject hook = (JsonObject)post["hooks"]![0]!;
        Assert.Equal("http", (string?)hook["type"]);
        Assert.Equal(Url, (string?)hook["url"]);
        Assert.Equal(1, (int)hooks["SessionEnd"]![0]!["hooks"]![0]!["timeout"]!);
        Assert.True(_installer.IsInstalled(Url));
        Assert.False(hooks.ContainsKey("SessionStart"));
    }

    [Fact]
    public void InstallThenUninstall_KeepsUserSettingsAndOrder()
    {
        WriteSettings(UserSettings);
        JsonObject original = ReadSettings();

        Assert.True(_installer.Install(Url));
        JsonObject installed = ReadSettings();
        Assert.Equal(["model", "hooks", "permissions", "env"], installed.Select(x => x.Key));
        JsonArray post = (JsonArray)installed["hooks"]!["PostToolUse"]!;
        Assert.Equal(2, post.Count);
        Assert.Equal("Edit", (string?)post[0]!["matcher"]);
        Assert.Contains("giữ nguyên <tiếng Việt> & +", File.ReadAllText(_path));

        Assert.True(_installer.Uninstall());
        Assert.True(JsonNode.DeepEquals(original, ReadSettings()));
        Assert.False(_installer.IsInstalled(Url));
    }

    [Fact]
    public void Install_Twice_DoesNotRewrite()
    {
        WriteSettings(UserSettings);
        Assert.True(_installer.Install(Url));
        Assert.False(_installer.Install(Url));
    }

    [Fact]
    public void Install_NewPort_ReplacesOldEntries()
    {
        _installer.Install(Url);
        Assert.True(_installer.Install("http://127.0.0.1:6000/hooks"));
        string text = File.ReadAllText(_path);
        Assert.DoesNotContain("52417", text);
        JsonObject hooks = (JsonObject)ReadSettings()["hooks"]!;
        Assert.All(hooks, x => Assert.Single((JsonArray)x.Value!));
        Assert.True(_installer.IsInstalled("http://127.0.0.1:6000/hooks"));
        Assert.False(_installer.IsInstalled(Url));
    }

    [Fact]
    public void Uninstall_OnlyTrayFile_RemovesHooksKey()
    {
        WriteSettings("""{ "model": "opus" }""");
        _installer.Install(Url);
        Assert.True(_installer.Uninstall());
        Assert.Equal(["model"], ReadSettings().Select(x => x.Key));
        Assert.False(_installer.Uninstall());
    }

    [Fact]
    public void Uninstall_KeepsForeignHookInSharedGroup_AndPreexistingEmptyLists()
    {
        WriteSettings($$"""
            { "hooks": {
                "Stop": [ { "hooks": [ { "type": "http", "url": "{{Url}}" }, { "type": "command", "command": "x" } ] } ],
                "SubagentStop": [],
                "Other": [ { "hooks": [ { "type": "http", "url": "http://example.com/hooks" } ] } ]
            } }
            """);
        Assert.True(_installer.Uninstall());
        JsonObject hooks = (JsonObject)ReadSettings()["hooks"]!;
        JsonArray stop = (JsonArray)hooks["Stop"]![0]!["hooks"]!;
        Assert.Equal("command", (string?)Assert.Single(stop)!["type"]);
        Assert.Empty((JsonArray)hooks["SubagentStop"]!);
        Assert.Single((JsonArray)hooks["Other"]!);
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("[1]")]
    [InlineData("""{ "hooks": [] }""")]
    public void InvalidFile_IsNeverWritten(string content)
    {
        WriteSettings(content);
        Assert.Throws<InvalidDataException>(() => _installer.Install(Url));
        Assert.Throws<InvalidDataException>(() => _installer.Uninstall());
        Assert.Equal(content, File.ReadAllText(_path));
        Assert.False(_installer.IsInstalled(Url));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(_path)!, "*.tmp"));
    }

    [Fact]
    public void EmptyFile_IsTreatedAsEmptyObject()
    {
        WriteSettings("  ");
        Assert.True(_installer.Install(Url));
        Assert.True(_installer.IsInstalled(Url));
    }
}
