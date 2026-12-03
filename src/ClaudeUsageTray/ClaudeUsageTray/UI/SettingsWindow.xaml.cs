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
    private bool _syncingPicker;
    private string? _pendingPickerColor;
    private readonly System.Windows.Threading.DispatcherTimer _pickerTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    /// <summary>Preset task monitor card colors (name for the tooltip is the hex itself).</summary>
    private static readonly string[] _colorPresets =
    {
        "#202020", "#0B0B0B", "#1B2A4A", "#1F3D2B", "#3B2A5A", "#5A1F24",
        "#FFFFFF", "#D9D9D9", "#FFF4B8", "#CFE8FF",
    };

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
        BuildColorSwatches();
        _pickerTimer.Tick += (_, _) => FlushPickerColor();
        ColorPickerControl.ColorChanged += OnPickerColorChanged;

        _loading = true;
        SessionPanel.Bind(config, UsageIconKind.Session, "SessionIconHeader");
        WeeklyPanel.Bind(config, UsageIconKind.Weekly, "WeeklyIconHeader");
        SessionPanel.Saved += OnPanelSaved;
        WeeklyPanel.Saved += OnPanelSaved;
        IntervalBox.Value = config.Current.RefreshSeconds;
        AutoStartToggle.IsChecked = _autoStart.IsEnabled;
        LanguageBox.ItemsSource = LocalizationManager.SupportedCultures;
        LanguageBox.SelectedItem = LocalizationManager.SupportedCultures.First(x => x.Name == LocalizationManager.Instance.Culture.Name);
        ThemeBox.SelectedItem = ThemeBox.Items.Cast<ComboBoxItem>().First(x => (string)x.Tag == config.Current.Theme.ToString());
        OrderBox.SelectedItem = OrderBox.Items.Cast<ComboBoxItem>().First(x => (string)x.Tag == config.Current.IconOrder.ToString());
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
        ShowOverlaySettings(config.Current);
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
        _pickerTimer.Stop();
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
        ShowOverlaySettings(_config.Current);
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
        ShowBackgroundColor(data);
        ClickThroughBox.IsChecked = data.TaskMonitorClickThrough;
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
        => BothHiddenText.Visibility = !_config.Current.Session.Visible && !_config.Current.Weekly.Visible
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

    private void OnOrderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || OrderBox.SelectedItem is not ComboBoxItem { Tag: string tag } || !Enum.TryParse(tag, out IconOrder order))
            return;
        TrySave(c => c with { IconOrder = order });
    }

    private void OnFontChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || FontBox.SelectedItem is not string family)
            return;
        TrySave(c => c with { FontFamily = family });
    }

    private void OnTaskMonitorClick(object sender, RoutedEventArgs e)
        => TrySave(c => c with { TaskMonitorEnabled = TaskMonitorToggle.IsChecked == true });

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

    private void BuildColorSwatches()
    {
        foreach (string hex in _colorPresets)
        {
            Button swatch = new()
            {
                Style = (Style)ColorSwatchPanel.FindResource("SwatchStyle"),
                Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex)),
                Tag = hex,
                ToolTip = hex,
            };
            swatch.Click += OnColorSwatchClick;
            ColorSwatchPanel.Children.Add(swatch);
        }
    }

    /// <summary>Marks the stored preset (accent border), shows the stored color in the box, and enables the color controls only in Custom mode.</summary>
    private void ShowBackgroundColor(Config.Models.ConfigData data)
    {
        string color = data.TaskMonitorBackgroundColor;
        foreach (Button swatch in ColorSwatchPanel.Children.OfType<Button>())
        {
            bool selected = string.Equals((string)swatch.Tag, color, StringComparison.OrdinalIgnoreCase);
            swatch.BorderThickness = new Thickness(selected ? 3 : 1);
            swatch.BorderBrush = selected
                ? (System.Windows.Media.Brush)FindResource("SystemAccentColorPrimaryBrush")
                : (System.Windows.Media.Brush)FindResource("ControlStrokeColorDefaultBrush");
        }
        bool custom = data.TaskMonitorBackgroundMode == TaskMonitorBackgroundMode.Custom;
        BackgroundModeBox.SelectedItem = BackgroundModeBox.Items.Cast<ComboBoxItem>().First(x => (string)x.Tag == data.TaskMonitorBackgroundMode.ToString());
        CustomColorPanel.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        // Saving any other setting re-runs this; do not wipe a color the user is still typing.
        if (!CustomColorBox.IsKeyboardFocusWithin)
            CustomColorBox.Text = color;
        if (UI.Helpers.TaskMonitorColors.TryParse(color, out byte r, out byte g, out byte b))
        {
            System.Windows.Media.Color value = System.Windows.Media.Color.FromRgb(r, g, b);
            PickerButton.Background = new System.Windows.Media.SolidColorBrush(value);
            // While the popup is open the picker is the source of the change; writing it back would fight the user's drag.
            if (!PickerPopup.IsOpen)
            {
                _syncingPicker = true;
                ColorPickerControl.SelectedColor = value;
                _syncingPicker = false;
            }
        }
    }

    /// <summary>Live preview while the picker is dragged: save after a short pause so the config file is not written on every mouse move.</summary>
    private void OnPickerColorChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPicker || _loading || !IsInitialized)
            return;
        System.Windows.Media.Color c = ColorPickerControl.SelectedColor;
        _pendingPickerColor = string.Create(CultureInfo.InvariantCulture, $"#{c.R:X2}{c.G:X2}{c.B:X2}");
        PickerButton.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(c.R, c.G, c.B));
        _pickerTimer.Stop();
        _pickerTimer.Start();
    }

    private void FlushPickerColor()
    {
        _pickerTimer.Stop();
        string? color = _pendingPickerColor;
        _pendingPickerColor = null;
        if (color is not null && color != _config.Current.TaskMonitorBackgroundColor)
            SaveBackgroundColor(color);
    }

    /// <summary>Closing the popup commits the last picked color at once.</summary>
    private void OnPickerPopupClosed(object? sender, EventArgs e) => FlushPickerColor();

    private void OnBackgroundModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !IsInitialized || BackgroundModeBox.SelectedItem is not ComboBoxItem { Tag: string tag }
            || !Enum.TryParse(tag, out TaskMonitorBackgroundMode mode) || mode == _config.Current.TaskMonitorBackgroundMode)
            return;
        TrySave(c => c with { TaskMonitorBackgroundMode = mode });
        ShowBackgroundColor(_config.Current);
    }

    private void OnColorSwatchClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string hex })
            SaveBackgroundColor(hex);
    }

    private void OnCustomColorKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
            ApplyCustomColor();
    }

    private void OnCustomColorLostFocus(object sender, RoutedEventArgs e) => ApplyCustomColor();

    /// <summary>Saves a valid #RRGGBB; anything else (including empty) saves nothing and the box goes back to the stored value.</summary>
    private void ApplyCustomColor()
    {
        if (_loading || !IsInitialized)
            return;
        string? color = UI.Helpers.TaskMonitorColors.Normalize(CustomColorBox.Text);
        if (color is null)
        {
            CustomColorBox.Text = _config.Current.TaskMonitorBackgroundColor;
            return;
        }
        if (color != _config.Current.TaskMonitorBackgroundColor)
            SaveBackgroundColor(color);
    }

    private void SaveBackgroundColor(string color)
    {
        if (_loading || !IsInitialized)
            return;
        TrySave(c => c with { TaskMonitorBackgroundColor = color });
        ShowBackgroundColor(_config.Current);
    }

    private void OnClickThroughClick(object sender, RoutedEventArgs e)
        => TrySave(c => c with { TaskMonitorClickThrough = ClickThroughBox.IsChecked == true });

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
