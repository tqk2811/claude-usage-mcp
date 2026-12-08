using System.Text.Json.Serialization;
using ClaudeUsageTray.Config.Enums;
using ClaudeUsageTray.Tray.Enums;

namespace ClaudeUsageTray.Config.Models;

/// <summary>JSON shape of <c>config.json</c>; immutable, changed through <see cref="AppConfig.Update"/>.</summary>
// Setters, not init: the .NET 8 JSON source generator sets init-only properties through an object initializer,
// so a property missing from the file would get default(T) instead of the initializer value. Treat as immutable.
public sealed record ConfigData
{
    public const int MinRefreshSeconds = 30;
    public const int MaxRefreshSeconds = 86400;
    public const string DefaultFontFamily = "Segoe UI";
    public const int MinMcpPort = 1024;
    public const int MaxMcpPort = 65535;
    public const int DefaultMcpPort = 52417;
    public const double MinTaskMonitorBackgroundOpacity = 0.0;
    public const double MaxTaskMonitorBackgroundOpacity = 1.0;
    public const double DefaultTaskMonitorBackgroundOpacity = 0.85;
    public const double MinTaskMonitorTextOpacity = 0.3;
    public const double MaxTaskMonitorTextOpacity = 1.0;
    public const double DefaultTaskMonitorTextOpacity = 1.0;
    public const double MinTaskMonitorFontSize = 9;
    public const double MaxTaskMonitorFontSize = 24;
    public const double DefaultTaskMonitorFontSize = 12;
    public const string DefaultTaskMonitorBackgroundColor = "#202020";
    public const string DefaultTaskMonitorTextColor = "#FFFFFF";
    public const double MinTaskMonitorWidth = 220;
    public const double MinTaskMonitorHeight = 80;
    public const double DefaultTaskMonitorWidth = 340;
    public const double DefaultTaskMonitorHeight = 160;

    public ThemeMode Theme { get; set; } = ThemeMode.System;

    /// <summary>Culture name (<c>en</c>, <c>vi</c>); <c>null</c> = follow the Windows display language.</summary>
    public string? Language { get; set; }

    /// <summary>Not below 30s: the usage value is cached for 30s anyway.</summary>
    public int RefreshSeconds { get; set; } = 60;

    /// <summary>
    /// Left-to-right order of the tray icons as <see cref="UsageIconKind"/> names, every kind exactly once (hidden ones
    /// too, so their place is kept). Strings, not the enum, so an unknown name is dropped instead of breaking the file.
    /// </summary>
    [JsonConverter(typeof(IconOrderJsonConverter))]
    public string[] IconOrder { get; set; } = DefaultIconOrder.Select(x => x.ToString()).ToArray();

    /// <summary>Order used for missing kinds and for configs without an order.</summary>
    public static readonly UsageIconKind[] DefaultIconOrder = [UsageIconKind.Session, UsageIconKind.Weekly, UsageIconKind.Fable];

    /// <summary><see cref="IconOrder"/> parsed; valid after <see cref="AppConfig"/> normalised it.</summary>
    [JsonIgnore]
    public IReadOnlyList<UsageIconKind> IconKindOrder
        => IconOrder.Select(x => Enum.TryParse(x, out UsageIconKind kind) ? kind : (UsageIconKind?)null).OfType<UsageIconKind>().ToArray();

    /// <summary>GDI face name of the tray number; Segoe UI when not installed.</summary>
    public string FontFamily { get; set; } = DefaultFontFamily;

    public bool FontBold { get; set; } = true;

    public IconSettings Session { get; set; } = new();

    public IconSettings Weekly { get; set; } = IconSettings.CreateWeeklyDefault();

    /// <summary>Fable weekly icon; hidden by default and always shown after the session/weekly icons.</summary>
    public IconSettings Fable { get; set; } = IconSettings.CreateFableDefault();

    /// <summary>Port of the MCP HTTP server (<c>http://127.0.0.1:&lt;port&gt;/mcp</c>) the tray runs.</summary>
    public int McpPort { get; set; } = DefaultMcpPort;

    /// <summary>The MCP server offers <c>set_tray_icons</c> (read/change the tray icon look); off by default.</summary>
    public bool McpTrayIconsToolEnabled { get; set; }

    /// <summary>The MCP server offers <c>set_task_monitor</c> (read/change the task monitor settings); off by default.</summary>
    public bool McpTaskMonitorToolEnabled { get; set; }

    /// <summary>The MCP server offers <c>get_tasks</c>; on by default (also for configs written before this switch existed).</summary>
    public bool McpTasksToolEnabled { get; set; } = true;

