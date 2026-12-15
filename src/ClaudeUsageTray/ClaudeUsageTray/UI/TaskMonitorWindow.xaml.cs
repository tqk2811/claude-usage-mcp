using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ClaudeUsageTray.Config.Enums;
using ClaudeUsageTray.Config.Models;
using ClaudeUsageTray.UI.Helpers;
using ClaudeUsageTray.UI.ViewModels;
using Microsoft.Win32;

namespace ClaudeUsageTray.UI;

/// <summary>
/// Overlay listing the background tasks of open Claude Code sessions: no title bar and no close button, always on
/// top, not in the taskbar or Alt+Tab, never takes focus when shown, semi-transparent (<see cref="ApplyOverlay"/>),
/// dragged from any point, resized by its border (fixed size, content scrolls; or auto height, see <see cref="ApplyAutoHeight"/>), optionally click-through. It cannot be closed by the user (Alt+F4 is ignored); the owner
/// ends it with <see cref="CloseForGood"/>. The running times tick once a second only while it is visible.
/// </summary>
public partial class TaskMonitorWindow : Window
{
    private const double EdgeMargin = 12;
    /// <summary>Width of the resize border (same as <c>WindowChrome.ResizeBorderThickness</c> in the XAML); a press there is a resize, never a drag.</summary>
    private const double ResizeBorder = 6;
    private static readonly TimeSpan ResizeSaveDelay = TimeSpan.FromMilliseconds(300);
    /// <summary>Height of the strip at the top of the window (DIPs) that must lie on a monitor's work area so it can be grabbed.</summary>
    private const double ProbeBand = 30;
    /// <summary>Horizontal inset of that strip on each side (DIPs): a sliver at the very edge does not count.</summary>
    private const double ProbeInset = 40;

    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x20;
    private const int WsExToolWindow = 0x80;
    private const int WsExLayered = 0x80000;
    private const int WsExAppWindow = 0x40000;

    private readonly TaskMonitorViewModel _viewModel;
    private readonly DispatcherTimer _ticker;
    private readonly DispatcherTimer _resizeDebounce;
    private Size _reportedSize;
    private ThemeMode _theme;
    private bool _dark;
    private double _backgroundOpacity = ConfigData.DefaultTaskMonitorBackgroundOpacity;
    private string? _backgroundColor;
    private string? _textColor;
    private bool _clickThrough;
    /// <summary>The height follows the content (<see cref="FitHeightToContent"/>); the user only resizes the width.</summary>
    private bool _autoHeight;
    /// <summary>A <see cref="FitHeightToContent"/> is already queued on the dispatcher.</summary>
    private bool _autoHeightPending;
    private bool _closingForGood;
    /// <summary>Top-left corner of the user's own last placement, in device pixels (stable across DPI); automatic relocations never change it.</summary>
    private Point? _preferredPosition;
    /// <summary>The user's own size in DIPs; an automatic shrink never changes it, so it is what gets saved and restored.</summary>
    private Size _userSize;
    /// <summary>An automatic relocation moved the window away from <see cref="_preferredPosition"/>; only then is it moved back.</summary>
    private bool _displaced;
    /// <summary>Set around our own SetWindowPos calls so WM_WINDOWPOSCHANGED does not take them for a user move.</summary>
    private bool _selfPlacing;
    /// <summary>WPF is applying WM_DPICHANGED (it moves/resizes the window itself); not a user move.</summary>
    private bool _inDpiChange;
    /// <summary>Inside a system move/size loop (drag or border resize); those are handled when the loop ends.</summary>
    private bool _inSizeMove;
    private bool _keyboardMovePending;

    public TaskMonitorWindow(TaskMonitorViewModel viewModel, ThemeMode theme, double? left, double? top, double? width, double? height,
        double backgroundOpacity, double textOpacity, bool clickThrough, string? backgroundColor, string? textColor, bool autoHeight)
    {
        _viewModel = viewModel;
        InitializeComponent();
        ApplySize(width, height);
        DataContext = viewModel;
        ApplyTheme(theme);
        ApplyOverlay(backgroundOpacity, textOpacity, clickThrough, backgroundColor, textColor);
        PlaceAt(left, top);

        _ticker = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => _viewModel.Tick(), Dispatcher);
        _ticker.Stop();
        _resizeDebounce = new DispatcherTimer(ResizeSaveDelay, DispatcherPriority.Background, OnResizeSettled, Dispatcher);
        _resizeDebounce.Stop();
        SizeChanged += OnSizeChanged;
        SessionList.SizeChanged += OnContentSizeChanged;
        EmptyText.SizeChanged += OnContentSizeChanged;
        ErrorText.SizeChanged += OnContentSizeChanged;
        _autoHeight = autoHeight;
        IsVisibleChanged += OnIsVisibleChanged;
        Loaded += OnLoaded;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemEvents.SessionEnding += OnSessionEnding;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    /// <summary>The user dropped the window somewhere else (DIP coordinates in <see cref="Window.Left"/>/<see cref="Window.Top"/>).</summary>
    public event EventHandler? Moved;

