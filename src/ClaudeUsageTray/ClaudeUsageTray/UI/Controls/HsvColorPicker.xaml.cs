using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ClaudeUsageTray.UI.Helpers;

namespace ClaudeUsageTray.UI.Controls;

/// <summary>HSV color picker: saturation/value square, hue slider and a hex field. Hue is kept when the color turns gray or black.</summary>
public partial class HsvColorPicker : UserControl
{
    public static readonly DependencyProperty SelectedColorProperty = DependencyProperty.Register(
        nameof(SelectedColor), typeof(Color), typeof(HsvColorPicker),
        new FrameworkPropertyMetadata(Colors.Red, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedColorChanged));

    public static readonly DependencyProperty ShowHexProperty = DependencyProperty.Register(
        nameof(ShowHex), typeof(bool), typeof(HsvColorPicker),
        new FrameworkPropertyMetadata(true, (d, e) => ((HsvColorPicker)d).HexRow.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed));

    public static readonly RoutedEvent ColorChangedEvent = EventManager.RegisterRoutedEvent(
        nameof(ColorChanged), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(HsvColorPicker));

    private double _hue;
    private double _saturation = 1;
    private double _value = 1;
    private bool _updating;

    public HsvColorPicker()
    {
        InitializeComponent();
        ApplyColorToState(SelectedColor);
        Refresh();
    }

    public Color SelectedColor
    {
        get => (Color)GetValue(SelectedColorProperty);
        set => SetValue(SelectedColorProperty, value);
    }

    /// <summary>Shows the swatch + hex row under the hue bar; hide it when the host already has a hex box.</summary>
    public bool ShowHex
    {
        get => (bool)GetValue(ShowHexProperty);
        set => SetValue(ShowHexProperty, value);
    }

    /// <summary>Raised when the color changes, whether by the user or by setting <see cref="SelectedColor"/>.</summary>
    public event RoutedEventHandler ColorChanged
    {
        add => AddHandler(ColorChangedEvent, value);
        remove => RemoveHandler(ColorChangedEvent, value);
    }

