using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using ClaudeUsageTray.Config;
using ClaudeUsageTray.Config.Enums;
using ClaudeUsageTray.Localization;
using ClaudeUsageTray.Mcp;
using ClaudeUsageTray.Mcp.Models;
using ClaudeUsageTray.Startup;
using ClaudeUsageTray.Tray;
using ClaudeUsageTray.Tray.Enums;
using ClaudeUsageTray.Usage;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;

namespace ClaudeUsageTray.UI;

/// <summary>
/// Settings window. Closing really closes it (the app builds a new one per opening, then unloads WPF-UI and trims),
/// so it unhooks everything it attached to long-lived objects in <see cref="OnClosed"/>.
/// </summary>
public partial class SettingsWindow : FluentWindow
{
    private readonly AppConfig _config;
    private readonly UsageTrayController _controller;
    private readonly AutoStartManager _autoStart;
    private readonly ClaudeCliRegistrar _registrar;
    private readonly McpHttpServer _mcpServer;
    private readonly ThemeController _theme;
    private bool _loading;
    private bool _closed;

    public SettingsWindow(AppConfig config, UsageTrayController controller, AutoStartManager autoStart, ClaudeCliRegistrar registrar,
        McpHttpServer mcpServer)
    {
        _config = config;
        _controller = controller;
        _autoStart = autoStart;
        _registrar = registrar;
        _mcpServer = mcpServer;
        _theme = new ThemeController(this);
        InitializeComponent();

        _loading = true;
        SessionPanel.Bind(config, UsageIconKind.Session, "SessionIconHeader");
        WeeklyPanel.Bind(config, UsageIconKind.Weekly, "WeeklyIconHeader");
        SessionPanel.Saved += OnPanelSaved;
        WeeklyPanel.Saved += OnPanelSaved;
        FablePanel.Bind(config, UsageIconKind.Fable, "FableIconHeader", "ShowFableIcon");
        FablePanel.Saved += OnPanelSaved;
        IntervalBox.Value = config.Current.RefreshSeconds;
        AutoStartToggle.IsChecked = _autoStart.IsEnabled;
        LanguageBox.ItemsSource = LocalizationManager.SupportedCultures;
        LanguageBox.SelectedItem = LocalizationManager.SupportedCultures.First(x => x.Name == LocalizationManager.Instance.Culture.Name);
        ThemeBox.SelectedItem = ThemeBox.Items.Cast<ComboBoxItem>().First(x => (string)x.Tag == config.Current.Theme.ToString());
        ShowIconOrder();
        OrderStrip.OrderChanged += OnOrderChanged;
        List<string> fonts = System.Windows.Media.Fonts.SystemFontFamilies.Select(x => x.Source)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        if (!fonts.Contains(config.Current.FontFamily, StringComparer.OrdinalIgnoreCase))
            fonts.Insert(0, config.Current.FontFamily);
        FontBox.ItemsSource = fonts;
        FontBox.SelectedItem = fonts.First(x => string.Equals(x, config.Current.FontFamily, StringComparison.OrdinalIgnoreCase));
        BoldToggle.IsChecked = config.Current.FontBold;
        CommandBox.Text = _registrar.RegisterCommand;
        McpPortBox.Value = config.Current.McpPort;
        TaskMonitorToggle.IsChecked = config.Current.TaskMonitorEnabled;
        TaskDiscoveryToggle.IsChecked = config.Current.TaskDiscoveryEnabled;
        ShowOverlaySettings(config.Current);
        ShowMcpToolSwitches(config.Current);
        ShowUsageEnabled(config.Current);
        _loading = false;

        _controller.Updated += OnUsageUpdated;
        LocalizationManager.Instance.CultureChanged += OnCultureChanged;
        _mcpServer.StateChanged += OnMcpServerStateChanged;
        _config.Changed += OnConfigChanged;
        UpdateStatus();
        UpdateBothHidden();
        UpdateMcpServerStatus();
        UpdateAutoStartHint();

        // System mode needs the window handle to watch Windows theme changes, so apply again once loaded.
        _theme.Apply(_config.Current.Theme);
        Loaded += (_, _) =>
        {
            _theme.Apply(_config.Current.Theme);
            _ = CheckMcpStatusAsync();
        };
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        // Here, not in OnClosed: unwatching needs the window handle, which is gone by then.
        if (!e.Cancel)
            _theme.Detach();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _controller.Updated -= OnUsageUpdated;
        LocalizationManager.Instance.CultureChanged -= OnCultureChanged;
        _mcpServer.StateChanged -= OnMcpServerStateChanged;
        _config.Changed -= OnConfigChanged;
        base.OnClosed(e);
    }

