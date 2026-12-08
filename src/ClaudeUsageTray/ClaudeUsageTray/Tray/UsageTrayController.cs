using System.Globalization;
using System.Windows.Threading;
using ClaudeUsageTray.Config;
using ClaudeUsageTray.Config.Enums;
using ClaudeUsageTray.Config.Helpers;
using ClaudeUsageTray.Config.Models;
using ClaudeUsageTray.Diagnostics;
using ClaudeUsageTray.Localization;
using ClaudeUsageTray.Tray.Enums;
using ClaudeUsageTray.Usage;
using ClaudeUsageTray.Usage.Models;

namespace ClaudeUsageTray.Tray;

/// <summary>
/// Keeps the tray icons up to date: a <see cref="System.Threading.Timer"/> fetches usage on the thread pool every
/// <see cref="ConfigData.RefreshSeconds"/>, results are marshalled to the dispatcher (tray window thread) where the
/// icons are re-rendered. Owns the icon handles it creates; does not own the config/provider/host/renderer.
/// All members except <see cref="RefreshNow"/> must be called on the dispatcher thread.
/// Timer ticks are skipped while a refresh is still running; a forced refresh may overlap (it queues on the provider).
/// While <see cref="ConfigData.UsageEnabled"/> is off nothing is fetched (timer stopped, refresh is a no-op) and only the
/// app icon is shown, so the tray menu stays reachable; turning it back on refreshes at once.
/// </summary>
public sealed class UsageTrayController : IDisposable
{
    private readonly AppConfig _config;
    private readonly UsageProvider _usage;
    private readonly TrayIconHost _host;
    private readonly NumberIconRenderer _renderer;
    private readonly Dispatcher _dispatcher;
    private readonly FileLogger _log;
    /// <summary>
    /// Keyed by slot = <c>uID</c> (1 = rightmost position: Windows places a higher uID to the left of a lower one). Windows 11 remembers each icon's place per uID and ignores the
    /// add order, so the order setting moves the content between fixed slots instead of moving icons.
    /// </summary>
    private readonly Dictionary<uint, (IntPtr Icon, string Key)> _icons = [];
    private Timer? _timer;
    private int _periodSeconds;
    private bool _usageEnabled;
    private int _inFlight;
    private bool _disposed;

    public UsageTrayController(AppConfig config, UsageProvider usage, TrayIconHost host, NumberIconRenderer renderer, Dispatcher dispatcher,
        FileLogger log)
    {
        _config = config;
        _usage = usage;
        _host = host;
        _renderer = renderer;
        _dispatcher = dispatcher;
        _log = log;
    }

    /// <summary>Raised on the dispatcher thread after each refresh attempt.</summary>
    public event EventHandler? Updated;

    public UsageResult? Latest { get; private set; }

    /// <summary>Error of the last attempt when there was no value to fall back to.</summary>
    public string? LastError { get; private set; }

    /// <summary>True from the start of a refresh until every refresh that was started has finished.</summary>
    public bool IsRefreshing => Volatile.Read(ref _inFlight) > 0;

