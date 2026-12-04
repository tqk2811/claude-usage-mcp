using System.Windows;
using System.Windows.Controls;
using ClaudeUsageTray.Config;
using ClaudeUsageTray.Config.Models;
using ClaudeUsageTray.Localization;
using ClaudeUsageTray.Tray.Enums;

namespace ClaudeUsageTray.UI.Controls;

/// <summary>Settings of one tray icon (visibility, thresholds, colors); every change is saved and applied live.</summary>
public partial class IconSettingsPanel : UserControl
{
    private AppConfig? _config;
    private UsageIconKind _kind;
    private bool _loading;

    public IconSettingsPanel()
    {
        InitializeComponent();
    }

    /// <summary>Raised after a change was saved (or failed to save, with the exception).</summary>
    public event EventHandler<Exception?>? Saved;

    /// <param name="visibleKey">Resource key of the label next to the visibility toggle; <c>null</c> = <c>ShowIcon</c>.</param>
    public void Bind(AppConfig config, UsageIconKind kind, string titleKey, string? visibleKey = null)
    {
        _config = config;
        _kind = kind;
        BindText(TitleText, titleKey);
        if (visibleKey is not null)
            BindText(VisibleText, visibleKey);
        Reload();
    }

    private static void BindText(TextBlock target, string key)
        => target.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding($"[{key}]")
        {
            Source = LocalizationManager.Instance,
            Mode = System.Windows.Data.BindingMode.OneWay,
        });

    public void Reload()
    {
        IconSettings s = Current;
        _loading = true;
        VisibleToggle.IsChecked = s.Visible;
        LowBox.Value = s.LowThreshold;
        HighBox.Value = s.HighThreshold;
        LowColorBox.Color = s.LowColor;
        MidColorBox.Color = s.MidColor;
        HighColorBox.Color = s.HighColor;
        BackgroundColorBox.Color = s.BackgroundColor;
        _loading = false;
    }

    private IconSettings Current => Get(_config!.Current);

    private IconSettings Get(ConfigData c) => _kind switch
    {
        UsageIconKind.Session => c.Session,
        UsageIconKind.Fable => c.Fable,
        _ => c.Weekly,
    };

    private void OnVisibleClick(object sender, RoutedEventArgs e)
        => Change(s => s with { Visible = VisibleToggle.IsChecked == true });

    private void OnThresholdChanged(object sender, RoutedEventArgs e)
    {
        if (LowBox.Value is not double low || HighBox.Value is not double high)
            return;
        Change(s => s with { LowThreshold = (int)Math.Round(low), HighThreshold = (int)Math.Round(high) });
    }

    private void OnColorChanged(object? sender, EventArgs e) => Change(s => s with
    {
        LowColor = LowColorBox.Color,
        MidColor = MidColorBox.Color,
        HighColor = HighColorBox.Color,
        BackgroundColor = BackgroundColorBox.Color,
    });

    /// <summary>Back to this icon's default thresholds and colors; visibility is kept.</summary>
    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        LocalizationManager loc = LocalizationManager.Instance;
        MessageBoxResult answer = MessageBox.Show(Window.GetWindow(this), loc["ResetColorsConfirm"], TitleText.Text,
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes)
            ResetToDefaults();
    }

    private void ResetToDefaults() => Change(s =>
    {
        IconSettings defaults = _kind switch
        {
            UsageIconKind.Session => new IconSettings(),
            UsageIconKind.Fable => IconSettings.CreateFableDefault(),
            _ => IconSettings.CreateWeeklyDefault(),
        };
        return defaults with { Visible = s.Visible };
    });

    private bool AnyOtherVisible(ConfigData c)
        => (_kind != UsageIconKind.Session && c.Session.Visible)
            || (_kind != UsageIconKind.Weekly && c.Weekly.Visible)
            || (_kind != UsageIconKind.Fable && c.Fable.Visible);

    private void Change(Func<IconSettings, IconSettings> change)
    {
        if (_loading || _config is null)
            return;
        Exception? error = null;
        try
        {
            _config.Update(c =>
            {
                IconSettings next = change(Get(c));
                // At least one icon stays shown, otherwise the tray app may have nothing to click.
                if (!next.Visible && !AnyOtherVisible(c))
                    next = next with { Visible = true };
                return _kind switch
                {
                    UsageIconKind.Session => c with { Session = next },
                    UsageIconKind.Weekly => c with { Weekly = next },
                    _ => c with { Fable = next },
                };
            });
        }
        catch (Exception ex)
        {
            error = ex;
        }
        Reload(); // the config may have clamped the values (e.g. high below low)
        Saved?.Invoke(this, error);
    }
}
