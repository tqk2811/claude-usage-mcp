using System.Text.Json;
using ClaudeUsageTray.Config.Enums;
using ClaudeUsageTray.Config.Models;
using ClaudeUsageTray.Helpers;
using ClaudeUsageTray.Tray.Enums;

namespace ClaudeUsageTray.Config;

/// <summary>
/// Settings in <c>%APPDATA%\ClaudeUsageTray\config.json</c>. Holds one immutable <see cref="ConfigData"/> snapshot,
/// replaced atomically by <see cref="Update"/> (saved, then <see cref="Changed"/> raised on the caller's thread),
/// so the timer thread can read <see cref="Current"/> without locks.
/// A file that cannot be parsed is renamed to <c>config.json.corrupt-yyyyMMddHHmmss</c> by <see cref="Load"/> so the
/// next save does not overwrite what the user may want to repair.
/// </summary>
public sealed class AppConfig
{
    private readonly string _filePath;
    private readonly object _saveLock = new();
    private volatile ConfigData _current = new();

    public AppConfig(string filePath)
    {
        _filePath = filePath;
    }

    public static string DefaultFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClaudeUsageTray", "config.json");

    /// <summary>
    /// Raised on the thread that called <see cref="Update"/>, after the save. Subscribers touch UI and tray state, so
    /// <see cref="Update"/> must be called on the dispatcher thread.
    /// </summary>
    public event EventHandler? Changed;

    public string FilePath => _filePath;

    public ConfigData Current => _current;

    /// <exception cref="InvalidDataException">The file is not valid JSON; it was renamed (path in the message) and defaults are used.</exception>
    public void Load()
    {
        ConfigData data = new();
        if (File.Exists(_filePath))
        {
            try
            {
                data = JsonSerializer.Deserialize(File.ReadAllText(_filePath), ConfigJsonContext.Default.ConfigData) ?? new ConfigData();
            }
            catch (JsonException ex)
            {
                _current = Normalize(new ConfigData());
                string backup = $"{_filePath}.corrupt-{DateTime.Now:yyyyMMddHHmmss}";
                try
                {
                    File.Move(_filePath, backup, overwrite: true);
                }
                catch (Exception moveError)
                {
                    throw new InvalidDataException($"{ex.Message} (could not keep a copy of the broken file: {moveError.Message})", ex);
                }
                throw new InvalidDataException($"{ex.Message} (the broken file was kept as {backup})", ex);
            }
        }
        _current = Normalize(data);
    }