    private static void OnSelectedColorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var picker = (HsvColorPicker)d;
        // Changes that came from the picker itself already updated the HSV state (and its hue).
        if (!picker._updating)
        {
            picker.ApplyColorToState((Color)e.NewValue);
            picker.Refresh();
        }
        picker.RaiseEvent(new RoutedEventArgs(ColorChangedEvent, picker));
    }

    private void ApplyColorToState(Color c)
    {
        ColorSpace.RgbToHsv(c.R, c.G, c.B, _hue, out double h, out double s, out double v);
        _hue = h;
        _saturation = s;
        _value = v;
    }

    /// <summary>Publishes the HSV state as <see cref="SelectedColor"/> and redraws.</summary>
    private void Commit()
    {
        ColorSpace.HsvToRgb(_hue, _saturation, _value, out byte r, out byte g, out byte b);
        _updating = true;
        try { SelectedColor = Color.FromRgb(r, g, b); }
        finally { _updating = false; }
        Refresh();
    }

    private void Refresh()
    {
        ColorSpace.HsvToRgb(_hue, 1, 1, out byte hr, out byte hg, out byte hb);
        HueBackground.Fill = new SolidColorBrush(Color.FromRgb(hr, hg, hb));
        Color c = SelectedColor;
        Swatch.Background = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
        if (!HexBox.IsKeyboardFocusWithin)
            HexBox.Text = string.Create(CultureInfo.InvariantCulture, $"#{c.R:X2}{c.G:X2}{c.B:X2}");
        PositionThumbs();
    }

    private void PositionThumbs()
    {
        double w = SvArea.ActualWidth - 2, h = SvArea.ActualHeight - 2;
        if (w > 0 && h > 0)
        {
            Canvas.SetLeft(SvThumb, _saturation * w - SvThumb.Width / 2);
            Canvas.SetTop(SvThumb, (1 - _value) * h - SvThumb.Height / 2);
        }
        double hw = HueArea.ActualWidth - 2;
        if (hw > 0)
        {
            Canvas.SetLeft(HueThumb, _hue / 360 * hw - HueThumb.Width / 2);
            Canvas.SetTop(HueThumb, (HueArea.ActualHeight - 2 - HueThumb.Height) / 2);
        }
    }

    private void OnLayoutChanged(object sender, SizeChangedEventArgs e) => PositionThumbs();

    private void OnAreaFocusChanged(object sender, KeyboardFocusChangedEventArgs e)
    {
        var area = (Border)sender;
        area.BorderBrush = (Brush)FindResource(area.IsKeyboardFocused ? "AccentFillColorDefaultBrush" : "ControlStrokeColorDefaultBrush");
    }

    // --- Mouse ---

    private void OnSvMouseDown(object sender, MouseButtonEventArgs e)
    {
        SvArea.Focus();
        SvArea.CaptureMouse();
        UpdateFromSv(e.GetPosition(SvArea));
        e.Handled = true;
    }

    private void OnSvMouseMove(object sender, MouseEventArgs e)
    {
        if (SvArea.IsMouseCaptured)
            UpdateFromSv(e.GetPosition(SvArea));
    }

    private void OnHueMouseDown(object sender, MouseButtonEventArgs e)
    {
        HueArea.Focus();
        HueArea.CaptureMouse();
        UpdateFromHue(e.GetPosition(HueArea));
        e.Handled = true;
    }

    private void OnHueMouseMove(object sender, MouseEventArgs e)
    {
        if (HueArea.IsMouseCaptured)
            UpdateFromHue(e.GetPosition(HueArea));
    }

    private void OnAreaMouseUp(object sender, MouseButtonEventArgs e) => ((UIElement)sender).ReleaseMouseCapture();

    private void UpdateFromSv(Point p)
    {
        // Position is relative to the border; the 1 px border is inside it.
        double w = SvArea.ActualWidth - 2, h = SvArea.ActualHeight - 2;
        if (w <= 0 || h <= 0)
            return;
        _saturation = Math.Clamp((p.X - 1) / w, 0, 1);
        _value = 1 - Math.Clamp((p.Y - 1) / h, 0, 1);
        Commit();
    }

    private void UpdateFromHue(Point p)
    {
        double w = HueArea.ActualWidth - 2;
        if (w <= 0)
            return;
        _hue = Math.Clamp((p.X - 1) / w, 0, 1) * 360;
        Commit();
    }

    // --- Keyboard ---

    private void OnSvKeyDown(object sender, KeyEventArgs e)
    {
        double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.1 : 0.01;
        switch (e.Key)
        {
            case Key.Left: _saturation = Math.Clamp(_saturation - step, 0, 1); break;
            case Key.Right: _saturation = Math.Clamp(_saturation + step, 0, 1); break;
            case Key.Up: _value = Math.Clamp(_value + step, 0, 1); break;
            case Key.Down: _value = Math.Clamp(_value - step, 0, 1); break;
            default: return;
        }
        e.Handled = true;
        Commit();
    }

    private void OnHueKeyDown(object sender, KeyEventArgs e)
    {
        double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        switch (e.Key)
        {
            case Key.Left: _hue = Math.Clamp(_hue - step, 0, 360); break;
            case Key.Right: _hue = Math.Clamp(_hue + step, 0, 360); break;
            default: return;
        }
        e.Handled = true;
        Commit();
    }

    // --- Hex field ---

    private void OnHexKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyHex();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            HexBox.Text = FormatCurrent();
            e.Handled = true;
        }
    }

    private void OnHexLostFocus(object sender, RoutedEventArgs e) => ApplyHex();

    private void ApplyHex()
    {
        if (TaskMonitorColors.TryParse(HexBox.Text, out byte r, out byte g, out byte b))
        {
            ApplyColorToState(Color.FromRgb(r, g, b));
            Commit();
        }
        HexBox.Text = FormatCurrent();
    }

    private string FormatCurrent()
    {
        Color c = SelectedColor;
        return string.Create(CultureInfo.InvariantCulture, $"#{c.R:X2}{c.G:X2}{c.B:X2}");
    }
}
