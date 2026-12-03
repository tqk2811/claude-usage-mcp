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
    private bool _dark;
    private double _backgroundOpacity = ConfigData.DefaultTaskMonitorBackgroundOpacity;
    private bool _clickThrough;
    private bool _closingForGood;

    public TaskMonitorWindow(TaskMonitorViewModel viewModel, ThemeMode theme, double? left, double? top, double? width, double? height,
        double backgroundOpacity, double textOpacity, bool clickThrough)
    {
        _viewModel = viewModel;
        InitializeComponent();
        ApplySize(width, height);
        DataContext = viewModel;
        ApplyTheme(theme);
        ApplyOverlay(backgroundOpacity, textOpacity, clickThrough);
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
        _dark = mode == ThemeMode.Dark
            || (mode == ThemeMode.System && Wpf.Ui.Appearance.ApplicationThemeManager.GetSystemTheme() == Wpf.Ui.Appearance.SystemTheme.Dark);
        ApplyBrushes();
    }

    /// <summary>
    /// Sets the opacity of the card (background and border brushes) and of the text (content), and whether mouse clicks pass through the window.
    /// The window itself stays fully opaque so the text is not dimmed by the background setting.
    /// </summary>
    public void ApplyOverlay(double backgroundOpacity, double textOpacity, bool clickThrough)
    {
        _backgroundOpacity = Math.Clamp(backgroundOpacity, ConfigData.MinTaskMonitorBackgroundOpacity, ConfigData.MaxTaskMonitorBackgroundOpacity);
        ContentRoot.Opacity = Math.Clamp(textOpacity, ConfigData.MinTaskMonitorTextOpacity, ConfigData.MaxTaskMonitorTextOpacity);
        ApplyBrushes();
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
        // Resize by the edges through WM_NCHITTEST instead of WindowChrome: WindowChrome paints a square frame behind the
        // rounded card on a transparent window.
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(HitTestHook);
    }

    private const int WmNcHitTest = 0x84;
    private const int WmNcLButtonDown = 0xA1;
    private const int WmSetCursor = 0x20;

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursor(IntPtr hInstance, int cursorName);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCursor(IntPtr cursor);
    private const int WmSysCommand = 0x112;
    private const int ScSize = 0xF000;

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private IntPtr HitTestHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Without WS_THICKFRAME (ResizeMode=NoResize keeps the per-pixel transparency) DefWindowProc does not size on a
        // border press, so start the system sizing loop ourselves: SC_SIZE + direction 1..8 maps HTLEFT..HTBOTTOMRIGHT.
        if (msg == WmNcLButtonDown && !_clickThrough && (int)wParam is >= 10 and <= 17)
        {
            int direction = (int)wParam switch { 10 => 1, 11 => 2, 12 => 3, 13 => 4, 14 => 5, 15 => 6, 16 => 7, _ => 8 };
            SendMessage(hwnd, WmSysCommand, (IntPtr)(ScSize + direction), IntPtr.Zero);
            handled = true;
            return IntPtr.Zero;
        }
        // WPF answers WM_SETCURSOR with its own cursor, so show the sizing arrows over the border ourselves.
        if (msg == WmSetCursor && !_clickThrough && ((int)(long)lParam & 0xFFFF) is int border and >= 10 and <= 17)
        {
            int cursor = border switch
            {
                10 or 11 => 32644, // IDC_SIZEWE
                12 or 15 => 32645, // IDC_SIZENS
                13 or 17 => 32642, // IDC_SIZENWSE
                _ => 32643,        // IDC_SIZENESW
            };
            SetCursor(LoadCursor(IntPtr.Zero, cursor));
            handled = true;
            return 1;
        }
        if (msg != WmNcHitTest || _clickThrough)
            return IntPtr.Zero;
        // lParam: screen coordinates in device pixels, signed 16-bit each.
        int x = unchecked((short)(long)lParam), y = unchecked((short)((long)lParam >> 16));
        Point p = PointFromScreen(new Point(x, y));
        bool left = p.X < ResizeBorder, right = p.X >= ActualWidth - ResizeBorder;
        bool top = p.Y < ResizeBorder, bottom = p.Y >= ActualHeight - ResizeBorder;
        int hit = (top, bottom, left, right) switch
        {
            (true, _, true, _) => 13,  // HTTOPLEFT
            (true, _, _, true) => 14,  // HTTOPRIGHT
            (_, true, true, _) => 16,  // HTBOTTOMLEFT
            (_, true, _, true) => 17,  // HTBOTTOMRIGHT
            (true, _, _, _) => 12,     // HTTOP
            (_, true, _, _) => 15,     // HTBOTTOM
            (_, _, true, _) => 10,     // HTLEFT
            (_, _, _, true) => 11,     // HTRIGHT
            _ => 0,
        };
        if (hit == 0)
            return IntPtr.Zero;
        handled = true;
        return hit;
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
        int current = GetWindowLong(handle, GwlExStyle);
        int style = _clickThrough ? current | WsExTransparent : current & ~WsExTransparent;
        if (style != current)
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

    /// <summary>The brushes are frozen and recreated on every change, so the background opacity is applied here too.</summary>
    private void ApplyBrushes()
    {
        // Never fully 0: with AllowsTransparency a pixel of alpha 0 is not hit-testable, so the window could no longer
        // be dragged, resized or hovered. 1/255 is invisible but still counts as a hit.
        double cardOpacity = Math.Max(_backgroundOpacity, 1.0 / 255);
        SetBrush("TmBackground", _dark ? "#202020" : "#F3F3F3", cardOpacity);
        SetBrush("TmBorder", _dark ? "#3A3A3A" : "#D0D0D0", cardOpacity);
        SetBrush("TmForeground", _dark ? "#FFFFFF" : "#1B1B1B");
        SetBrush("TmSecondary", _dark ? "#C5C5C5" : "#5F5F5F");
        SetBrush("TmAccent", _dark ? "#4CC2FF" : "#0067C0");
        SetBrush("TmAttention", _dark ? "#FCE100" : "#9D5D00");
    }

    private void SetBrush(string key, string color, double opacity = 1.0)
    {
        SolidColorBrush brush = new((Color)ColorConverter.ConvertFromString(color)) { Opacity = opacity };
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
