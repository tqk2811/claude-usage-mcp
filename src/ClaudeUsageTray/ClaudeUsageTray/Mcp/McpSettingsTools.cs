using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClaudeUsageTray.Config;
using ClaudeUsageTray.Config.Enums;
using ClaudeUsageTray.Config.Helpers;
using ClaudeUsageTray.Config.Models;
using ClaudeUsageTray.Tray.Enums;
using ClaudeUsageTray.UI.Helpers;

namespace ClaudeUsageTray.Mcp;

/// <summary>
/// MCP tools <c>set_tray_icons</c> and <c>set_task_monitor</c>: read (no arguments) or change app settings. Each is
/// offered only while its switch in <see cref="ConfigData"/> is on, read at every request. Arguments are validated in
/// full before anything is applied (all-or-nothing); the change goes through <see cref="AppConfig.Update"/> on the
/// thread <c>runOnUi</c> marshals to, so <see cref="AppConfig.Changed"/> subscribers (tray, task monitor, hooks
/// install) react exactly as for a change made in Settings. Does not own the config.
/// </summary>
public sealed class McpSettingsTools
{
    public const string TrayIconsToolName = "set_tray_icons";
    public const string TaskMonitorToolName = "set_task_monitor";

    /// <summary>Upper bound for the task monitor size; the window is clamped to the screen anyway.</summary>
    private const double MaxTaskMonitorSize = 10000;
    private const int MaxFontFamilyLength = 100;

