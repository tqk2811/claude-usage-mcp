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
/// the grip at its start (a bar marks where it will land) or moved with Alt+Left/Alt+Right while focused.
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
        string labelKey = kind switch
        {
            UsageIconKind.Session => "LabelSession",
            UsageIconKind.Fable => "LabelFable",
            _ => "LabelWeekly",
        };
        Border grip = new()
        {
            Child = new SymbolIcon { Symbol = SymbolRegular.ReOrderDotsVertical24, FontSize = 16 },
            Margin = new Thickness(0, 0, 6, 0),
            Cursor = Cursors.SizeWE,
            Background = Brushes.Transparent, // hit-testable between the dots
            VerticalAlignment = VerticalAlignment.Center,
        };
        grip.MouseLeftButtonDown += (_, e) => OnGripDown(kind, grip, e);
        grip.MouseMove += (_, e) => OnGripMove(e);
        grip.MouseLeftButtonUp += (_, e) => OnGripUp(grip, e);
        grip.LostMouseCapture += (_, _) => CancelDrag();

        TextBlock label = new() { VerticalAlignment = VerticalAlignment.Center };
        label.SetBinding(TextBlock.TextProperty, new Binding($"[{labelKey}]")
        {
            Source = LocalizationManager.Instance,
            Mode = BindingMode.OneWay,
        });
        Border chip = new()
        {
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { grip, label } },
            Padding = new Thickness(8, 4, 12, 4),
            Margin = new Thickness(0, 0, 8, 0),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Opacity = RestOpacity(shown),
            Tag = shown,
            Focusable = true,
            ToolTip = LocalizationManager.Instance.Format("IconOrderChipTip", index + 1, count),
        };
        chip.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
        chip.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        AutomationProperties.SetName(chip, $"{LocalizationManager.Instance[labelKey]}, {index + 1}/{count}");
        AutomationProperties.SetHelpText(chip, LocalizationManager.Instance["IconOrderKeyboardHint"]);
        chip.KeyDown += (_, e) => OnChipKeyDown(kind, e);
        chip.MouseLeftButtonDown += (_, _) => chip.Focus();
        return chip;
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

    private void OnGripDown(UsageIconKind kind, UIElement grip, MouseButtonEventArgs e)
    {
        _dragKind = kind;
        _dragStart = e.GetPosition(_panel);
        _dragging = false;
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
        // Insertion index = number of chips whose middle is left of the pointer.
        _dropIndex = _chips.Count(x => x.Chip.TranslatePoint(new Point(x.Chip.ActualWidth / 2, 0), _panel).X < p.X);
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