    /// <summary>Applies <paramref name="change"/> to the current settings, saves and raises <see cref="Changed"/>.</summary>
    public void Update(Func<ConfigData, ConfigData> change)
    {
        lock (_saveLock)
        {
            ConfigData next = Normalize(change(_current));
            // Records compare arrays by reference; an unchanged order must not count as a change.
            if (next.IconOrder.SequenceEqual(_current.IconOrder))
                next = next with { IconOrder = _current.IconOrder };
            if (next == _current)
                return;
            _current = next;
            Save(next);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Save(ConfigData data)
        => AtomicFileWriter.Write(_filePath, JsonSerializer.Serialize(data, ConfigJsonContext.Default.ConfigData));

    private static ConfigData Normalize(ConfigData data) => data with
    {
        Theme = Enum.IsDefined(data.Theme) ? data.Theme : ThemeMode.System,
        IconOrder = NormalizeIconOrder(data.IconOrder),
        FontFamily = string.IsNullOrWhiteSpace(data.FontFamily) ? ConfigData.DefaultFontFamily : data.FontFamily.Trim(),
        RefreshSeconds = Math.Clamp(data.RefreshSeconds, ConfigData.MinRefreshSeconds, ConfigData.MaxRefreshSeconds),
        McpPort = Math.Clamp(data.McpPort, ConfigData.MinMcpPort, ConfigData.MaxMcpPort),
        Session = Normalize(data.Session ?? new IconSettings()),
        Weekly = Normalize(data.Weekly ?? IconSettings.CreateWeeklyDefault()),
        Fable = Normalize(data.Fable ?? IconSettings.CreateFableDefault()),
        TaskMonitorLeft = double.IsFinite(data.TaskMonitorLeft ?? 0) ? data.TaskMonitorLeft : null,
        TaskMonitorTop = double.IsFinite(data.TaskMonitorTop ?? 0) ? data.TaskMonitorTop : null,
        TaskMonitorWidth = data.TaskMonitorWidth is double w && double.IsFinite(w) ? Math.Max(w, ConfigData.MinTaskMonitorWidth) : null,
        TaskMonitorHeight = data.TaskMonitorHeight is double h && double.IsFinite(h) ? Math.Max(h, ConfigData.MinTaskMonitorHeight) : null,
        TaskMonitorBackgroundOpacity = ClampOrDefault(data.LegacyTaskMonitorOpacity ?? data.TaskMonitorBackgroundOpacity,
            ConfigData.MinTaskMonitorBackgroundOpacity, ConfigData.MaxTaskMonitorBackgroundOpacity, ConfigData.DefaultTaskMonitorBackgroundOpacity),
        TaskMonitorTextOpacity = ClampOrDefault(data.TaskMonitorTextOpacity,
            ConfigData.MinTaskMonitorTextOpacity, ConfigData.MaxTaskMonitorTextOpacity, ConfigData.DefaultTaskMonitorTextOpacity),
        TaskMonitorFontSize = ClampOrDefault(data.TaskMonitorFontSize,
            ConfigData.MinTaskMonitorFontSize, ConfigData.MaxTaskMonitorFontSize, ConfigData.DefaultTaskMonitorFontSize),
        TaskMonitorBackgroundMode = Enum.IsDefined(data.TaskMonitorBackgroundMode) ? data.TaskMonitorBackgroundMode : TaskMonitorBackgroundMode.Theme,
        TaskMonitorBackgroundColor = ClaudeUsageTray.UI.Helpers.TaskMonitorColors.Normalize(data.TaskMonitorBackgroundColor) ?? ConfigData.DefaultTaskMonitorBackgroundColor,
        TaskMonitorTextMode = Enum.IsDefined(data.TaskMonitorTextMode) ? data.TaskMonitorTextMode : TaskMonitorTextMode.Auto,
        TaskMonitorTextColor = ClaudeUsageTray.UI.Helpers.TaskMonitorColors.Normalize(data.TaskMonitorTextColor) ?? ConfigData.DefaultTaskMonitorTextColor,
        AgentActivitySource = Enum.IsDefined(data.AgentActivitySource) ? data.AgentActivitySource : AgentActivitySource.TextOrTool,
        LegacyTaskMonitorOpacity = null,
    };

    /// <summary>
    /// Every <see cref="UsageIconKind"/> exactly once: known names in the given order (case-insensitive, duplicates
    /// dropped), then the missing ones in <see cref="ConfigData.DefaultIconOrder"/>. The pre-list config stored a single
    /// <c>"SessionFirst"</c>/<c>"WeeklyFirst"</c> string under the same key; it is read as a one-item array (see
    /// <see cref="IconOrderJsonConverter"/>), so <c>WeeklyFirst</c> becomes Weekly, Session, Fable.
    /// </summary>
    public static string[] NormalizeIconOrder(IEnumerable<string>? names)
    {
        List<UsageIconKind> order = [];
        foreach (string? name in names ?? [])
        {
            UsageIconKind[] kinds = name switch
            {
                "WeeklyFirst" => [UsageIconKind.Weekly, UsageIconKind.Session],
                "SessionFirst" => [UsageIconKind.Session, UsageIconKind.Weekly],
                _ => Enum.TryParse(name, true, out UsageIconKind kind) && Enum.IsDefined(kind)
                    && !int.TryParse(name, out _) ? [kind] : [],
            };
            order.AddRange(kinds.Where(k => !order.Contains(k)));
        }
        order.AddRange(ConfigData.DefaultIconOrder.Where(k => !order.Contains(k)));
        return order.Select(x => x.ToString()).ToArray();
    }

    private static double ClampOrDefault(double value, double min, double max, double fallback)
        => double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    private static IconSettings Normalize(IconSettings icon)
    {
        IconSettings defaults = new();
        int low = Math.Clamp(icon.LowThreshold, 0, 100);
        return icon with
        {
            LowThreshold = low,
            HighThreshold = Math.Clamp(icon.HighThreshold, low, 100),
            LowColor = icon.LowColor ?? defaults.LowColor,
            MidColor = icon.MidColor ?? defaults.MidColor,
            HighColor = icon.HighColor ?? defaults.HighColor,
            BackgroundColor = icon.BackgroundColor ?? defaults.BackgroundColor,
        };
    }
}