    public void Start()
    {
        _config.Changed += OnConfigChanged;
        LocalizationManager.Instance.CultureChanged += OnCultureChanged;
        _host.SystemMetricsChanged += OnSystemMetricsChanged;
        _periodSeconds = _config.Current.RefreshSeconds;
        _usageEnabled = _config.Current.UsageEnabled;
        Apply();
        _timer = _usageEnabled
            ? new Timer(_ => Refresh(force: false), null, TimeSpan.Zero, TimeSpan.FromSeconds(_periodSeconds))
            : new Timer(_ => Refresh(force: false), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Fetches bypassing the cache; no-op while usage is switched off. Any thread.</summary>
    public void RefreshNow() => Refresh(force: true);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _config.Changed -= OnConfigChanged;
        LocalizationManager.Instance.CultureChanged -= OnCultureChanged;
        _host.SystemMetricsChanged -= OnSystemMetricsChanged;
        _timer?.Dispose();
        foreach ((uint slot, (IntPtr icon, _)) in _icons)
        {
            _host.Hide(slot);
            NumberIconRenderer.DestroyIconHandle(icon);
        }
        _icons.Clear();
    }

    private void Refresh(bool force)
    {
        if (!_config.Current.UsageEnabled)
            return;
        // Count first: a timer tick that finds another refresh running gives its slot back and skips.
        if (Interlocked.Increment(ref _inFlight) > 1 && !force)
        {
            Interlocked.Decrement(ref _inFlight);
            return;
        }
        try
        {
            _dispatcher.BeginInvoke(() =>
            {
                if (!_disposed)
                    Updated?.Invoke(this, EventArgs.Empty);
            });
        }
        catch (Exception)
        {
            // Dispatcher already shut down.
        }
        _ = RefreshAsync(force);
    }

    private async Task RefreshAsync(bool force)
    {
        UsageResult? result = null;
        string? error = null;
        try
        {
            result = await _usage.GetAsync(force);
            if (result.Error is not null)
                _log.Warn($"Usage fetch failed, showing stale value: {result.Error}");
        }
        catch (Exception ex)
        {
            error = ex.Message;
            _log.Error("Usage fetch failed", ex);
        }
        Interlocked.Decrement(ref _inFlight);
        try
        {
            await _dispatcher.BeginInvoke(() =>
            {
                if (_disposed)
                    return;
                if (result is not null)
                    Latest = result;
                LastError = error;
                Apply();
                Updated?.Invoke(this, EventArgs.Empty);
            });
        }
        catch (Exception)
        {
            // Dispatcher shut down while the request was running.
        }
    }

    private void OnCultureChanged(object? sender, EventArgs e) => Apply();

    /// <summary>DPI, display or system setting changed: icons are re-rendered when their size/content differs.</summary>
    private void OnSystemMetricsChanged(object? sender, EventArgs e) => Apply();

    private void OnConfigChanged(object? sender, EventArgs e)
    {
        int period = _config.Current.RefreshSeconds;
        bool enabled = _config.Current.UsageEnabled;
        if (enabled != _usageEnabled)
        {
            _usageEnabled = enabled;
            _periodSeconds = period;
            // On: fetch at once, then every period. Off: no tick at all.
            if (enabled)
                _timer?.Change(TimeSpan.Zero, TimeSpan.FromSeconds(period));
            else
                _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        else if (enabled && period != _periodSeconds)
        {
            _periodSeconds = period;
            _timer?.Change(TimeSpan.FromSeconds(period), TimeSpan.FromSeconds(period));
        }
        Apply();
    }

    private void Apply()
    {
        if (_disposed)
            return;
        ConfigData config = _config.Current;
        if (!config.UsageEnabled)
        {
            ApplyAppIconOnly();
            return;
        }
        List<UsageWindow> windows = Latest is null ? [] : UsageFormatter.Summarize(Latest.Data);
        int size = NumberIconRenderer.SystemIconSize;
        UsageIconKind[] visible = config.IconKindOrder
            .Where(kind => SettingsOf(config, kind).Visible)
            .ToArray();
        for (int i = 0; i < visible.Length; i++)
        {
            uint slot = (uint)(visible.Length - i); // higher uID = further left
            UsageIconKind kind = visible[i];
            IconSettings settings = SettingsOf(config, kind);
            (string text, uint color, string tip) = Describe(kind, settings, windows);
            uint background = ColorHexHelper.Parse(settings.BackgroundColor, 0);
            string key = string.Join('|', text, color, background, size, tip, config.FontFamily, config.FontBold);
            if (_icons.TryGetValue(slot, out var current) && current.Key == key)
                continue;

            IntPtr icon = _renderer.Render(text, color, background, size, config.FontFamily, config.FontBold);
            _host.Show(slot, icon, tip);
            _icons[slot] = (icon, key);
            NumberIconRenderer.DestroyIconHandle(current.Icon);
        }
        foreach (uint slot in _icons.Keys.Where(slot => slot > visible.Length).ToList())
            RemoveSlot(slot);
    }

    /// <summary>Usage off: slot 1 holds the app icon (same menu/double-click as the usage icons), every other slot is removed.</summary>
    private void ApplyAppIconOnly()
    {
        const uint slot = 1;
        int size = NumberIconRenderer.SystemIconSize;
        string key = "app|" + size;
        foreach (uint other in _icons.Keys.Where(x => x != slot).ToList())
            RemoveSlot(other);
        if (_icons.TryGetValue(slot, out var current) && current.Key == key)
            return;
        IntPtr icon = NumberIconRenderer.LoadAppIcon(size);
        _host.Show(slot, icon, App.DisplayName);
        _icons[slot] = (icon, key);
        NumberIconRenderer.DestroyIconHandle(current.Icon);
    }

    private void RemoveSlot(uint slot)
    {
        if (!_icons.Remove(slot, out var current))
            return;
        _host.Hide(slot);
        NumberIconRenderer.DestroyIconHandle(current.Icon);
    }

    private static IconSettings SettingsOf(ConfigData config, UsageIconKind kind) => kind switch
    {
        UsageIconKind.Session => config.Session,
        UsageIconKind.Fable => config.Fable,
        _ => config.Weekly,
    };

    private (string Text, uint Color, string Tip) Describe(UsageIconKind kind, IconSettings settings, List<UsageWindow> windows)
    {
        LocalizationManager loc = LocalizationManager.Instance;
        IconSettings defaults = new();
        uint low = ColorHexHelper.Parse(settings.LowColor, ColorHexHelper.Parse(defaults.LowColor, 0));
        uint mid = ColorHexHelper.Parse(settings.MidColor, ColorHexHelper.Parse(defaults.MidColor, 0));
        uint high = ColorHexHelper.Parse(settings.HighColor, ColorHexHelper.Parse(defaults.HighColor, 0));
        string label = loc[kind switch
        {
            UsageIconKind.Session => "LabelSession",
            UsageIconKind.Fable => "LabelFable",
            _ => "LabelWeekly",
        }];

        if (LastError is not null)
            return ("!", high, loc.Format("TipError", label, LastError));

        string apiKey = kind switch
        {
            UsageIconKind.Session => UsageFormatter.SessionKey,
            UsageIconKind.Fable => UsageFormatter.FableWeeklyKey,
            _ => UsageFormatter.WeeklyKey,
        };
        UsageWindow? window = windows.FirstOrDefault(x => x.Key == apiKey);
        if (window is null)
            return ("?", mid, loc.Format("TipNoData", label));

        double percent = window.UtilizationPercent;
        uint color = percent < settings.LowThreshold ? low : percent < settings.HighThreshold ? mid : high;
        string number = Math.Clamp((int)Math.Round(percent, MidpointRounding.AwayFromZero), 0, 999).ToString(CultureInfo.InvariantCulture);
        string percentText = UsageFormatter.FormatPercent(Math.Round(percent, 1));
        string tip = window.ResetsAt is { } resetsAt
            ? loc.Format("TipUsage", label, percentText, FormatReset(resetsAt, loc.Culture),
                UsageFormatter.FormatRemaining(resetsAt - DateTimeOffset.Now))
            : loc.Format("TipUsageNoReset", label, percentText);
        if (Latest!.IsStale)
        {
            tip += " " + loc["TipStale"];
            // Dim to half opacity so a number that could not be refreshed is visibly different.
            color = (color & 0x00FFFFFF) | ((color >> 24) / 2 << 24);
        }
        return (number, color, tip);
    }

    /// <summary>Time only for today, otherwise weekday + time: short enough for the 127-char tooltip.</summary>
    private static string FormatReset(DateTimeOffset at, CultureInfo culture)
    {
        DateTime local = at.ToLocalTime().DateTime;
        return local.Date == DateTime.Today
            ? local.ToString("t", culture)
            : local.ToString("ddd ", culture) + local.ToString("t", culture);
    }
}
