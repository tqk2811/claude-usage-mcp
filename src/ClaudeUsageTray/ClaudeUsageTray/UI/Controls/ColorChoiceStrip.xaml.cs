using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClaudeUsageTray.UI.Helpers;

namespace ClaudeUsageTray.UI.Controls;

/// <summary>
/// Preset swatches + picker popup + <c>#RRGGBB</c> box. <see cref="Color"/> is set by the host without raising anything;
/// <see cref="ColorCommitted"/> fires when the user chose a color (swatch, hex, or picker after a 150 ms pause / popup close).
/// </summary>
public partial class ColorChoiceStrip : UserControl
{
    private static readonly string[] _presets =
    [
        "#202020", "#0B0B0B", "#1B2A4A", "#1F3D2B", "#3B2A5A", "#5A1F24",
        "#FFFFFF", "#D9D9D9", "#FFF4B8", "#CFE8FF",
    ];

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private string _color = "#FFFFFF";
    private string? _pending;
    private bool _syncing;

    public ColorChoiceStrip()
    {
        InitializeComponent();
        foreach (string hex in _presets)
        {
            Button swatch = new()
            {
                Style = (Style)SwatchPanel.FindResource("SwatchStyle"),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)),
                Tag = hex,
                ToolTip = hex,
            };
            swatch.Click += (_, _) => Commit(hex);
            SwatchPanel.Children.Add(swatch);
        }
        _timer.Tick += (_, _) => Flush();
        Picker.ColorChanged += OnPickerColorChanged;
        Unloaded += (_, _) => _timer.Stop();
        Show();
    }

    /// <summary>Raised after the user picked a color; read it from <see cref="Color"/>.</summary>
    public event EventHandler? ColorCommitted;

    /// <summary>Current color as <c>#RRGGBB</c>. Setting it only updates the display.</summary>
    public string Color
    {
        get => _color;
        set
        {
            _color = TaskMonitorColors.Normalize(value) ?? _color;
            Show();
        }
    }

    private void Show()
    {
        foreach (Button swatch in SwatchPanel.Children.OfType<Button>())
        {
            bool selected = string.Equals((string)swatch.Tag, _color, StringComparison.OrdinalIgnoreCase);
            swatch.BorderThickness = new Thickness(selected ? 3 : 1);
            swatch.BorderBrush = (Brush)FindResource(selected ? "SystemAccentColorPrimaryBrush" : "ControlStrokeColorDefaultBrush");
        }
        // Saving any other setting re-runs this; do not wipe a color the user is still typing.
        if (!HexBox.IsKeyboardFocusWithin)
            HexBox.Text = _color;
        if (TaskMonitorColors.TryParse(_color, out byte r, out byte g, out byte b))
        {
            var value = System.Windows.Media.Color.FromRgb(r, g, b);
            ShowButtonColor(value);
            // While the popup is open the picker is the source of the change; writing it back would fight the user's drag.
            if (!PickerPopup.IsOpen)
            {
                _syncing = true;
                Picker.SelectedColor = value;
                _syncing = false;
            }
        }
    }

    private void Commit(string hex)
    {
        _timer.Stop();
        _pending = null;
        if (string.Equals(hex, _color, StringComparison.OrdinalIgnoreCase))
        {
            Show();
            return;
        }
        _color = hex;
        Show();
        ColorCommitted?.Invoke(this, EventArgs.Empty);
    }

    private void OnPickerColorChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing)
            return;
        Color c = Picker.SelectedColor;
        _pending = string.Create(CultureInfo.InvariantCulture, $"#{c.R:X2}{c.G:X2}{c.B:X2}");
        ShowButtonColor(System.Windows.Media.Color.FromRgb(c.R, c.G, c.B));
        _timer.Stop();
        _timer.Start();
    }

    private void Flush()
    {
        _timer.Stop();
        string? hex = _pending;
        _pending = null;
        if (hex is not null)
        {
            Commit(hex);
            HexBox.Text = _color;
        }
    }

    /// <summary>Closing the popup commits the last picked color at once.</summary>
    private void OnPickerPopupClosed(object? sender, EventArgs e) => Flush();

    private void OnHexKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            ApplyHex();
    }

    private void OnHexLostFocus(object sender, RoutedEventArgs e) => ApplyHex();

    /// <summary>Commits a valid #RRGGBB; anything else saves nothing and the box goes back to the current color.</summary>
    private void ApplyHex()
    {
        string? hex = TaskMonitorColors.Normalize(HexBox.Text);
        if (hex is null)
            HexBox.Text = _color;
        else
        {
            Commit(hex);
            HexBox.Text = _color;
        }
    }

    /// <summary>Fills the picker button with the color and keeps the eyedropper glyph readable on it.</summary>
    private void ShowButtonColor(System.Windows.Media.Color color)
    {
        PickerButton.Background = new SolidColorBrush(color);
        PickerButton.Foreground = TaskMonitorColors.IsDark(color.R, color.G, color.B) ? Brushes.White : Brushes.Black;
    }
}
