using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using ClaudeUsageTray.Localization;
using ClaudeUsageTray.Tray.Enums;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace ClaudeUsageTray.UI.Controls;

/// <summary>
/// Horizontal strip of one chip per tray icon; left to right = order of the icons in the tray. A chip is dragged by
/// the grip along its top (a bar marks where it will land) or moved with Alt+Left/Alt+Right while focused.
/// Hidden icons stay in the strip, dimmed, so their place is kept. Changes are reported by <see cref="OrderChanged"/>.
/// </summary>
public sealed class IconOrderStrip : Border
{
    private readonly StackPanel _panel = new() { Orientation = Orientation.Horizontal };
    private readonly Border _dropBar = new() { Width = 3, Margin = new Thickness(0, 2, 8, 2), CornerRadius = new CornerRadius(1.5) };
    private readonly List<(UsageIconKind Kind, Border Chip)> _chips = [];
    private UsageIconKind? _dragKind;
    private Point _dragStart;
    private bool _dragging;
    private int _dropIndex;

    public IconOrderStrip()
    {
        _dropBar.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
        Child = _panel;
        Loaded += (_, _) =>
        {
            LocalizationManager.Instance.CultureChanged -= OnCultureChanged; // never twice
            LocalizationManager.Instance.CultureChanged += OnCultureChanged;
            RefreshTexts();
        };
        Unloaded += (_, _) => LocalizationManager.Instance.CultureChanged -= OnCultureChanged;
    }

    /// <summary>Raised with the new left-to-right order after a drag or a keyboard move.</summary>
    public event EventHandler<IReadOnlyList<UsageIconKind>>? OrderChanged;

    /// <summary>Rebuilds the chips; <paramref name="isVisible"/> tells which icons are shown in the tray.</summary>
    public void SetItems(IReadOnlyList<UsageIconKind> order, Func<UsageIconKind, bool> isVisible)
    {
        UsageIconKind? focused = _chips.FirstOrDefault(x => x.Chip.IsKeyboardFocused).Chip is { } f
            ? _chips.First(x => x.Chip == f).Kind
            : null;
        CancelDrag();
        _chips.Clear();
        _panel.Children.Clear();
        for (int i = 0; i < order.Count; i++)
        {
            Border chip = CreateChip(order[i], isVisible(order[i]), i, order.Count);
            _chips.Add((order[i], chip));
            _panel.Children.Add(chip);
        }
        if (focused is { } kind)
            _chips.First(x => x.Kind == kind).Chip.Focus();
    }

    /// <summary>Hidden icons are dimmed.</summary>
    private static double RestOpacity(bool shown) => shown ? 1 : 0.5;

    private Border CreateChip(UsageIconKind kind, bool shown, int index, int count)
    {
        string labelKey = LabelKey(kind);
        Border grip = new()
        {
            Child = new SymbolIcon { Symbol = SymbolRegular.ReOrderDotsHorizontal24, FontSize = 16 },
            Padding = new Thickness(0, 0, 0, 2),
            Cursor = Cursors.SizeAll, // move cursor: the chip is moved, not resized
            Background = Brushes.Transparent, // hit-testable between the dots
            HorizontalAlignment = HorizontalAlignment.Stretch, // the whole top strip of the chip grabs
        };
        grip.MouseMove += (_, e) => OnGripMove(e);
        grip.MouseLeftButtonUp += (_, e) => OnGripUp(grip, e);
        grip.LostMouseCapture += (_, _) => CancelDrag();

        TextBlock label = new() { HorizontalAlignment = HorizontalAlignment.Center };
        label.SetBinding(TextBlock.TextProperty, new Binding($"[{labelKey}]")
        {
            Source = LocalizationManager.Instance,
            Mode = BindingMode.OneWay,
        });
        Border chip = new()
        {
            Child = new StackPanel { Children = { grip, label } }, // grip on top, label below
            Padding = new Thickness(12, 2, 12, 6),
            Margin = new Thickness(0, 0, 8, 0),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Opacity = RestOpacity(shown),
            Tag = shown,
            Focusable = true,
        };
        chip.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
        chip.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        chip.KeyDown += (_, e) => OnChipKeyDown(kind, e);
        grip.MouseLeftButtonDown += (_, e) => OnGripDown(kind, chip, grip, e);
        chip.MouseLeftButtonDown += (_, _) => chip.Focus();
        SetChipTexts(chip, kind, index, count);
        return chip;
    }

