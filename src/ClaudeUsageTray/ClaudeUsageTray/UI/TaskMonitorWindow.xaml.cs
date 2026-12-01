using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClaudeUsageTray.Config.Enums;
using ClaudeUsageTray.UI.ViewModels;
using Microsoft.Win32;

namespace ClaudeUsageTray.UI;

/// <summary>
/// Small always-on-top window listing the background tasks of open Claude Code sessions. Not in the taskbar, never
/// takes focus when shown, dragged by its header. The running times tick once a second only while it is visible.
/// Closing (button, Alt+F4) does not close it: it asks the owner to turn the monitor off through
/// <see cref="TurnOffRequested"/>; the owner then calls <see cref="CloseForGood"/>.
/// </summary>
public partial class TaskMonitorWindow : Window
{
    private const double EdgeMargin = 12;

    private readonly TaskMonitorViewModel _viewModel;
    private readonly DispatcherTimer _ticker;
    private ThemeMode _theme;
    private bool _closingForGood;

    public TaskMonitorWindow(TaskMonitorViewModel viewModel, ThemeMode theme, double? left, double? top)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        ApplyTheme(theme);
        PlaceAt(left, top);

        _ticker = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => _viewModel.Tick(), Dispatcher);
        _ticker.Stop();
        IsVisibleChanged += OnIsVisibleChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    /// <summary>The user closed the window: the owner should turn the monitor off.</summary>
    public event EventHandler? TurnOffRequested;

    /// <summary>The user dropped the window somewhere else (DIP coordinates in <see cref="Window.Left"/>/<see cref="Window.Top"/>).</summary>
    public event EventHandler? Moved;

    public void ApplyTheme(ThemeMode mode)
    {
        _theme = mode;
        bool dark = mode == ThemeMode.Dark
            || (mode == ThemeMode.System && Wpf.Ui.Appearance.ApplicationThemeManager.GetSystemTheme() == Wpf.Ui.Appearance.SystemTheme.Dark);
        SetBrush("TmBackground", dark ? "#202020" : "#F3F3F3");
        SetBrush("TmBorder", dark ? "#3A3A3A" : "#D0D0D0");
        SetBrush("TmForeground", dark ? "#FFFFFF" : "#1B1B1B");
        SetBrush("TmSecondary", dark ? "#C5C5C5" : "#5F5F5F");
        SetBrush("TmHover", dark ? "#3A3A3A" : "#E0E0E0");
    }

    public void CloseForGood()
    {
        _closingForGood = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closingForGood)
            return;
        e.Cancel = true;
        // Deferred: the owner closes this window in response, which is not allowed from inside Closing.
        Dispatcher.BeginInvoke(() => TurnOffRequested?.Invoke(this, EventArgs.Empty));
    }

    protected override void OnClosed(EventArgs e)
    {
        _ticker.Stop();
        IsVisibleChanged -= OnIsVisibleChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        base.OnClosed(e);
    }

    /// <summary>Saved position when it still lies on a screen, otherwise the top-right corner of the work area.</summary>
    private void PlaceAt(double? left, double? top)
    {
        Rect screens = new(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (left is double x && top is double y && screens.Contains(new Point(x + 40, y + 10)))
        {
            Left = x;
            Top = y;
            return;
        }
        Rect work = SystemParameters.WorkArea;
        Left = work.Right - Width - EdgeMargin;
        Top = work.Top + EdgeMargin;
    }

    private void SetBrush(string key, string color)
    {
        SolidColorBrush brush = new((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        Resources[key] = brush;
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            _viewModel.Tick();
            _ticker.Start();
        }
        else
        {
            _ticker.Stop();
        }
    }

    /// <summary>Follows a Windows light/dark switch while the theme setting is "follow Windows".</summary>
    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General && _theme == ThemeMode.System)
            Dispatcher.BeginInvoke(() => ApplyTheme(_theme));
    }

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
            return;
        double left = Left, top = Top;
        DragMove();
        if (left != Left || top != Top)
            Moved?.Invoke(this, EventArgs.Empty);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => TurnOffRequested?.Invoke(this, EventArgs.Empty);
}