    private void OnUsageUpdated(object? sender, EventArgs e) => UpdateStatus();

    /// <summary>The task monitor can also be switched from the tray menu or the monitor window, or turned back off when installing its hooks failed.</summary>
    private void OnConfigChanged(object? sender, EventArgs e)
    {
        TaskMonitorToggle.IsChecked = _config.Current.TaskMonitorEnabled;
        TaskDiscoveryToggle.IsChecked = _config.Current.TaskDiscoveryEnabled;
        ShowOverlaySettings(_config.Current);
        ShowMcpToolSwitches(_config.Current);
        ShowUsageEnabled(_config.Current);
        ShowIconOrder();
    }

    /// <summary>Master usage switch; the rest of the usage panel is disabled while it is off.</summary>
    private void ShowUsageEnabled(Config.Models.ConfigData data)
    {
        UsageEnabledToggle.IsChecked = data.UsageEnabled;
        UsageContent.IsEnabled = data.UsageEnabled;
        UpdateBothHidden();
    }

    private void OnUsageEnabledClick(object sender, RoutedEventArgs e)
        => TrySave(c => c with { UsageEnabled = UsageEnabledToggle.IsChecked == true });

    private void ShowMcpToolSwitches(Config.Models.ConfigData data)
    {
        McpTasksToolBox.IsChecked = data.McpTasksToolEnabled;
        McpTrayIconsToolBox.IsChecked = data.McpTrayIconsToolEnabled;
        McpTaskMonitorToolBox.IsChecked = data.McpTaskMonitorToolEnabled;
    }

    private void OnMcpToolSwitchClick(object sender, RoutedEventArgs e)
        => TrySave(c => c with
        {
            McpTasksToolEnabled = McpTasksToolBox.IsChecked == true,
            McpTrayIconsToolEnabled = McpTrayIconsToolBox.IsChecked == true,
            McpTaskMonitorToolEnabled = McpTaskMonitorToolBox.IsChecked == true,
        });

    /// <summary>Also follows icon visibility (hidden icons are dimmed in the strip).</summary>
    private void ShowIconOrder()
    {
        Config.Models.ConfigData c = _config.Current;
        OrderStrip.SetItems(c.IconKindOrder, kind => kind switch
        {
            UsageIconKind.Session => c.Session.Visible,
            UsageIconKind.Fable => c.Fable.Visible,
            _ => c.Weekly.Visible,
        });
    }

    /// <summary>Shows the overlay options without writing them back (the controls raise their events while being set).</summary>
    private void ShowOverlaySettings(Config.Models.ConfigData data)
    {
        bool wasLoading = _loading;
        _loading = true;
        BackgroundOpacitySlider.Value = data.TaskMonitorBackgroundOpacity;
        BackgroundOpacityText.Text = data.TaskMonitorBackgroundOpacity.ToString("P0");
        TextOpacitySlider.Value = data.TaskMonitorTextOpacity;
        TextOpacityText.Text = data.TaskMonitorTextOpacity.ToString("P0");
        FontSizeSlider.Value = data.TaskMonitorFontSize;
        ActivitySourceBox.SelectedItem = ActivitySourceBox.Items.Cast<ComboBoxItem>().First(x => (string)x.Tag == data.AgentActivitySource.ToString());
        FontSizeText.Text = data.TaskMonitorFontSize.ToString(CultureInfo.InvariantCulture);
        ShowBackgroundColor(data);
        ShowTextColor(data);
        ClickThroughBox.IsChecked = data.TaskMonitorClickThrough;
        AutoHeightBox.IsChecked = data.TaskMonitorAutoHeight;
        AutoHideBox.IsChecked = data.TaskMonitorAutoHide;
        _loading = wasLoading;
    }

    private void OnCultureChanged(object? sender, EventArgs e)
    {
        UpdateStatus();
        UpdateMcpServerStatus();
    }

    private void OnMcpServerStateChanged(object? sender, EventArgs e)
    {
        UpdateMcpServerStatus();
        CommandBox.Text = _registrar.RegisterCommand;
    }

