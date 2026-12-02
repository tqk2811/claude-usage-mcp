using ClaudeUsageTray.Config.Enums;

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
    public const double MinTaskMonitorOpacity = 0.3;
    public const double MaxTaskMonitorOpacity = 1.0;
    public const double DefaultTaskMonitorOpacity = 0.85;
    public const double MinTaskMonitorWidth = 220;
    public const double MinTaskMonitorHeight = 80;
    public const double DefaultTaskMonitorWidth = 340;
    public const double DefaultTaskMonitorHeight = 160;

    public ThemeMode Theme { get; set; } = ThemeMode.System;

    /// <summary>Culture name (<c>en</c>, <c>vi</c>); <c>null</c> = follow the Windows display language.</summary>
    public string? Language { get; set; }

    /// <summary>Not below 30s: the usage value is cached for 30s anyway.</summary>
    public int RefreshSeconds { get; set; } = 60;

    /// <summary>Applied by re-adding both icons; the user dragging an icon in the tray can override it.</summary>
    public IconOrder IconOrder { get; set; } = IconOrder.SessionFirst;

    /// <summary>GDI face name of the tray number; Segoe UI when not installed.</summary>
    public string FontFamily { get; set; } = DefaultFontFamily;

    public bool FontBold { get; set; } = true;

    public IconSettings Session { get; set; } = new();

    public IconSettings Weekly { get; set; } = IconSettings.CreateWeeklyDefault();

    /// <summary>Port of the MCP HTTP server (<c>http://127.0.0.1:&lt;port&gt;/mcp</c>) the tray runs.</summary>
    public int McpPort { get; set; } = DefaultMcpPort;

    /// <summary>Task monitor window shown and Claude Code hooks installed in <c>~/.claude/settings.json</c>.</summary>
    public bool TaskMonitorEnabled { get; set; }

    /// <summary>Last position of the task monitor window (DIP); <c>null</c> = top-right corner of the work area.</summary>
    public double? TaskMonitorLeft { get; set; }

    public double? TaskMonitorTop { get; set; }

    /// <summary>Size the user gave the task monitor window (DIP, at least the <c>MinTaskMonitor*</c> values); <c>null</c> = <see cref="DefaultTaskMonitorWidth"/> x <see cref="DefaultTaskMonitorHeight"/>.</summary>
    public double? TaskMonitorWidth { get; set; }

    public double? TaskMonitorHeight { get; set; }

    /// <summary>Opacity of the whole task monitor overlay, kept within [<see cref="MinTaskMonitorOpacity"/>, <see cref="MaxTaskMonitorOpacity"/>].</summary>
    public double TaskMonitorOpacity { get; set; } = DefaultTaskMonitorOpacity;

    /// <summary>Mouse clicks pass through the overlay to the window below (so it can no longer be dragged).</summary>
    public bool TaskMonitorClickThrough { get; set; }

    /// <summary>While the task monitor is on, hide its window as long as no Claude Code session is open; it comes back with the first session.</summary>
    public bool TaskMonitorAutoHide { get; set; }
}