    /// <summary>The user finished resizing (debounced); read <see cref="Window.Left"/>, <see cref="Window.Top"/>, <see cref="FrameworkElement.Width"/>, <see cref="FrameworkElement.Height"/>.</summary>
    public event EventHandler? Resized;

    /// <summary>The user's own width in DIPs (an automatic shrink to fit a smaller monitor does not change it); save this, not <see cref="FrameworkElement.Width"/>.</summary>
    public double UserWidth => _userSize.Width;

    /// <summary>The user's own height in DIPs; see <see cref="UserWidth"/>.</summary>
    public double UserHeight => _userSize.Height;

    public void ApplyTheme(ThemeMode mode)
    {
        _theme = mode;
        _dark = mode == ThemeMode.Dark
            || (mode == ThemeMode.System && Wpf.Ui.Appearance.ApplicationThemeManager.GetSystemTheme() == Wpf.Ui.Appearance.SystemTheme.Dark);
        ApplyBrushes();
    }

    /// <summary>
    /// Sets the opacity of the card (background and border brushes) and of the text (content), and whether mouse clicks pass through the window.
    /// <paramref name="backgroundColor"/> is a custom <c>#RRGGBB</c> card color (text colors follow its luminance); <c>null</c> = follow the theme.
    /// <paramref name="textColor"/> is a custom <c>#RRGGBB</c> text color; <c>null</c> = contrast with the background.
    /// The window itself stays fully opaque so the text is not dimmed by the background setting.
    /// </summary>
    public void ApplyOverlay(double backgroundOpacity, double textOpacity, bool clickThrough, string? backgroundColor, string? textColor)
    {
        _backgroundColor = TaskMonitorColors.Normalize(backgroundColor);
        _textColor = TaskMonitorColors.Normalize(textColor);
        _backgroundOpacity = Math.Clamp(backgroundOpacity, ConfigData.MinTaskMonitorBackgroundOpacity, ConfigData.MaxTaskMonitorBackgroundOpacity);
        ContentRoot.Opacity = Math.Clamp(textOpacity, ConfigData.MinTaskMonitorTextOpacity, ConfigData.MaxTaskMonitorTextOpacity);
        ApplyBrushes();
        _clickThrough = clickThrough;
        ApplyExtendedStyle();
    }

    /// <summary>Base font size of the whole window; the smaller texts and the task kind column keep their ratio to it.</summary>
    public void ApplyFontSize(double size)
    {
        size = TaskMonitorFontSizes.Base(size);
        FontSize = size;
        Resources["TmSmallFontSize"] = TaskMonitorFontSizes.Small(size);
        Resources["TmKindColumnWidth"] = new GridLength(TaskMonitorFontSizes.KindColumnWidth(size));
        // Tree guides: the branch tick sits at the middle of a row's first line (2px row margin + half a Segoe UI line).
        double branchMid = Math.Round(2 + size * 1.33 / 2);
        Resources["TmBranchMid"] = branchMid;
        Resources["TmBranchOffset"] = new Thickness(0, branchMid, 0, 0);
        ScheduleFitHeight();
    }