    private static readonly JsonSerializerOptions _indented = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true };
    private static readonly string[] _iconKeys = ["session", "weekly", "fable"];
    private static readonly string[] _iconProps = ["visible", "low_threshold", "high_threshold", "low_color", "mid_color", "high_color", "background_color"];
    private static readonly string[] _trayProps = [.. _iconKeys, "font_family", "font_bold", "icon_order", "refresh_seconds"];
    private static readonly string[] _monitorProps =
    [
        "enabled", "background_opacity", "text_opacity", "font_size", "background_mode", "background_color",
        "text_mode", "text_color", "activity_source", "click_through", "auto_hide", "auto_height", "width", "height",
    ];

    private readonly AppConfig _config;
    private readonly Action<Action> _runOnUi;

    /// <param name="runOnUi">Runs the action synchronously on the dispatcher thread (exceptions propagate); tests pass <c>a =&gt; a()</c>.</param>
    public McpSettingsTools(AppConfig config, Action<Action> runOnUi)
    {
        _config = config;
        _runOnUi = runOnUi;
    }

    /// <summary>Also needs <see cref="ConfigData.UsageEnabled"/>: the tray icons belong to the usage feature.</summary>
    public bool IsTrayIconsToolEnabled => _config.Current.McpTrayIconsToolEnabled && _config.Current.UsageEnabled;

    /// <summary>Master usage switch; <c>get_usage</c> is offered only while on.</summary>
    public bool IsUsageEnabled => _config.Current.UsageEnabled;

    /// <summary>Switch of <c>get_tasks</c>.</summary>
    public bool IsTasksToolEnabled => _config.Current.McpTasksToolEnabled;

    public bool IsTaskMonitorToolEnabled => _config.Current.McpTaskMonitorToolEnabled;

    /// <summary>The tools whose switch is on, in a fixed order.</summary>
    public IEnumerable<JsonObject> BuildEnabledTools()
    {
        if (IsTrayIconsToolEnabled)
            yield return BuildTrayIconsTool();
        if (IsTaskMonitorToolEnabled)
            yield return BuildTaskMonitorTool();
    }

    /// <returns>The tool result, or <c>null</c> when <paramref name="name"/> is not one of these tools or its switch is off.</returns>
    public JsonObject? TryCall(string? name, JsonObject? args)
    {
        if (name == TrayIconsToolName && IsTrayIconsToolEnabled)
            return CallTrayIcons(args);
        if (name == TaskMonitorToolName && IsTaskMonitorToolEnabled)
            return CallTaskMonitor(args);
        return null;
    }

    // ---- set_tray_icons ----

    private JsonObject CallTrayIcons(JsonObject? args)
    {
        if (args is null || args.Count == 0)
            return Result("Tray icon settings (current)", TrayIconsJson(_config.Current));

        ArgReader r = new();
        r.RejectUnknown(args, _trayProps, "");
        ConfigData current = _config.Current;
        Func<ConfigData, ConfigData> change = c => c;

        foreach (string key in _iconKeys)
        {
            if (!args.ContainsKey(key))
                continue;
            if (args[key] is not JsonObject icon)
            {
                r.Error($"{key}: expected an object");
                continue;
            }
            r.RejectUnknown(icon, _iconProps, key + ".");
            IconSettings before = GetIcon(current, key);
            bool? visible = r.Bool(icon, "visible", key);
            int? low = r.Int(icon, "low_threshold", 0, 100, key);
            int? high = r.Int(icon, "high_threshold", 0, 100, key);
            string? lowColor = r.ArgbColor(icon, "low_color", key);
            string? midColor = r.ArgbColor(icon, "mid_color", key);
            string? highColor = r.ArgbColor(icon, "high_color", key);
            string? backColor = r.ArgbColor(icon, "background_color", key);
            int lowAfter = low ?? before.LowThreshold;
            int highAfter = high ?? before.HighThreshold;
            if ((low is not null || high is not null) && lowAfter > highAfter)
                r.Error($"{key}: low_threshold ({lowAfter}) must not exceed high_threshold ({highAfter})");

            Func<IconSettings, IconSettings> iconChange = s => s with
            {
                Visible = visible ?? s.Visible,
                LowThreshold = low ?? s.LowThreshold,
                HighThreshold = high ?? s.HighThreshold,
                LowColor = lowColor ?? s.LowColor,
                MidColor = midColor ?? s.MidColor,
                HighColor = highColor ?? s.HighColor,
                BackgroundColor = backColor ?? s.BackgroundColor,
            };
            Func<ConfigData, ConfigData> previous = change;
            change = c =>
            {
                ConfigData p = previous(c);
                return key switch
                {
                    "session" => p with { Session = iconChange(p.Session) },
                    "weekly" => p with { Weekly = iconChange(p.Weekly) },
                    _ => p with { Fable = iconChange(p.Fable) },
                };
            };
        }

        string? font = null;
        if (args.ContainsKey("font_family"))
        {
            string? f = r.String(args, "font_family", "")?.Trim();
            if (f is not null && (f.Length == 0 || f.Length > MaxFontFamilyLength))
                r.Error($"font_family: expected a non-empty font name of at most {MaxFontFamilyLength} characters");
            else
                font = f;
        }
        bool? bold = r.Bool(args, "font_bold", "");
        int? refresh = r.Int(args, "refresh_seconds", ConfigData.MinRefreshSeconds, ConfigData.MaxRefreshSeconds, "");
        string[]? order = null;
        if (args.ContainsKey("icon_order"))
        {
            if (args["icon_order"] is not JsonArray array)
                r.Error("icon_order: expected an array of icon names (Session, Weekly, Fable)");
            else
            {
                List<string> names = [];
                foreach (JsonNode? item in array)
                {
                    if (item is JsonValue v && v.TryGetValue(out string? s) && TryParseEnum(s, out UsageIconKind kind))
                        names.Add(kind.ToString());
                    else
                        r.Error($"icon_order: unknown icon '{item?.ToJsonString()}' (use Session, Weekly, Fable)");
                }
                if (names.Distinct().Count() != names.Count)
                    r.Error("icon_order: an icon is listed twice");
                order = AppConfig.NormalizeIconOrder(names);
            }
        }

        if (r.HasErrors)
            return r.ToErrorResult();

        Func<ConfigData, ConfigData> icons = change;
        return Apply(c => icons(c) with
        {
            FontFamily = font ?? c.FontFamily,
            FontBold = bold ?? c.FontBold,
            RefreshSeconds = refresh ?? c.RefreshSeconds,
            IconOrder = order ?? c.IconOrder,
        }, "Tray icon settings (updated)", TrayIconsJson);
    }

    private static IconSettings GetIcon(ConfigData c, string key) => key switch
    {
        "session" => c.Session,
        "weekly" => c.Weekly,
        _ => c.Fable,
    };

    private static JsonObject IconJson(IconSettings s) => new()
    {
        ["visible"] = s.Visible,
        ["low_threshold"] = s.LowThreshold,
        ["high_threshold"] = s.HighThreshold,
        ["low_color"] = s.LowColor,
        ["mid_color"] = s.MidColor,
        ["high_color"] = s.HighColor,
        ["background_color"] = s.BackgroundColor,
    };

    private static JsonObject TrayIconsJson(ConfigData c) => new()
    {
        ["session"] = IconJson(c.Session),
        ["weekly"] = IconJson(c.Weekly),
        ["fable"] = IconJson(c.Fable),
        ["font_family"] = c.FontFamily,
        ["font_bold"] = c.FontBold,
        ["icon_order"] = new JsonArray(c.IconOrder.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
        ["refresh_seconds"] = c.RefreshSeconds,
    };

    // ---- set_task_monitor ----

    private JsonObject CallTaskMonitor(JsonObject? args)
    {
        if (args is null || args.Count == 0)
            return Result("Task monitor settings (current)", TaskMonitorJson(_config.Current));

        ArgReader r = new();
        r.RejectUnknown(args, _monitorProps, "");
        bool? enabled = r.Bool(args, "enabled", "");
        double? backOpacity = r.Number(args, "background_opacity", ConfigData.MinTaskMonitorBackgroundOpacity, ConfigData.MaxTaskMonitorBackgroundOpacity);
        double? textOpacity = r.Number(args, "text_opacity", ConfigData.MinTaskMonitorTextOpacity, ConfigData.MaxTaskMonitorTextOpacity);
        double? fontSize = r.Number(args, "font_size", ConfigData.MinTaskMonitorFontSize, ConfigData.MaxTaskMonitorFontSize);
        TaskMonitorBackgroundMode? backMode = r.Enum<TaskMonitorBackgroundMode>(args, "background_mode");
        string? backColor = r.RgbColor(args, "background_color");
        TaskMonitorTextMode? textMode = r.Enum<TaskMonitorTextMode>(args, "text_mode");
        string? textColor = r.RgbColor(args, "text_color");
        AgentActivitySource? source = r.Enum<AgentActivitySource>(args, "activity_source");
        bool? clickThrough = r.Bool(args, "click_through", "");
        bool? autoHide = r.Bool(args, "auto_hide", "");
        bool? autoHeight = r.Bool(args, "auto_height", "");
        (bool set, double? value) width = r.Size(args, "width", ConfigData.MinTaskMonitorWidth);
        (bool set, double? value) height = r.Size(args, "height", ConfigData.MinTaskMonitorHeight);

        if (r.HasErrors)
            return r.ToErrorResult();

        return Apply(c => c with
        {
            TaskMonitorEnabled = enabled ?? c.TaskMonitorEnabled,
            TaskMonitorBackgroundOpacity = backOpacity ?? c.TaskMonitorBackgroundOpacity,
            TaskMonitorTextOpacity = textOpacity ?? c.TaskMonitorTextOpacity,
            TaskMonitorFontSize = fontSize ?? c.TaskMonitorFontSize,
            TaskMonitorBackgroundMode = backMode ?? c.TaskMonitorBackgroundMode,
            TaskMonitorBackgroundColor = backColor ?? c.TaskMonitorBackgroundColor,
            TaskMonitorTextMode = textMode ?? c.TaskMonitorTextMode,
            TaskMonitorTextColor = textColor ?? c.TaskMonitorTextColor,
            AgentActivitySource = source ?? c.AgentActivitySource,
            TaskMonitorClickThrough = clickThrough ?? c.TaskMonitorClickThrough,
            TaskMonitorAutoHide = autoHide ?? c.TaskMonitorAutoHide,
            TaskMonitorAutoHeight = autoHeight ?? c.TaskMonitorAutoHeight,
            TaskMonitorWidth = width.set ? width.value : c.TaskMonitorWidth,
            TaskMonitorHeight = height.set ? height.value : c.TaskMonitorHeight,
        }, "Task monitor settings (updated)", TaskMonitorJson);
    }

    private static JsonObject TaskMonitorJson(ConfigData c) => new()
    {
        ["enabled"] = c.TaskMonitorEnabled,
        ["background_opacity"] = c.TaskMonitorBackgroundOpacity,
        ["text_opacity"] = c.TaskMonitorTextOpacity,
        ["font_size"] = c.TaskMonitorFontSize,
        ["background_mode"] = c.TaskMonitorBackgroundMode.ToString(),
        ["background_color"] = c.TaskMonitorBackgroundColor,
        ["text_mode"] = c.TaskMonitorTextMode.ToString(),
        ["text_color"] = c.TaskMonitorTextColor,
        ["activity_source"] = c.AgentActivitySource.ToString(),
        ["click_through"] = c.TaskMonitorClickThrough,
        ["auto_hide"] = c.TaskMonitorAutoHide,
        ["auto_height"] = c.TaskMonitorAutoHeight,
        ["width"] = c.TaskMonitorWidth,
        ["height"] = c.TaskMonitorHeight,
    };

    // ---- shared ----

    private JsonObject Apply(Func<ConfigData, ConfigData> change, string title, Func<ConfigData, JsonObject> toJson)
    {
        try
        {
            ConfigData? after = null;
            _runOnUi(() =>
            {
                _config.Update(change);
                after = _config.Current; // after Changed: e.g. the task monitor turns itself off when installing hooks failed
            });
            return Result(title, toJson(after ?? _config.Current));
        }
        catch (Exception ex)
        {
            return ErrorResult($"Error: could not save the settings: {ex.Message}");
        }
    }

    private static JsonObject Result(string title, JsonObject payload)
    {
        string json = payload.ToJsonString(_indented).Replace("\r\n", "\n");
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = title + "\n\n" + json }),
            ["structuredContent"] = payload,
        };
    }

    private static JsonObject ErrorResult(string message) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = message }),
        ["isError"] = true,
    };

    private static bool TryParseEnum<T>(string? text, out T value) where T : struct, Enum
        => Enum.TryParse(text?.Trim(), true, out value) && Enum.IsDefined(value) && !int.TryParse(text, out _);

    private static JsonArray EnumNames<T>() where T : struct, Enum
        => new(Enum.GetNames<T>().Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());

    private static JsonObject Prop(string type, string description) => new() { ["type"] = type, ["description"] = description };

    private static JsonObject Range(string type, double min, double max, string? description = null)
    {
        JsonObject o = new() { ["type"] = type, ["minimum"] = min, ["maximum"] = max };
        if (description is not null)
            o["description"] = description;
        return o;
    }

    private static JsonObject BuildTrayIconsTool()
    {
        const string argb = "Color #RRGGBB or #AARRGGBB.";
        JsonObject Icon() => new()
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["visible"] = new JsonObject { ["type"] = "boolean" },
                ["low_threshold"] = Range("integer", 0, 100, "Percent below which low_color is used."),
                ["high_threshold"] = Range("integer", 0, 100, "Percent from which high_color is used (>= low_threshold); mid_color in between."),
                ["low_color"] = Prop("string", argb),
                ["mid_color"] = Prop("string", argb),
                ["high_color"] = Prop("string", argb),
                ["background_color"] = Prop("string", argb + " #00000000 = transparent."),
            },
            ["additionalProperties"] = false,
        };
        return new JsonObject
        {
            ["name"] = TrayIconsToolName,
            ["description"] = "Read or change the tray usage icons (session = 5-hour limit, weekly, fable = Fable weekly limit). "
                + "No arguments: returns the current settings. With arguments: changes only the given fields (all-or-nothing) and returns the new settings.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["session"] = Icon(),
                    ["weekly"] = Icon(),
                    ["fable"] = Icon(),
                    ["font_family"] = Prop("string", "Font of the icon number, e.g. Segoe UI."),
                    ["font_bold"] = new JsonObject { ["type"] = "boolean" },
                    ["icon_order"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["items"] = new JsonObject { ["type"] = "string", ["enum"] = EnumNames<UsageIconKind>() },
                        ["description"] = "Left-to-right order; missing icons are appended.",
                    },
                    ["refresh_seconds"] = Range("integer", ConfigData.MinRefreshSeconds, ConfigData.MaxRefreshSeconds, "Usage refresh interval."),
                },
                ["additionalProperties"] = false,
            },
        };
    }

    private static JsonObject BuildTaskMonitorTool() => new()
    {
        ["name"] = TaskMonitorToolName,
        ["description"] = "Read or change the Task monitor overlay (live list of subagents/background tasks of Claude Code sessions). "
            + "No arguments: returns the current settings. With arguments: changes only the given fields (all-or-nothing) and returns the new settings. "
            + "enabled=true also installs the tray's Claude Code hooks; false removes them.",
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["enabled"] = new JsonObject { ["type"] = "boolean" },
                ["background_opacity"] = Range("number", ConfigData.MinTaskMonitorBackgroundOpacity, ConfigData.MaxTaskMonitorBackgroundOpacity),
                ["text_opacity"] = Range("number", ConfigData.MinTaskMonitorTextOpacity, ConfigData.MaxTaskMonitorTextOpacity),
                ["font_size"] = Range("number", ConfigData.MinTaskMonitorFontSize, ConfigData.MaxTaskMonitorFontSize),
                ["background_mode"] = new JsonObject { ["type"] = "string", ["enum"] = EnumNames<TaskMonitorBackgroundMode>(), ["description"] = "Theme follows light/dark; Custom uses background_color." },
                ["background_color"] = Prop("string", "#RRGGBB."),
                ["text_mode"] = new JsonObject { ["type"] = "string", ["enum"] = EnumNames<TaskMonitorTextMode>(), ["description"] = "Auto contrasts with the background; Custom uses text_color." },
                ["text_color"] = Prop("string", "#RRGGBB."),
                ["activity_source"] = new JsonObject { ["type"] = "string", ["enum"] = EnumNames<AgentActivitySource>(), ["description"] = "Latest subagent activity shown: last text or tool call, or text only." },
                ["click_through"] = Prop("boolean", "Clicks pass through the overlay (it cannot be dragged)."),
                ["auto_hide"] = Prop("boolean", "Hide while no Claude Code session is open."),
                ["auto_height"] = Prop("boolean", "Height follows the content."),
                ["width"] = new JsonObject { ["type"] = new JsonArray("number", "null"), ["minimum"] = ConfigData.MinTaskMonitorWidth, ["maximum"] = MaxTaskMonitorSize, ["description"] = "DIP; null = default." },
                ["height"] = new JsonObject { ["type"] = new JsonArray("number", "null"), ["minimum"] = ConfigData.MinTaskMonitorHeight, ["maximum"] = MaxTaskMonitorSize, ["description"] = "DIP; null = default." },
            },
            ["additionalProperties"] = false,
        },
    };

    /// <summary>Reads optional arguments and collects every problem, so one call reports them all.</summary>
    private sealed class ArgReader
    {
        private readonly List<string> _errors = [];

        public bool HasErrors => _errors.Count > 0;

        public void Error(string message) => _errors.Add(message);

        public JsonObject ToErrorResult() => ErrorResult("Invalid arguments, nothing was changed:\n- " + string.Join("\n- ", _errors));

        public void RejectUnknown(JsonObject obj, string[] known, string prefix)
        {
            foreach (string key in obj.Select(x => x.Key).Where(x => !known.Contains(x)))
                Error($"{prefix}{key}: unknown property (known: {string.Join(", ", known)})");
        }

        private static string Path(string parent, string name) => parent.Length == 0 ? name : parent + "." + name;

        public bool? Bool(JsonObject obj, string name, string parent)
        {
            if (!obj.ContainsKey(name))
                return null;
            if (obj[name] is JsonValue v && v.TryGetValue(out bool b))
                return b;
            Error($"{Path(parent, name)}: expected true or false");
            return null;
        }

        public string? String(JsonObject obj, string name, string parent)
        {
            if (!obj.ContainsKey(name))
                return null;
            if (obj[name] is JsonValue v && v.TryGetValue(out string? s))
                return s;
            Error($"{Path(parent, name)}: expected a string");
            return null;
        }

        private bool TryNumber(JsonObject obj, string name, out double value)
        {
            value = 0;
            // Via the JSON text: an in-memory JsonValue<int> does not convert to double with TryGetValue.
            return obj[name] is JsonValue v && v.GetValueKind() == JsonValueKind.Number
                && double.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
        }

        public int? Int(JsonObject obj, string name, int min, int max, string parent)
        {
            if (!obj.ContainsKey(name))
                return null;
            if (TryNumber(obj, name, out double d) && d == Math.Floor(d) && d >= min && d <= max)
                return (int)d;
            Error($"{Path(parent, name)}: expected a whole number from {min} to {max}");
            return null;
        }

        public double? Number(JsonObject obj, string name, double min, double max)
        {
            if (!obj.ContainsKey(name))
                return null;
            if (TryNumber(obj, name, out double d) && d >= min && d <= max)
                return d;
            Error(string.Create(CultureInfo.InvariantCulture, $"{name}: expected a number from {min} to {max}"));
            return null;
        }

        /// <returns><c>set</c> false when absent; a <c>null</c> value resets to the default size.</returns>
        public (bool set, double? value) Size(JsonObject obj, string name, double min)
        {
            if (!obj.ContainsKey(name))
                return (false, null);
            if (obj[name] is null)
                return (true, null);
            if (TryNumber(obj, name, out double d) && d >= min && d <= MaxTaskMonitorSize)
                return (true, d);
            Error(string.Create(CultureInfo.InvariantCulture, $"{name}: expected null or a number from {min} to {MaxTaskMonitorSize}"));
            return (false, null);
        }

        public T? Enum<T>(JsonObject obj, string name) where T : struct, System.Enum
        {
            if (!obj.ContainsKey(name))
                return null;
            if (obj[name] is JsonValue v && v.TryGetValue(out string? s) && TryParseEnum(s, out T value))
                return value;
            Error($"{name}: expected one of {string.Join(", ", System.Enum.GetNames<T>())}");
            return null;
        }

        /// <summary>Tray icon color: <c>#RRGGBB</c> or <c>#AARRGGBB</c>, stored as <c>#AARRGGBB</c> like the Settings color picker.</summary>
        public string? ArgbColor(JsonObject obj, string name, string parent)
        {
            string? s = String(obj, name, parent);
            if (s is null)
                return null;
            if (ColorHexHelper.TryParse(s, out uint argb))
                return ColorHexHelper.Format(argb);
            Error($"{Path(parent, name)}: '{s}' is not a color (#RRGGBB or #AARRGGBB)");
            return null;
        }

        /// <summary>Task monitor color: <c>#RRGGBB</c>, stored upper case like Settings.</summary>
        public string? RgbColor(JsonObject obj, string name)
        {
            string? s = String(obj, name, "");
            if (s is null)
                return null;
            string? color = TaskMonitorColors.Normalize(s);
            if (color is null)
                Error($"{name}: '{s}' is not a color (#RRGGBB)");
            return color;
        }
    }
}