    private void UpdateMcpServerStatus()
    {
        LocalizationManager loc = LocalizationManager.Instance;
        if (_mcpServer.IsListening && _mcpServer.Port is int port)
            McpServerText.Text = loc.Format("McpServerListening", McpHttpServer.BuildUrl(port));
        else if (_mcpServer.LastError is { } error)
            McpServerText.Text = loc.Format("McpServerFailed", _mcpServer.Port?.ToString() ?? "", error.Message);
        else
            McpServerText.Text = loc["McpServerStopped"];
        McpServerText.Foreground = (System.Windows.Media.Brush)FindResource(_mcpServer.IsListening
            ? "TextFillColorPrimaryBrush"
            : "SystemFillColorCriticalBrush");
    }

    /// <summary>The HTTP server lives in the tray process, so without autostart Claude loses it after a reboot.</summary>
    private void UpdateAutoStartHint()
        => McpAutoStartText.Visibility = _autoStart.IsEnabled ? Visibility.Collapsed : Visibility.Visible;

    private void UpdateStatus()
    {
        LocalizationManager loc = LocalizationManager.Instance;
        RefreshButton.IsEnabled = !_controller.IsRefreshing;
        if (_controller.LastError is { } error)
        {
            StatusText.Text = "Error: " + error;
            return;
        }
        if (_controller.Latest is not { } latest)
        {
            StatusText.Text = loc["StatusLoading"];
            return;
        }
        string text = UsageFormatter.ToText(UsageFormatter.Summarize(latest.Data), latest.Data);
        StatusText.Text = text + "\n" + loc.Format("StatusUpdated", latest.FetchedAt.ToLocalTime().ToString("T", loc.Culture));
    }

