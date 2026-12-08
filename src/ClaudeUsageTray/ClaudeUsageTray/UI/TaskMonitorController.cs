using System.Windows;
using System.Windows.Threading;
using ClaudeUsageTray.Config;
using ClaudeUsageTray.Config.Enums;
using ClaudeUsageTray.Config.Models;
using ClaudeUsageTray.Diagnostics;
using ClaudeUsageTray.Hooks;
using ClaudeUsageTray.Localization;
using ClaudeUsageTray.Mcp;
using ClaudeUsageTray.Tasks;
using ClaudeUsageTray.Tasks.Models;
using ClaudeUsageTray.UI.ViewModels;

namespace ClaudeUsageTray.UI;

/// <summary>
/// Turns the task monitor on and off from <see cref="ConfigData.TaskMonitorEnabled"/>: on installs the Claude Code
/// hooks (pointing at the current MCP port), starts the transcript watcher and shows the window; off does the reverse.
/// A port change while on re-points the hooks. Exiting the app leaves the hooks in place (a hook at a dead port is
/// harmless to Claude Code). Lives on the dispatcher thread except <see cref="OnHookBody"/>.
/// Owns the window; the registry, watcher and installer are shared, not owned.
/// </summary>
public sealed class TaskMonitorController : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    /// <summary>Delay of the transcript pass after a session is discovered; a burst of discoveries shares one pass.</summary>
    private static readonly TimeSpan DiscoveryPollDelay = TimeSpan.FromMilliseconds(300);

    private readonly AppConfig _config;
    private readonly TaskRegistry _registry;
    private readonly HookEventParser _parser;
    private readonly TranscriptWatcher _watcher;
    private readonly SessionDiscoveryWatcher _discovery;
    private readonly ClaudeHookInstaller _installer;
    private readonly TimeProvider _time;
    private readonly Dispatcher _dispatcher;
    private readonly FileLogger _log;
    private TaskMonitorWindow? _window;
    private TaskMonitorViewModel? _viewModel;
    /// <summary>URL the hooks were installed with in this run; <c>null</c> = not installed by this run.</summary>
    private string? _hookUrl;
    /// <summary>Why the last hook install failed; <c>null</c> = none. Shown in the window until a later install works.</summary>
    private string? _hookError;
    private volatile bool _active;

    public TaskMonitorController(AppConfig config, TaskRegistry registry, HookEventParser parser, TranscriptWatcher watcher,
        SessionDiscoveryWatcher discovery, ClaudeHookInstaller installer, TimeProvider time, Dispatcher dispatcher, FileLogger log)
    {
        _config = config;
        _registry = registry;
        _parser = parser;
        _watcher = watcher;
        _discovery = discovery;
        _installer = installer;
        _time = time;
        _dispatcher = dispatcher;
        _log = log;
    }

    public bool IsEnabled => _config.Current.TaskMonitorEnabled;

    public void Start()
    {
        _config.Changed += OnConfigChanged;
        _registry.Changed += OnRegistryChanged;
        _discovery.SessionDiscovered += OnSessionDiscovered;
        LocalizationManager.Instance.CultureChanged += OnCultureChanged;
        if (!_config.Current.TaskMonitorEnabled)
            RemoveStaleHooks();
        Apply();
    }

    public void Dispose()
    {
        _config.Changed -= OnConfigChanged;
        _registry.Changed -= OnRegistryChanged;
        _discovery.SessionDiscovered -= OnSessionDiscovered;
        LocalizationManager.Instance.CultureChanged -= OnCultureChanged;
        _discovery.Stop();
        _watcher.Stop();
        _window?.CloseForGood();
        _window = null;
    }

    /// <summary>Hook body from the HTTP server (thread-pool thread). Ignored while the monitor is off.</summary>
    public void OnHookBody(byte[] body)
    {
        if (!_active)
            return;
        HookEvent? e = _parser.Parse(body);
        if (e is not null)
            _registry.Apply(e);
    }

    public void SetEnabled(bool enabled)
    {
        try
        {
            _config.Update(c => c with { TaskMonitorEnabled = enabled });
        }
        catch (Exception ex)
        {
            _log.Error("Could not save the task monitor setting", ex);
            MessageBox.Show(ex.Message, LocalizationManager.Instance["ErrorSaveConfig"], MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public void Toggle() => SetEnabled(!IsEnabled);

    /// <summary>The setting is off but hooks from an earlier run (or a crash) are still in the file: take them out.</summary>
    private void RemoveStaleHooks()
    {
        try
        {
            _installer.Uninstall(); // writes nothing when the file has no hooks of the tray
        }
        catch (Exception ex)
        {
            _log.Error("Could not remove the Claude Code hooks left from an earlier run", ex);
        }
    }

    private void OnConfigChanged(object? sender, EventArgs e) => Apply();

    private void Apply()
    {
        ConfigData config = _config.Current;
        if (config.TaskMonitorEnabled)
        {
            string url = McpHttpServer.BuildHooksUrl(config.McpPort);
            if (_hookUrl != url)
            {
                try
                {
                    _installer.Install(url);
                    _hookUrl = url;
                    _hookError = null;
                }
                catch (Exception ex)
                {
                    _log.Error("Could not install the Claude Code hooks", ex);
                    // Forget the old URL so the next Apply tries again instead of assuming the old hooks are right.
                    _hookUrl = null;
                    _hookError = ex.Message;
                    ShowSettingsError(ex);
                    if (!_active)
                    {
                        // Deferred: this runs inside AppConfig.Changed.
                        _dispatcher.BeginInvoke(() => SetEnabled(false));
                        return;
                    }
                }
            }
            if (!_active)
            {
                _active = true;
                _watcher.Start(PollInterval);
                ShowWindow(config);
            }
            else
            {
                _window?.ApplyTheme(config.Theme);
                _window?.ApplyOverlay(config.TaskMonitorBackgroundOpacity, config.TaskMonitorTextOpacity, config.TaskMonitorClickThrough, config.TaskMonitorBackgroundMode == TaskMonitorBackgroundMode.Custom ? config.TaskMonitorBackgroundColor : null,
                config.TaskMonitorTextMode == TaskMonitorTextMode.Custom ? config.TaskMonitorTextColor : null);
                _window?.ApplyAutoHeight(config.TaskMonitorAutoHeight);
                _window?.ApplyFontSize(config.TaskMonitorFontSize);
                if (_viewModel is not null)
                    _viewModel.ActivitySource = config.AgentActivitySource;
                UpdateVisibility();
            }
            ApplyDiscovery(config.TaskDiscoveryEnabled);
            ShowHookError();
            return;
        }

        if (!_active && _hookUrl is null)
            return;
        _active = false;
        _discovery.Stop();
        _watcher.Stop();
        _registry.Clear();
        CloseWindow();
        try
        {
            _installer.Uninstall();
        }
        catch (Exception ex)
        {
            _log.Error("Could not remove the Claude Code hooks", ex);
            ShowSettingsError(ex);
        }
        _hookUrl = null;
        _hookError = null;
    }

    /// <summary>The discovery watcher runs only while the monitor is on and <see cref="ConfigData.TaskDiscoveryEnabled"/>.</summary>
    private void ApplyDiscovery(bool enabled)
    {
        if (enabled && _active)
            _discovery.Start();
        else
            _discovery.Stop();
    }

    /// <summary>Thread-pool thread: read the new session's transcript soon instead of at the next 2 s tick.</summary>
    private void OnSessionDiscovered(object? sender, EventArgs e) => _watcher.PollSoon(DiscoveryPollDelay);

    private void ShowHookError()
    {
        if (_viewModel is not null)
            _viewModel.ErrorText = _hookError is null ? null : LocalizationManager.Instance.Format("TaskMonitorHooksFailed", _hookError);
    }

    private void ShowWindow(ConfigData config)
    {
        _viewModel = new TaskMonitorViewModel(_registry, _time, config.AgentActivitySource);
        _window = new TaskMonitorWindow(_viewModel, config.Theme, config.TaskMonitorLeft, config.TaskMonitorTop,
            config.TaskMonitorWidth, config.TaskMonitorHeight, config.TaskMonitorBackgroundOpacity, config.TaskMonitorTextOpacity, config.TaskMonitorClickThrough, config.TaskMonitorBackgroundMode == TaskMonitorBackgroundMode.Custom ? config.TaskMonitorBackgroundColor : null,
                config.TaskMonitorTextMode == TaskMonitorTextMode.Custom ? config.TaskMonitorTextColor : null, config.TaskMonitorAutoHeight);
        _window.ApplyFontSize(config.TaskMonitorFontSize);
        _window.Moved += OnWindowMoved;
        _window.Resized += OnWindowMoved;
        UpdateVisibility();
    }

    /// <summary>Whether the window is on screen: always, unless auto-hide is on and no session is open.</summary>
    public static bool ShouldShow(bool autoHide, int sessionCount) => !autoHide || sessionCount > 0;

    /// <summary>
    /// Shows or hides the window per <see cref="ShouldShow"/>. A plain <c>Hide</c>/<c>Show</c> (the window keeps its
    /// position, <c>ShowActivated=False</c> keeps the focus where it is); it is not a close, so nothing is saved.
    /// </summary>
    private void UpdateVisibility()
    {
        if (_window is not { } window)
            return;
        bool show = ShouldShow(_config.Current.TaskMonitorAutoHide, _registry.GetSnapshot().Count);
        if (show)
        {
            if (!window.IsVisible)
                window.Show();
            // Hide/Show and other topmost windows can push it down the topmost band: put it back on each update.
            window.KeepOnTop();
        }
        else if (!show && window.IsVisible)
            window.Hide();
    }

    private void CloseWindow()
    {
        if (_window is null)
            return;
        _window.Moved -= OnWindowMoved;
        _window.Resized -= OnWindowMoved;
        _window.CloseForGood();
        _window = null;
        _viewModel = null;
    }

    /// <summary>Saves the position and size after a drag or a resize.</summary>
    private void OnWindowMoved(object? sender, EventArgs e)
    {
        if (_window is not { } window)
            return;
        double left = window.Left, top = window.Top, width = window.UserWidth, height = window.UserHeight;
        try
        {
            _config.Update(c => c with { TaskMonitorLeft = left, TaskMonitorTop = top, TaskMonitorWidth = width, TaskMonitorHeight = height });
        }
        catch (Exception ex)
        {
            _log.Error("Could not save the task monitor position and size", ex);
        }
    }

    /// <summary>Registry changes come from HTTP and timer threads.</summary>
    private void OnRegistryChanged(object? sender, EventArgs e)
        => _dispatcher.BeginInvoke(() =>
        {
            _viewModel?.Reload();
            UpdateVisibility();
        }, DispatcherPriority.Background);

    /// <summary>Kind labels are baked into the rows.</summary>
    private void OnCultureChanged(object? sender, EventArgs e)
    {
        _viewModel?.Reload();
        ShowHookError();
    }

    private void ShowSettingsError(Exception ex)
        => MessageBox.Show(LocalizationManager.Instance.Format("TaskMonitorSettingsFailed", _installer.SettingsPath, ex.Message),
            App.DisplayName, MessageBoxButton.OK, MessageBoxImage.Warning);
}
