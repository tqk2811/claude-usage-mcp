using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ClaudeUsageTray.Config.Enums;
using ClaudeUsageTray.Config.Models;
using ClaudeUsageTray.UI.ViewModels;
using Microsoft.Win32;

namespace ClaudeUsageTray.UI;

/// <summary>
/// Overlay listing the background tasks of open Claude Code sessions: no title bar and no close button, always on
/// top, not in the taskbar or Alt+Tab, never takes focus when shown, semi-transparent (<see cref="ApplyOverlay"/>),
/// dragged from any point, resized by its border (fixed size, content scrolls), optionally click-through. It cannot be closed by the user (Alt+F4 is ignored); the owner
/// ends it with <see cref="CloseForGood"/>. The running times tick once a second only while it is visible.
/// </summary>
public partial class TaskMonitorWindow : Window
{
    private const double EdgeMargin = 12;
    /// <summary>Width of the resize border (same as <c>WindowChrome.ResizeBorderThickness</c> in the XAML); a press there is a resize, never a drag.</summary>
    private const double ResizeBorder = 6;
    private static readonly TimeSpan ResizeSaveDelay = TimeSpan.FromMilliseconds(300);
    /// <summary>Part of the window that must stay inside the screens when a saved position is restored.</summary>
    private const double MinVisible = 60;

    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x20;
    private const int WsExToolWindow = 0x80;
    private const int WsExLayered = 0x80000;

    private readonly TaskMonitorViewModel _viewModel;
    private readonly DispatcherTimer _ticker;
    private readonly DispatcherTimer _resizeDebounce;
    private Size _reportedSize;
    private ThemeMode _theme;
    private bool _clickThrough;
    private bool _closingForGood;