    /// <summary>
    /// Turns auto height on or off. On: the height follows the content (see <see cref="FitHeightToContent"/>) and the
    /// top/bottom edges no longer resize. Off: the user's own height (<see cref="UserHeight"/>, never changed by auto
    /// sizing) and position come back.
    /// </summary>
    public void ApplyAutoHeight(bool autoHeight)
    {
        if (_autoHeight == autoHeight)
            return;
        _autoHeight = autoHeight;
        if (autoHeight)
        {
            ScheduleFitHeight();
            return;
        }
        SetOwnSize(Width, _userSize.Height);
        IntPtr handle = new WindowInteropHelper(this).Handle;
        Rect current = CurrentDeviceRect();
        if (handle != IntPtr.Zero && !current.IsEmpty && !_displaced && _preferredPosition is Point p && p != current.TopLeft)
            MoveTo(handle, p);
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => FinishPlacement(restoreSize: false, userPlaced: false));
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
        // The saved (or default) position is the user's choice even if its monitor is missing right now. The check
        // itself waits for Loaded, when the window has its real DPI.
        Rect current = CurrentDeviceRect();
        if (!current.IsEmpty)
            _preferredPosition = current.TopLeft;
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
        TrackPlacementMessage(msg, lParam);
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
        // Auto height: the content sets the height, so only the side edges resize.
        bool top = !_autoHeight && p.Y < ResizeBorder, bottom = !_autoHeight && p.Y >= ActualHeight - ResizeBorder;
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
        SessionList.SizeChanged -= OnContentSizeChanged;
        EmptyText.SizeChanged -= OnContentSizeChanged;
        ErrorText.SizeChanged -= OnContentSizeChanged;
        IsVisibleChanged -= OnIsVisibleChanged;
        Loaded -= OnLoaded;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.SessionEnding -= OnSessionEnding;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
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
        // Tool window, never app window: keeps the overlay out of Alt+Tab (ShowInTaskbar=False alone does not).
        style = (style | WsExToolWindow) & ~WsExAppWindow;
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
        _userSize = _reportedSize;
    }

    /// <summary>Saved position when there is one, otherwise the top-right corner of the work area; <see cref="KeepOnMonitor"/> fixes it once the handle exists.</summary>
    private void PlaceAt(double? left, double? top)
    {
        if (left is double x && top is double y)
        {
            Left = x;
            Top = y;
            return;
        }
        Rect work = SystemParameters.WorkArea;
        Left = work.Right - Width - EdgeMargin;
        Top = work.Top + EdgeMargin;
    }

    /// <summary>
    /// Keeps the top strip of the window on a real monitor (not just inside the bounding box of all monitors), and puts
    /// it back at the user's preferred place when that monitor returns, if we moved it away. Works in device pixels on
    /// the HWND in two steps so per-monitor DPI is never applied twice: first a move only (SWP_NOSIZE, WPF then rescales
    /// on WM_DPICHANGED by itself), then, once the DPI has settled, <see cref="FinishPlacement"/> restores or fits the size.
    /// <paramref name="userPlaced"/>: the user just dragged or resized, so the result becomes the preferred position.
    /// </summary>
    private void KeepOnMonitor(bool userPlaced)
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        Rect current = CurrentDeviceRect();
        if (handle == IntPtr.Zero || current.IsEmpty)
            return;
        IReadOnlyList<Rect> workAreas = MonitorWorkAreas();
        if (workAreas.Count == 0)
            return;
        double scale = DeviceScale(handle);
        double band = ProbeBand * scale, inset = ProbeInset * scale;
        Rect preferred = !userPlaced && _displaced && _preferredPosition is Point p
            ? new Rect(p, new Size(_userSize.Width * scale, _userSize.Height * scale))
            : Rect.Empty;
        Rect? target = ScreenPlacement.Target(current, preferred, workAreas, band, inset);
        if (target is not Rect t)
        {
            if (userPlaced)
                RememberUserPosition();
            return;
        }
        bool restoring = !preferred.IsEmpty && t == preferred;
        MoveTo(handle, t.TopLeft);
        if (restoring)
            _displaced = false;
        else if (!userPlaced)
            _displaced = true;
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => FinishPlacement(restoring, userPlaced));
    }

    /// <summary>Second step, at the DPI of the monitor the window now sits on: user size back (restore) or shrunk to fit.</summary>
    private void FinishPlacement(bool restoreSize, bool userPlaced)
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
            return;
        if (restoreSize)
            SetOwnSize(_userSize.Width, _userSize.Height);
        IReadOnlyList<Rect> workAreas = MonitorWorkAreas();
        Rect current = CurrentDeviceRect();
        if (workAreas.Count > 0 && !current.IsEmpty)
        {
            Rect fit = ScreenPlacement.FitInto(current, ScreenPlacement.Nearest(current, workAreas));
            if (fit.Size != current.Size)
            {
                double scale = DeviceScale(handle);
                SetOwnSize(fit.Width / scale, fit.Height / scale);
                current = CurrentDeviceRect();
                fit = ScreenPlacement.FitInto(current, ScreenPlacement.Nearest(current, workAreas));
            }
            if (fit.TopLeft != current.TopLeft)
                MoveTo(handle, fit.TopLeft);
        }
        if (userPlaced)
            RememberUserPosition();
        ScheduleFitHeight();
    }

    /// <summary>Queues one <see cref="FitHeightToContent"/> (several content changes in a row collapse into one) when auto height is on.</summary>
    private void ScheduleFitHeight()
    {
        if (!_autoHeight || _autoHeightPending)
            return;
        _autoHeightPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _autoHeightPending = false;
            FitHeightToContent();
        });
    }

    /// <summary>
    /// Auto height: sets the window height to the measured content (session list or empty text, error line, card border
    /// and margins), at least <see cref="ConfigData.MinTaskMonitorHeight"/> and at most the work area of the monitor the
    /// window is on (the list scrolls beyond that). The ScrollViewer measures the list with unlimited height, so its
    /// <see cref="UIElement.DesiredSize"/> is the full content height whatever the window height is; SizeToContent is not
    /// used because it fights the explicit Width/Height the placement code sets. The top follows the user's own position
    /// but is pushed up so the bottom stays inside the work area. <see cref="_userSize"/> is never changed here.
    /// </summary>
    private void FitHeightToContent()
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        if (!_autoHeight || handle == IntPtr.Zero || !IsLoaded)
            return;
        Thickness border = ((System.Windows.Controls.Border)Content).BorderThickness;
        double content = Math.Max(SessionList.DesiredSize.Height, EmptyText.DesiredSize.Height) + ErrorText.DesiredSize.Height
            + ContentRoot.Margin.Top + ContentRoot.Margin.Bottom + border.Top + border.Bottom;
        IReadOnlyList<Rect> workAreas = MonitorWorkAreas();
        Rect current = CurrentDeviceRect();
        if (workAreas.Count == 0 || current.IsEmpty)
            return;
        Rect work = ScreenPlacement.Nearest(current, workAreas);
        double scale = DeviceScale(handle);
        double max = Math.Max(ConfigData.MinTaskMonitorHeight, work.Height / scale);
        double height = Math.Ceiling(Math.Clamp(content, ConfigData.MinTaskMonitorHeight, max));
        if (Math.Abs(height - Height) >= 0.5)
            SetOwnSize(Width, height);
        current = CurrentDeviceRect();
        if (current.IsEmpty)
            return;
        // From the user's own top when the window sits where the user put it, so it moves back down once the list shrinks.
        double top = !_displaced && _preferredPosition is Point p && p.X == current.X ? p.Y : current.Y;
        top = Math.Max(work.Top, Math.Min(top, work.Bottom - current.Height));
        if (Math.Abs(top - current.Y) >= 1)
            MoveTo(handle, new Point(current.X, top));
    }

    /// <summary>Our own size change: <see cref="_reportedSize"/> follows, so the debounced resize does not report it (a real user resize differs and is still reported).</summary>
    private void SetOwnSize(double width, double height)
    {
        _selfPlacing = true;
        try
        {
            Width = width;
            Height = height;
            UpdateLayout();
        }
        finally
        {
            _selfPlacing = false;
        }
        _reportedSize = new Size(Width, Height);
    }

    private void MoveTo(IntPtr handle, Point topLeft)
    {
        _selfPlacing = true;
        try
        {
            SetWindowPos(handle, IntPtr.Zero, (int)Math.Round(topLeft.X), (int)Math.Round(topLeft.Y), 0, 0,
                SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpNoOwnerZOrder);
        }
        finally
        {
            _selfPlacing = false;
        }
    }

    /// <summary>Raises the window to the top of the topmost band without moving it or taking the focus.</summary>
    public void KeepOnTop()
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
            return;
        _selfPlacing = true;
        try
        {
            SetWindowPos(handle, HwndTopmost, 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoActivate | SwpNoOwnerZOrder);
        }
        finally
        {
            _selfPlacing = false;
        }
    }

    private void RememberUserPosition()
    {
        Rect current = CurrentDeviceRect();
        if (!current.IsEmpty)
            _preferredPosition = current.TopLeft;
        _displaced = false;
    }

    /// <summary>Device pixels per DIP of the window right now (GetDpiForWindow; WPF's cached DPI can still be the system DPI early on).</summary>
    private static double DeviceScale(IntPtr handle)
    {
        uint dpi = GetDpiForWindow(handle);
        return dpi == 0 ? 1.0 : dpi / 96.0;
    }

    private const int WmWindowPosChanged = 0x47;
    private const int WmEnterSizeMove = 0x231;
    private const int WmExitSizeMove = 0x232;
    private const int WmDpiChanged = 0x2E0;

    /// <summary>
    /// Notices moves the user makes outside our drag/resize handlers: the end of a system move/size loop, and
    /// keyboard moves such as Win+Shift+Arrow (a WM_WINDOWPOSCHANGED that is not ours nor WPF's DPI handling).
    /// </summary>
    private void TrackPlacementMessage(int msg, IntPtr lParam)
    {
        switch (msg)
        {
            case WmEnterSizeMove:
                _inSizeMove = true;
                break;
            case WmExitSizeMove:
                _inSizeMove = false;
                RememberUserPosition();
                break;
            case WmDpiChanged:
                _inDpiChange = true;
                Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => _inDpiChange = false);
                break;
            case WmWindowPosChanged when !_selfPlacing && !_inDpiChange && !_inSizeMove && !_keyboardMovePending && IsLoaded:
                WindowPos pos = Marshal.PtrToStructure<WindowPos>(lParam);
                if ((pos.Flags & SwpNoMove) != 0 || _preferredPosition is not Point known || (known.X == pos.X && known.Y == pos.Y))
                    break;
                _keyboardMovePending = true;
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
                {
                    _keyboardMovePending = false;
                    KeepOnMonitor(userPlaced: true);
                    Moved?.Invoke(this, EventArgs.Empty);
                });
                break;
        }
    }

    private Rect CurrentDeviceRect()
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out NativeRect r))
            return Rect.Empty;
        return new Rect(r.Left, r.Top, Math.Max(r.Right - r.Left, 0), Math.Max(r.Bottom - r.Top, 0));
    }

    private static List<Rect> MonitorWorkAreas()
    {
        List<Rect> areas = new();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            MonitorInfo info = new() { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info))
                areas.Add(new Rect(info.Work.Left, info.Work.Top, info.Work.Right - info.Work.Left, info.Work.Bottom - info.Work.Top));
            return true;
        }, IntPtr.Zero);
        return areas;
    }

    /// <summary>The brushes are frozen and recreated on every change, so the background opacity is applied here too.</summary>
    private void ApplyBrushes()
    {
        // Never fully 0: with AllowsTransparency a pixel of alpha 0 is not hit-testable, so the window could no longer
        // be dragged, resized or hovered. 1/255 is invisible but still counts as a hit.
        double cardOpacity = Math.Max(_backgroundOpacity, 1.0 / 255);
        bool dark = _dark;
        string background = dark ? "#202020" : "#F3F3F3";
        string border = dark ? "#3A3A3A" : "#D0D0D0";
        if (TaskMonitorColors.TryParse(_backgroundColor, out byte r, out byte g, out byte b))
        {
            // Custom card color: the text palette follows its luminance, not the theme.
            dark = TaskMonitorColors.IsDark(r, g, b);
            background = _backgroundColor!;
            border = TaskMonitorColors.BorderFor(r, g, b);
        }
        SetBrush("TmBackground", background, cardOpacity);
        SetBrush("TmBorder", border, cardOpacity);
        if (_textColor is not null)
        {
            // Custom text color; accent and attention keep following the effective background darkness.
            SetBrush("TmForeground", _textColor);
            SetBrush("TmSecondary", _textColor, 0.75);
        }
        else
        {
            SetBrush("TmForeground", dark ? "#FFFFFF" : "#1B1B1B");
            SetBrush("TmSecondary", dark ? "#C5C5C5" : "#5F5F5F");
        }
        SetBrush("TmAccent", dark ? "#4CC2FF" : "#0067C0");
        SetBrush("TmAttention", dark ? "#FCE100" : "#9D5D00");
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
        if (_selfPlacing)
            return;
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
        // Auto height: the height is ours, the user only resized the width; keep their own height for when it is turned off.
        _userSize = _autoHeight ? new Size(size.Width, _userSize.Height) : size;
        KeepOnMonitor(userPlaced: true);
        Resized?.Invoke(this, EventArgs.Empty);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        KeepOnMonitor(userPlaced: false);
        ScheduleFitHeight();
    }

    /// <summary>The list, the empty text or the error line changed size (items added/removed, text wrapping after a width change).</summary>
    private void OnContentSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.HeightChanged)
            ScheduleFitHeight();
    }

    /// <summary>A monitor was added, removed or rearranged; low priority so WPF has processed the change (DPI, size) first.</summary>
    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
        => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => KeepOnMonitor(userPlaced: false));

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
            KeepOnMonitor(userPlaced: true);
            Moved?.Invoke(this, EventArgs.Empty);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpNoSize = 0x1;
    private const uint SwpNoMove = 0x2;
    private const uint SwpNoZOrder = 0x4;
    private const uint SwpNoActivate = 0x10;
    private const uint SwpNoOwnerZOrder = 0x200;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPos
    {
        public IntPtr Hwnd, InsertAfter;
        public int X, Y, Cx, Cy;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