    /// <summary>
    /// While the task monitor is on, a session is added as soon as its transcript is written, without waiting for its
    /// next hook (sessions already running when the monitor starts). On by default (also for older configs).
    /// </summary>
    public bool TaskDiscoveryEnabled { get; set; } = true;

    /// <summary>
    /// Master switch of the usage feature: polling, usage tray icons and the usage MCP tools (<c>get_usage</c>,
    /// <c>set_tray_icons</c>). Off: no fetch at all and the tray shows only the app icon. On by default.
    /// </summary>
    public bool UsageEnabled { get; set; } = true;

    /// <summary>Task monitor window shown and Claude Code hooks installed in <c>~/.claude/settings.json</c>.</summary>
    public bool TaskMonitorEnabled { get; set; }

    /// <summary>Last position of the task monitor window (DIP); <c>null</c> = top-right corner of the work area.</summary>
    public double? TaskMonitorLeft { get; set; }

    public double? TaskMonitorTop { get; set; }

    /// <summary>Size the user gave the task monitor window (DIP, at least the <c>MinTaskMonitor*</c> values); <c>null</c> = <see cref="DefaultTaskMonitorWidth"/> x <see cref="DefaultTaskMonitorHeight"/>.</summary>
    public double? TaskMonitorWidth { get; set; }

    public double? TaskMonitorHeight { get; set; }

    /// <summary>Opacity of the task monitor card (background and border), kept within [<see cref="MinTaskMonitorBackgroundOpacity"/>, <see cref="MaxTaskMonitorBackgroundOpacity"/>].</summary>
    public double TaskMonitorBackgroundOpacity { get; set; } = DefaultTaskMonitorBackgroundOpacity;

    /// <summary>Opacity of the task monitor text and icons, kept within [<see cref="MinTaskMonitorTextOpacity"/>, <see cref="MaxTaskMonitorTextOpacity"/>].</summary>
    public double TaskMonitorTextOpacity { get; set; } = DefaultTaskMonitorTextOpacity;

    /// <summary>Base font size of the task monitor in DIPs (smaller texts keep their ratio to it), kept within [<see cref="MinTaskMonitorFontSize"/>, <see cref="MaxTaskMonitorFontSize"/>].</summary>
    public double TaskMonitorFontSize { get; set; } = DefaultTaskMonitorFontSize;

    /// <summary>Where the task monitor card color comes from; with <see cref="TaskMonitorBackgroundMode.Custom"/> the text colors follow the luminance of <see cref="TaskMonitorBackgroundColor"/>.</summary>
    public TaskMonitorBackgroundMode TaskMonitorBackgroundMode { get; set; } = TaskMonitorBackgroundMode.Theme;

    /// <summary>Custom card color as <c>#RRGGBB</c>; kept while the mode is <see cref="TaskMonitorBackgroundMode.Theme"/> so switching back finds it again.</summary>
    public string TaskMonitorBackgroundColor { get; set; } = DefaultTaskMonitorBackgroundColor;

    /// <summary>What the task monitor shows as the latest activity of a subagent.</summary>
    public AgentActivitySource AgentActivitySource { get; set; } = AgentActivitySource.TextOrTool;

    /// <summary>Where the task monitor text color comes from.</summary>
    public TaskMonitorTextMode TaskMonitorTextMode { get; set; } = TaskMonitorTextMode.Auto;

    /// <summary>Custom text color as <c>#RRGGBB</c>; kept while the mode is <see cref="TaskMonitorTextMode.Auto"/> so switching back finds it again.</summary>
    public string TaskMonitorTextColor { get; set; } = DefaultTaskMonitorTextColor;

    /// <summary>
    /// Read-only migration of the old single <c>TaskMonitorOpacity</c> key (opacity of the whole window): when present it
    /// becomes <see cref="TaskMonitorBackgroundOpacity"/> in <see cref="AppConfig"/> and is cleared, so it is never written back.
    /// </summary>
    [JsonPropertyName("TaskMonitorOpacity")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? LegacyTaskMonitorOpacity { get; set; }

    /// <summary>Mouse clicks pass through the overlay to the window below (so it can no longer be dragged).</summary>
    public bool TaskMonitorClickThrough { get; set; }

    /// <summary>While the task monitor is on, hide its window as long as no Claude Code session is open; it comes back with the first session.</summary>
    public bool TaskMonitorAutoHide { get; set; }

    /// <summary>
    /// The task monitor height follows its content (at least <see cref="MinTaskMonitorHeight"/>, at most the monitor's work area)
    /// and cannot be resized vertically; <see cref="TaskMonitorHeight"/> is kept untouched and comes back when this is turned off.
    /// </summary>
    public bool TaskMonitorAutoHeight { get; set; }
}
