using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ClaudeUsageTray.Diagnostics;

namespace ClaudeUsageTray.Hooks;

/// <summary>
/// Adds and removes the tray's <c>http</c> hooks in Claude Code's user <c>settings.json</c>. The tray's entries are
/// recognized by their URL (<c>http://127.0.0.1:&lt;any port&gt;/hooks</c>), so a port change replaces them and
/// everything else in the file (other hooks, key order) is kept. The file is written to a temp file next to it and
/// renamed over it; it is only rewritten when something changed. A file that is not a JSON object is never written:
/// the error is logged and thrown as <see cref="InvalidDataException"/>.
/// </summary>
public sealed partial class ClaudeHookInstaller
{
    /// <summary>Hook events the tray listens to, with the per-call timeout in seconds.</summary>
    private static readonly (string Event, string? Matcher, int Timeout)[] _events =
    [
        ("SessionEnd", null, 1),
        ("SubagentStart", null, 2),
        ("SubagentStop", null, 2),
        ("Stop", null, 2),
        ("PostToolUse", "Bash|PowerShell|Agent|Workflow|Monitor|TaskStop", 2),
    ];

    private static readonly JsonSerializerOptions _writeOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [GeneratedRegex(@"^http://127\.0\.0\.1:\d+/hooks/?$", RegexOptions.IgnoreCase)]
    private static partial Regex OwnUrlRegex();

    private readonly string _settingsPath;
    private readonly FileLogger? _log;

    public ClaudeHookInstaller(string settingsPath, FileLogger? log)
    {
        _settingsPath = settingsPath;
        _log = log;
    }

    /// <summary><c>%CLAUDE_CONFIG_DIR%\settings.json</c> when set, otherwise <c>%USERPROFILE%\.claude\settings.json</c>.</summary>
    public static string DefaultSettingsPath
    {
        get
        {
            string? configDir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (string.IsNullOrWhiteSpace(configDir))
                configDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
            return Path.Combine(configDir, "settings.json");
        }
    }

    public string SettingsPath => _settingsPath;

    /// <summary>Points the tray's hooks at <paramref name="url"/>, replacing any earlier entry of the tray.</summary>
    /// <returns><c>true</c> when the file was written.</returns>
    /// <exception cref="InvalidDataException">The file is not a JSON object (nothing was written).</exception>
    public bool Install(string url) => Change(root =>
    {
        // Already exactly in place: leave the file alone (re-adding would move the entries to the end of each list).
        if (ListOwn(root).Order().SequenceEqual(_events.Select(x => Describe(x.Event, x.Matcher, url, x.Timeout)).Order()))
            return;
        RemoveOwn(root);
        JsonObject hooks = root["hooks"] as JsonObject ?? new JsonObject();
        root["hooks"] = hooks;
        foreach ((string name, string? matcher, int timeout) in _events)
        {
            if (hooks[name] is not JsonArray groups)
            {
                groups = [];
                hooks[name] = groups;
            }
            JsonObject group = [];
            if (matcher is not null)
                group["matcher"] = matcher;
            group["hooks"] = new JsonArray(new JsonObject { ["type"] = "http", ["url"] = url, ["timeout"] = timeout });
            groups.Add(group);
        }
    });

    /// <summary>Removes every hook entry of the tray (any port).</summary>
    /// <returns><c>true</c> when the file was written.</returns>
    /// <exception cref="InvalidDataException">The file is not a JSON object (nothing was written).</exception>
    public bool Uninstall() => Change(RemoveOwn);