    private void UpdateBothHidden()
        // Not while usage is off: the app icon is shown then.
        => BothHiddenText.Visibility = _config.Current.UsageEnabled && !_config.Current.Session.Visible && !_config.Current.Weekly.Visible && !_config.Current.Fable.Visible
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void OnPanelSaved(object? sender, Exception? error)
    {
        if (error is not null)
            ShowSaveError(error);
        UpdateBothHidden();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _controller.RefreshNow();

    // Shows the content panel named by the selected nav item's Tag. The selection lives only as long as this window.
    private void OnNavSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // XAML sets SelectedIndex inside InitializeComponent, before the panels exist.
        if (McpPanel is null)
            return;
        string? selected = (NavList.SelectedItem as System.Windows.Controls.ListBoxItem)?.Tag as string;
        if (selected is null)
        {
            NavList.SelectedIndex = 0;
            return;
        }
        foreach (ScrollViewer panel in new[] { TaskPanel, UsagePanel, GeneralPanel, McpPanel })
            panel.Visibility = panel.Name == selected ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnIntervalChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || IntervalBox.Value is not double seconds)
            return;
        TrySave(c => c with { RefreshSeconds = (int)Math.Round(seconds) });
        IntervalBox.Value = _config.Current.RefreshSeconds; // clamped to 30..86400
    }

    private void OnAutoStartClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _autoStart.SetEnabled(AutoStartToggle.IsChecked == true);
        }
        catch (Exception ex)
        {
            ShowSaveError(ex);
        }
        AutoStartToggle.IsChecked = _autoStart.IsEnabled;
        UpdateAutoStartHint();
    }

    private void OnMcpPortChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || McpPortBox.Value is not double value)
            return;
        int before = _config.Current.McpPort;
        TrySave(c => c with { McpPort = (int)Math.Round(value) });
        McpPortBox.Value = _config.Current.McpPort; // clamped to 1024..65535
        if (_config.Current.McpPort != before)
            McpPortChangedText.Visibility = Visibility.Visible;
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LanguageBox.SelectedItem is not CultureInfo culture || culture.Name == LocalizationManager.Instance.Culture.Name)
            return;
        LocalizationManager.Instance.Culture = culture;
        TrySave(c => c with { Language = culture.Name });
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ThemeBox.SelectedItem is not ComboBoxItem { Tag: string tag } || !Enum.TryParse(tag, out ThemeMode mode))
            return;
        _theme.Apply(mode);
        TrySave(c => c with { Theme = mode });
    }

    private void OnOrderChanged(object? sender, IReadOnlyList<UsageIconKind> order)
        => TrySave(c => c with { IconOrder = order.Select(x => x.ToString()).ToArray() });

    private void OnFontChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || FontBox.SelectedItem is not string family)
            return;
        TrySave(c => c with { FontFamily = family });
    }

    private void OnTaskMonitorClick(object sender, RoutedEventArgs e)
        => TrySave(c => c with { TaskMonitorEnabled = TaskMonitorToggle.IsChecked == true });

    private void OnTaskDiscoveryClick(object sender, RoutedEventArgs e)
        => TrySave(c => c with { TaskDiscoveryEnabled = TaskDiscoveryToggle.IsChecked == true });

    /// <summary>Live: the overlay follows the slider while it is dragged.</summary>
    private void OnBackgroundOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // XAML sets Minimum/Value inside InitializeComponent, which raises ValueChanged before BackgroundOpacityText exists.
        if (_loading || !IsInitialized)
            return;
        double value = Math.Round(e.NewValue, 2);
        BackgroundOpacityText.Text = value.ToString("P0");
        TrySave(c => c with { TaskMonitorBackgroundOpacity = value });
    }

    /// <summary>Live: the overlay text follows the slider while it is dragged.</summary>
    private void OnTextOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // Same guard as OnBackgroundOpacityChanged: raised during InitializeComponent before TextOpacityText exists.
        if (_loading || !IsInitialized)
            return;
        double value = Math.Round(e.NewValue, 2);
        TextOpacityText.Text = value.ToString("P0");
        TrySave(c => c with { TaskMonitorTextOpacity = value });
    }

    /// <summary>Live: the overlay text size follows the slider while it is dragged.</summary>
    private void OnFontSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // Same guard as OnBackgroundOpacityChanged: raised during InitializeComponent before FontSizeText exists.
        if (_loading || !IsInitialized)
            return;
        double value = Math.Round(e.NewValue);
        FontSizeText.Text = value.ToString(CultureInfo.InvariantCulture);
        TrySave(c => c with { TaskMonitorFontSize = value });
    }

    /// <summary>Shows the stored background color and mode: the strip only in Custom mode.</summary>
    private void ShowBackgroundColor(Config.Models.ConfigData data)
    {
        BackgroundModeBox.SelectedItem = BackgroundModeBox.Items.Cast<ComboBoxItem>().First(x => (string)x.Tag == data.TaskMonitorBackgroundMode.ToString());
        BackgroundColorStrip.Visibility = data.TaskMonitorBackgroundMode == TaskMonitorBackgroundMode.Custom ? Visibility.Visible : Visibility.Collapsed;
        BackgroundColorStrip.Color = data.TaskMonitorBackgroundColor;
    }

    private void ShowTextColor(Config.Models.ConfigData data)
    {
        TextModeBox.SelectedItem = TextModeBox.Items.Cast<ComboBoxItem>().First(x => (string)x.Tag == data.TaskMonitorTextMode.ToString());
        TextColorStrip.Visibility = data.TaskMonitorTextMode == TaskMonitorTextMode.Custom ? Visibility.Visible : Visibility.Collapsed;
        TextColorStrip.Color = data.TaskMonitorTextColor;
    }

    private void OnBackgroundModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !IsInitialized || BackgroundModeBox.SelectedItem is not ComboBoxItem { Tag: string tag }
            || !Enum.TryParse(tag, out TaskMonitorBackgroundMode mode) || mode == _config.Current.TaskMonitorBackgroundMode)
            return;
        TrySave(c => c with { TaskMonitorBackgroundMode = mode });
        ShowBackgroundColor(_config.Current);
    }

    private void OnActivitySourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !IsInitialized || ActivitySourceBox.SelectedItem is not ComboBoxItem { Tag: string tag }
            || !Enum.TryParse(tag, out AgentActivitySource source) || source == _config.Current.AgentActivitySource)
            return;
        TrySave(c => c with { AgentActivitySource = source });
    }

    private void OnTextModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !IsInitialized || TextModeBox.SelectedItem is not ComboBoxItem { Tag: string tag }
            || !Enum.TryParse(tag, out TaskMonitorTextMode mode) || mode == _config.Current.TaskMonitorTextMode)
            return;
        TrySave(c => c with { TaskMonitorTextMode = mode });
        ShowTextColor(_config.Current);
    }

    private void OnBackgroundColorCommitted(object? sender, EventArgs e)
    {
        if (_loading || !IsInitialized)
            return;
        string color = BackgroundColorStrip.Color;
        TrySave(c => c with { TaskMonitorBackgroundColor = color });
        ShowBackgroundColor(_config.Current);
    }

    private void OnTextColorCommitted(object? sender, EventArgs e)
    {
        if (_loading || !IsInitialized)
            return;
        string color = TextColorStrip.Color;
        TrySave(c => c with { TaskMonitorTextColor = color });
        ShowTextColor(_config.Current);
    }

    private void OnClickThroughClick(object sender, RoutedEventArgs e)
        => TrySave(c => c with { TaskMonitorClickThrough = ClickThroughBox.IsChecked == true });

    private void OnAutoHeightClick(object sender, RoutedEventArgs e)
        => TrySave(c => c with { TaskMonitorAutoHeight = AutoHeightBox.IsChecked == true });

    private void OnAutoHideClick(object sender, RoutedEventArgs e)
        => TrySave(c => c with { TaskMonitorAutoHide = AutoHideBox.IsChecked == true });

    private void OnBoldClick(object sender, RoutedEventArgs e) => TrySave(c => c with { FontBold = BoldToggle.IsChecked == true });

    private void TrySave(Func<Config.Models.ConfigData, Config.Models.ConfigData> change)
    {
        try
        {
            _config.Update(change);
        }
        catch (Exception ex)
        {
            ShowSaveError(ex);
        }
    }

    private void ShowSaveError(Exception ex)
        => MessageBox.Show(this, ex.Message, LocalizationManager.Instance["ErrorSaveConfig"], MessageBoxButton.OK, MessageBoxImage.Error);

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(CommandBox.Text);
            CopyButton.Content = LocalizationManager.Instance["Copied"];
        }
        catch (Exception ex)
        {
            ShowMcpOutput(ex.Message);
        }
    }

    private void OnRegisterClick(object sender, RoutedEventArgs e) => _ = RunCliAsync(_registrar.RegisterAsync, showOutput: true);

    private void OnUnregisterClick(object sender, RoutedEventArgs e) => _ = RunCliAsync(_registrar.UnregisterAsync, showOutput: true);

    private void OnStatusClick(object sender, RoutedEventArgs e) => _ = CheckMcpStatusAsync();

    private async Task CheckMcpStatusAsync()
    {
        CliResult? result = await RunCliAsync(_registrar.GetStatusAsync, showOutput: false);
        if (_closed || result is null)
            return;
        LocalizationManager loc = LocalizationManager.Instance;
        if (result.ExitCode != 0)
        {
            McpStatusText.Text = loc["McpStatusNotRegistered"];
            return;
        }
        string? scope = ClaudeCliRegistrar.ParseScope(result.Output);
        McpStatusText.Text = scope is null ? loc["McpStatusRegistered"] : loc.Format("McpStatusRegisteredScope", scope);
    }

    /// <summary>Runs one CLI action off the UI thread (the process API is awaited), buttons disabled meanwhile.</summary>
    private async Task<CliResult?> RunCliAsync(Func<Task<CliResult?>> action, bool showOutput)
    {
        LocalizationManager loc = LocalizationManager.Instance;
        SetMcpBusy(true);
        McpStatusText.Text = loc["McpRunning"];
        try
        {
            CliResult? result = await Task.Run(action);
            if (_closed)
                return result;
            if (result is null)
            {
                McpStatusText.Text = loc["McpClaudeNotFound"];
                return null;
            }
            McpStatusText.Text = "";
            if (showOutput)
            {
                ShowMcpOutput($"exit {result.ExitCode}\n{result.Output}");
                _ = CheckMcpStatusAsync();
            }
            return result;
        }
        catch (Exception ex)
        {
            if (!_closed)
            {
                McpStatusText.Text = "";
                ShowMcpOutput(ex.Message);
            }
            return null;
        }
        finally
        {
            if (!_closed)
                SetMcpBusy(false);
        }
    }

    private void SetMcpBusy(bool busy)
    {
        RegisterButton.IsEnabled = !busy;
        UnregisterButton.IsEnabled = !busy;
        StatusButton.IsEnabled = !busy;
    }

    private void ShowMcpOutput(string text)
    {
        McpOutputBox.Text = text;
        McpOutputBox.Visibility = Visibility.Visible;
    }
}
