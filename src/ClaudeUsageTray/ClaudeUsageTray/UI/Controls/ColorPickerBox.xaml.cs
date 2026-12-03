using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClaudeUsageTray.Config.Helpers;

namespace ClaudeUsageTray.UI.Controls;

/// <summary>
/// Color field: swatch button + <c>#AARRGGBB</c> box. The popup has presets, an HSV picker and an alpha slider.
/// Dragging previews at once and raises <see cref="ColorChanged"/> after 150 ms; closing the popup commits immediately.
/// </summary>
public partial class ColorPickerBox : UserControl
{
    private static readonly string[] _presets =
    [
        "#00000000", "#FFFFFFFF", "#FF000000", "#FF9CA3AF", "#FF4B5563",
        "#FF22C55E", "#FF84CC16", "#FFF59E0B", "#FFF97316", "#FFEF4444",
        "#FFEC4899", "#FFA855F7", "#FF3B82F6", "#FF06B6D4", "#FF14B8A6",
    ];

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private string _color = "#00000000"; // committed (what the host knows)
    private uint _live;                  // shown, may be ahead of _color while the debounce runs
    private bool _syncing;

    public ColorPickerBox()
    {
        InitializeComponent();
        foreach (string preset in _presets)
        {
            Button button = new()
            {
                Style = (Style)FindResource("PresetSwatchStyle"),
                ToolTip = preset,
                Tag = ColorHexHelper.Parse(preset, 0),
                Background = ToBrush(ColorHexHelper.Parse(preset, 0)),
            };
            button.Click += OnPresetClick;
            PresetPanel.Children.Add(button);
        }
        _timer.Tick += (_, _) => Flush();
        Picker.ColorChanged += OnPickerColorChanged;
        Unloaded += (_, _) => _timer.Stop();
        Show();
    }

    /// <summary>Raised when the user picks or types a valid color; read it from <see cref="Color"/>.</summary>
    public event EventHandler? ColorChanged;

    /// <summary>Current color as <c>#AARRGGBB</c>. Setting it only updates the display.</summary>
    public string Color
    {
        get => _color;
        set
        {
            // While the popup is open the user is the source of the change; an echo from the host would fight the drag.
            if (PickerPopup.IsOpen)
                return;
            _color = ColorHexHelper.Format(ColorHexHelper.Parse(value, 0));
            _live = ColorHexHelper.Parse(_color, 0);
            Show();
        }
    }

    private void OnSwatchClick(object sender, RoutedEventArgs e) => PickerPopup.IsOpen = true;

    /// <summary>A preset applies at once and the popup stays open so the user can fine-tune it.</summary>
    private void OnPresetClick(object sender, RoutedEventArgs e)
    {
        _live = (uint)((Button)sender).Tag;
        Flush();
    }

    private void OnPickerColorChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing)
            return;
        System.Windows.Media.Color c = Picker.SelectedColor;
        SetLive(ColorHexHelper.ApplyPickedRgb(_live, c.R, c.G, c.B));
    }

    private void OnAlphaChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing)
            return;
        SetLive(ColorHexHelper.WithAlpha(_live, (byte)Math.Round(e.NewValue * 255 / 100)));
    }

    /// <summary>Previews the value now and commits it after a pause.</summary>
    private void SetLive(uint argb)
    {
        _live = argb;
        Show();
        _timer.Stop();
        _timer.Start();
    }

    /// <summary>Commits <see cref="_live"/>; raises <see cref="ColorChanged"/> when it differs from the committed color.</summary>
    private void Flush()
    {
        _timer.Stop();
        string formatted = ColorHexHelper.Format(_live);
        bool changed = formatted != _color;
        _color = formatted;
        Show();
        if (changed)
            ColorChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnPopupClosed(object? sender, EventArgs e) => Flush();

    private void OnHexLostFocus(object sender, RoutedEventArgs e) => CommitHex();

    private void OnHexKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            CommitHex();
    }

    private void CommitHex()
    {
        if (ColorHexHelper.TryParse(HexBox.Text, out uint argb))
        {
            _live = argb;
            Flush();
        }
        else
        {
            Show(); // invalid: back to the shown value
        }
    }

    private void Show()
    {
        System.Windows.Media.Color c = ToColor(_live);
        if (!HexBox.IsKeyboardFocusWithin)
            HexBox.Text = ColorHexHelper.Format(_live);
        Preview.Fill = new SolidColorBrush(c);
        AlphaText.Text = $"{c.A * 100 / 255.0:0}%";
        var opaque = System.Windows.Media.Color.FromRgb(c.R, c.G, c.B);
        AlphaTrack.Fill = new LinearGradientBrush(System.Windows.Media.Color.FromArgb(0, c.R, c.G, c.B), opaque, 0);
        foreach (Button b in PresetPanel.Children.OfType<Button>())
        {
            bool selected = (uint)b.Tag == _live;
            b.BorderThickness = new Thickness(selected ? 2 : 1);
            b.BorderBrush = (Brush)FindResource(selected ? "SystemAccentColorPrimaryBrush" : "ControlStrokeColorDefaultBrush");
        }
        // Do not write back into a control the user is dragging; they are already at this value.
        _syncing = true;
        try
        {
            double percent = c.A * 100 / 255.0;
            if (Math.Abs(AlphaSlider.Value - percent) > 0.5)
                AlphaSlider.Value = percent;
            if (Picker.SelectedColor != opaque)
                Picker.SelectedColor = opaque;
        }
        finally { _syncing = false; }
    }

    private static System.Windows.Media.Color ToColor(uint argb)
        => System.Windows.Media.Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    private static SolidColorBrush ToBrush(uint argb) => new(ToColor(argb));
}
