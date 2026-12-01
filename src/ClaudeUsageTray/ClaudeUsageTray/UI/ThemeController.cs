using System.Windows;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using ClaudeUsageTray.Config.Enums;

namespace ClaudeUsageTray.UI;

/// <summary>Applies <see cref="ThemeMode"/> to the app; <see cref="ThemeMode.System"/> keeps following Windows live.</summary>
public sealed class ThemeController
{
    private readonly Window _window;
    private bool _watching;

    public ThemeController(Window window)
    {
        _window = window;
    }

    public void Apply(ThemeMode mode)
    {
        // WPF-UI puts its Mica backdrop and background on Application.MainWindow, which is the first window created: the
        // task overlay when it opened first. On that layered window it paints a square opaque surface behind the rounded
        // card and hides the opacity, so point MainWindow at the settings window before applying.
        if (Application.Current is { } app && !ReferenceEquals(app.MainWindow, _window))
            app.MainWindow = _window;
        if (mode == ThemeMode.System)
        {
            ApplicationThemeManager.ApplySystemTheme();
            if (!_watching && PresentationSource.FromVisual(_window) is not null)
            {
                SystemThemeWatcher.Watch(_window, WindowBackdropType.Mica, true);
                _watching = true;
            }
            return;
        }

        Detach();
        ApplicationThemeManager.Apply(
            mode == ThemeMode.Dark ? ApplicationTheme.Dark : ApplicationTheme.Light, WindowBackdropType.Mica, true);
    }

    /// <summary>Stops following Windows theme changes (the watcher keeps a static reference to the window).</summary>
    public void Detach()
    {
        if (!_watching)
            return;
        SystemThemeWatcher.UnWatch(_window);
        _watching = false;
    }
}