    /// <summary>Whether the file has a tray hook pointing at exactly <paramref name="url"/>; <c>false</c> when unreadable.</summary>
    public bool IsInstalled(string url)
    {
        try
        {
            JsonObject? root = Read();
            return root?["hooks"] is JsonObject hooks && hooks.Any(x => x.Value is JsonArray groups && groups
                .OfType<JsonObject>().Any(g => g["hooks"] is JsonArray list && list.OfType<JsonObject>()
                    .Any(h => IsOwn(h) && string.Equals(GetString(h, "url"), url, StringComparison.OrdinalIgnoreCase))));
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private bool Change(Action<JsonObject> change)
    {
        JsonObject root = Read() ?? [];
        string before = root.ToJsonString(_writeOptions);
        change(root);
        string after = root.ToJsonString(_writeOptions);
        if (after == before)
            return false;
        Write(after);
        _log?.Info($"Claude Code hooks updated in {_settingsPath}");
        return true;
    }

    /// <returns><c>null</c> when the file does not exist or is empty.</returns>
    private JsonObject? Read()
    {
        if (!File.Exists(_settingsPath))
            return null;
        string text = File.ReadAllText(_settingsPath);
        if (string.IsNullOrWhiteSpace(text))
            return null;
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text);
        }
        catch (JsonException ex)
        {
            _log?.Error($"Claude Code settings are not valid JSON, left untouched: {_settingsPath}", ex);
            throw new InvalidDataException($"{_settingsPath}: {ex.Message}", ex);
        }
        if (node is not JsonObject root || (root["hooks"] is { } hooks && hooks is not JsonObject))
        {
            _log?.Error($"Claude Code settings have an unexpected shape, left untouched: {_settingsPath}");
            throw new InvalidDataException($"{_settingsPath}: expected a JSON object with an object \"hooks\".");
        }
        return root;
    }

    private void Write(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_settingsPath))!);
        string tempPath = $"{_settingsPath}.{Environment.ProcessId}.tmp";
        try
        {
            File.WriteAllText(tempPath, json + Environment.NewLine, new UTF8Encoding(false));
            File.Move(tempPath, _settingsPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    /// <summary>Drops the tray's hooks, then matcher groups and events left empty by that (not ones that were already empty).</summary>
    private static void RemoveOwn(JsonObject root)
    {
        if (root["hooks"] is not JsonObject hooks)
            return;
        bool removedAny = false;
        foreach (string name in hooks.Select(x => x.Key).ToList())
        {
            if (hooks[name] is not JsonArray groups)
                continue;
            bool removedHere = false;
            for (int i = groups.Count - 1; i >= 0; i--)
            {
                if (groups[i] is not JsonObject group || group["hooks"] is not JsonArray list)
                    continue;
                int removed = 0;
                for (int j = list.Count - 1; j >= 0; j--)
                {
                    if (list[j] is JsonObject hook && IsOwn(hook))
                    {
                        list.RemoveAt(j);
                        removed++;
                    }
                }
                if (removed > 0 && list.Count == 0)
                    groups.RemoveAt(i);
                removedHere |= removed > 0;
            }
            if (removedHere && groups.Count == 0)
                hooks.Remove(name);
            removedAny |= removedHere;
        }
        if (removedAny && hooks.Count == 0)
            root.Remove("hooks");
    }

    /// <summary>The tray's hook entries as <c>event|matcher|url|timeout</c>; a group that also holds other hooks does not count as the tray's own.</summary>
    private static List<string> ListOwn(JsonObject root)
    {
        List<string> result = [];
        if (root["hooks"] is not JsonObject hooks)
            return result;
        foreach ((string name, JsonNode? value) in hooks)
        {
            if (value is not JsonArray groups)
                continue;
            foreach (JsonObject group in groups.OfType<JsonObject>())
            {
                if (group["hooks"] is not JsonArray list)
                    continue;
                foreach (JsonObject hook in list.OfType<JsonObject>().Where(IsOwn))
                {
                    int? timeout = hook["timeout"] is JsonValue t && t.TryGetValue(out int seconds) ? seconds : null;
                    result.Add(list.Count == 1 && group.Count == (group.ContainsKey("matcher") ? 2 : 1)
                        ? Describe(name, GetString(group, "matcher"), GetString(hook, "url")!, timeout)
                        : "shared|" + name);
                }
            }
        }
        return result;
    }

    private static string Describe(string name, string? matcher, string url, int? timeout) => $"{name}|{matcher}|{url}|{timeout}";

    private static bool IsOwn(JsonObject hook)
        => GetString(hook, "type") == "http" && GetString(hook, "url") is { } url && OwnUrlRegex().IsMatch(url);

    private static string? GetString(JsonObject obj, string name)
        => obj[name] is JsonValue value && value.TryGetValue(out string? s) ? s : null;
}