    public TaskMonitorWindow(TaskMonitorViewModel viewModel, ThemeMode theme, double? left, double? top, double? width, double? height,
        double opacity, bool clickThrough)
    {
        _viewModel = viewModel;
        InitializeComponent();
        ApplySize(width, height);
        DataContext = viewModel;
        ApplyTheme(theme);
        ApplyOverlay(opacity, clickThrough);
        PlaceAt(left, top);

        _ticker = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => _viewModel.Tick(), Dispatcher);
        _ticker.Stop();
        _resizeDebounce = new DispatcherTimer(ResizeSaveDelay, DispatcherPriority.Background, OnResizeSettled, Dispatcher);
        _resizeDebounce.Stop();
        SizeChanged += OnSizeChanged;
        IsVisibleChanged += OnIsVisibleChanged;
        Loaded += OnLoaded;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemEvents.SessionEnding += OnSessionEnding;
    }

    /// <summary>The user dropped the window somewhere else (DIP coordinates in <see cref="Window.Left"/>/<see cref="Window.Top"/>).</summary>
    public event EventHandler? Moved;

    /// <summary>The user finished resizing (debounced); read <see cref="Window.Left"/>, <see cref="Window.Top"/>, <see cref="FrameworkElement.Width"/>, <see cref="FrameworkElement.Height"/>.</summary>
    public event EventHandler? Resized;

    public void ApplyTheme(ThemeMode mode)
    {
        _theme = mode;
        bool dark = mode == ThemeMode.Dark
            || (mode == ThemeMode.System && Wpf.Ui.Appearance.ApplicationThemeManager.GetSystemTheme() == Wpf.Ui.Appearance.SystemTheme.Dark);
        SetBrush("TmBackground", dark ? "#202020" : "#F3F3F3");
        SetBrush("TmBorder", dark ? "#3A3A3A" : "#D0D0D0");
        SetBrush("TmForeground", dark ? "#FFFFFF" : "#1B1B1B");
        SetBrush("TmSecondary", dark ? "#C5C5C5" : "#5F5F5F");
    }

    /// <summary>Sets the opacity of the whole window and whether mouse clicks pass through it.</summary>
    public void ApplyOverlay(double opacity, bool clickThrough)
    {
        Opacity = Math.Clamp(opacity, ConfigData.MinTaskMonitorOpacity, ConfigData.MaxTaskMonitorOpacity);
        _clickThrough = clickThrough;
        ApplyExtendedStyle();
    }

    public void CloseForGood()
    {
        _closingForGood = true;
        Close();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyExtendedStyle();
    }

    /// <summary>Alt+F4 and the like do nothing; only <see cref="CloseForGood"/> (monitor off or app exit) closes it.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!_closingForGood)
            e.Cancel = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        _ticker.Stop();
        _resizeDebounce.Stop();
        SizeChanged -= OnSizeChanged;
        IsVisibleChanged -= OnIsVisibleChanged;
        Loaded -= OnLoaded;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.SessionEnding -= OnSessionEnding;
        base.OnClosed(e);
    }

    /// <summary>Hides the window from Alt+Tab (tool window) and makes it click-through when asked; needs the window handle.</summary>
    private void ApplyExtendedStyle()
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
            return;
        int style = GetWindowLong(handle, GwlExStyle) | WsExToolWindow;
        style = _clickThrough ? style | WsExTransparent | WsExLayered : style & ~WsExTransparent;
        SetWindowLong(handle, GwlExStyle, style);
    }

    /// <summary>Saved size (or the default), at least the minimum and at most the virtual screen; the content never changes it.</summary>
    private void ApplySize(double? width, double? height)
    {
        Width = Math.Clamp(width ?? ConfigData.DefaultTaskMonitorWidth, ConfigData.MinTaskMonitorWidth,
            Math.Max(ConfigData.MinTaskMonitorWidth, SystemParameters.VirtualScreenWidth));
        Height = Math.Clamp(height ?? ConfigData.DefaultTaskMonitorHeight, ConfigData.MinTaskMonitorHeight,
            Math.Max(ConfigData.MinTaskMonitorHeight, SystemParameters.VirtualScreenHeight));
        _reportedSize = new Size(Width, Height);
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
            KeepOnScreen();
            return;
        }
        Rect work = SystemParameters.WorkArea;
        Left = work.Right - Width - EdgeMargin;
        Top = work.Top + EdgeMargin;
    }

    /// <summary>Pulls the window back so that at least <see cref="MinVisible"/> of it is inside the screens.</summary>
    private void KeepOnScreen()
    {
        double right = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth;
        double bottom = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;
        double height = double.IsFinite(Height) ? Height : MinVisible;
        Left = Math.Clamp(Left, SystemParameters.VirtualScreenLeft - Width + MinVisible, right - MinVisible);
        Top = Math.Clamp(Top, SystemParameters.VirtualScreenTop, Math.Max(SystemParameters.VirtualScreenTop, bottom - Math.Min(height, MinVisible)));
    }

    private void SetBrush(string key, string color)
    {
        SolidColorBrush brush = new((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        Resources[key] = brush;
    }

    /// <summary>Restarts the debounce on every size change; the save happens once the user stops dragging the border.</summary>
    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _resizeDebounce.Stop();
        _resizeDebounce.Start();
    }

    private void OnResizeSettled(object? sender, EventArgs e)
    {
        _resizeDebounce.Stop();
        Size size = new(Width, Height);
        if (size == _reportedSize)
            return;
        _reportedSize = size;
        KeepOnScreen();
        Resized?.Invoke(this, EventArgs.Empty);
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => KeepOnScreen();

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

    /// <summary>Do not block a Windows sign-out or shutdown by refusing to close.</summary>
    private void OnSessionEnding(object sender, SessionEndingEventArgs e) => _closingForGood = true;

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed || _clickThrough)
            return;
        // The border is the resize area (WindowChrome answers WM_NCHITTEST there); never start a drag from it.
        Point p = e.GetPosition(this);
        if (p.X < ResizeBorder || p.Y < ResizeBorder || p.X > ActualWidth - ResizeBorder || p.Y > ActualHeight - ResizeBorder)
            return;
        double left = Left, top = Top;
        DragMove();
        if (left != Left || top != Top)
        {
            KeepOnScreen();
            Moved?.Invoke(this, EventArgs.Empty);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