    private static string LabelKey(UsageIconKind kind) => kind switch
    {
        UsageIconKind.Session => "LabelSession",
        UsageIconKind.Fable => "LabelFable",
        _ => "LabelWeekly",
    };

    private static void SetChipTexts(Border chip, UsageIconKind kind, int index, int count)
    {
        LocalizationManager loc = LocalizationManager.Instance;
        chip.ToolTip = loc.Format("IconOrderChipTip", index + 1, count);
        AutomationProperties.SetName(chip, $"{loc[LabelKey(kind)]}, {index + 1}/{count}");
        AutomationProperties.SetHelpText(chip, loc["IconOrderKeyboardHint"]);
    }

    private void OnCultureChanged(object? sender, EventArgs e) => RefreshTexts();

    private void RefreshTexts()
    {
        for (int i = 0; i < _chips.Count; i++)
            SetChipTexts(_chips[i].Chip, _chips[i].Kind, i, _chips.Count);
    }

    private void OnChipKeyDown(UsageIconKind kind, KeyEventArgs e)
    {
        // Alt turns the arrow keys into system keys.
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers != ModifierKeys.Alt || key is not (Key.Left or Key.Right))
            return;
        List<UsageIconKind> order = _chips.Select(x => x.Kind).ToList();
        int from = order.IndexOf(kind);
        int to = from + (key == Key.Left ? -1 : 1);
        e.Handled = true;
        if (to < 0 || to >= order.Count)
            return;
        order.RemoveAt(from);
        order.Insert(to, kind);
        OrderChanged?.Invoke(this, order);
    }

    private void OnGripDown(UsageIconKind kind, UIElement chip, UIElement grip, MouseButtonEventArgs e)
    {
        _dragKind = kind;
        _dragStart = e.GetPosition(_panel);
        _dragging = false;
        chip.Focus(); // the grip handles the click, so the chip would never get focus
        grip.CaptureMouse();
        e.Handled = true;
    }

    private void OnGripMove(MouseEventArgs e)
    {
        if (_dragKind is null)
            return;
        Point p = e.GetPosition(_panel);
        if (!_dragging && Math.Abs(p.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance)
            return;
        _dragging = true;
        // Insertion index = number of chips whose middle is left of the pointer. The drop bar sits inside the panel and
        // pushes the chips after it to the right; measure as if it were not there, or the bar jumps back and forth.
        int barAt = _panel.Children.IndexOf(_dropBar);
        double barWidth = barAt < 0 ? 0 : _dropBar.ActualWidth + _dropBar.Margin.Left + _dropBar.Margin.Right;
        _dropIndex = _chips.Count(x =>
        {
            double shift = barAt >= 0 && _panel.Children.IndexOf(x.Chip) > barAt ? barWidth : 0;
            return x.Chip.TranslatePoint(new Point(x.Chip.ActualWidth / 2, 0), _panel).X - shift < p.X;
        });
        _chips.First(x => x.Kind == _dragKind).Chip.Opacity = 0.4;
        _panel.Children.Remove(_dropBar);
        _panel.Children.Insert(_dropIndex, _dropBar);
    }

    private void OnGripUp(UIElement grip, MouseButtonEventArgs e)
    {
        if (_dragKind is not { } kind)
            return;
        bool dragged = _dragging;
        int dropIndex = _dropIndex;
        grip.ReleaseMouseCapture(); // raises LostMouseCapture -> CancelDrag
        CancelDrag();
        e.Handled = true;
        if (!dragged)
            return;
        List<UsageIconKind> order = _chips.Select(x => x.Kind).ToList();
        int from = order.IndexOf(kind);
        order.RemoveAt(from);
        order.Insert(dropIndex > from ? dropIndex - 1 : dropIndex, kind);
        if (!order.SequenceEqual(_chips.Select(x => x.Kind)))
            OrderChanged?.Invoke(this, order);
    }

    private void CancelDrag()
    {
        if (_dragKind is { } kind && _dragging)
        {
            Border chip = _chips.First(x => x.Kind == kind).Chip;
            chip.Opacity = RestOpacity(chip.Tag is true);
        }
        _dragKind = null;
        _dragging = false;
        _panel.Children.Remove(_dropBar);
    }
}
