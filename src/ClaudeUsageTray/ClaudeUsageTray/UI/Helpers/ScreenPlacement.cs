using System.Windows;

namespace ClaudeUsageTray.UI.Helpers;

/// <summary>
/// Pure geometry that keeps the task monitor on a real monitor. Every rectangle is in the same unit (the window uses
/// physical device pixels of the virtual screen); <c>workAreas</c> are the work areas of the monitors that exist now.
/// </summary>
public static class ScreenPlacement
{
    /// <summary>
    /// The window counts as reachable when a strip at its top (<paramref name="band"/> tall, inset by
    /// <paramref name="inset"/> on both sides) overlaps some work area; that strip is where the user grabs it.
    /// </summary>
    public static bool IsVisible(Rect window, IReadOnlyList<Rect> workAreas, double band, double inset)
    {
        if (window.IsEmpty)
            return false;
        double side = Math.Min(Math.Max(inset, 0), window.Width / 4);
        Rect probe = new(window.Left + side, window.Top, Math.Max(window.Width - 2 * side, 1), Math.Max(Math.Min(band, window.Height), 1));
        foreach (Rect work in workAreas)
        {
            Rect overlap = Rect.Intersect(probe, work);
            if (!overlap.IsEmpty && overlap.Width > 0 && overlap.Height > 0)
                return true;
        }
        return false;
    }

    /// <summary>Work area closest to the centre of <paramref name="window"/> (the one containing it wins).</summary>
    public static Rect Nearest(Rect window, IReadOnlyList<Rect> workAreas)
    {
        if (workAreas.Count == 0)
            throw new ArgumentException("No monitor.", nameof(workAreas));
        Point centre = new(window.Left + window.Width / 2, window.Top + window.Height / 2);
        Rect best = workAreas[0];
        double bestDistance = double.MaxValue;
        foreach (Rect work in workAreas)
        {
            double dx = Math.Max(Math.Max(work.Left - centre.X, centre.X - work.Right), 0);
            double dy = Math.Max(Math.Max(work.Top - centre.Y, centre.Y - work.Bottom), 0);
            double distance = dx * dx + dy * dy;
            if (distance < bestDistance)
            {
                best = work;
                bestDistance = distance;
            }
        }
        return best;
    }

    /// <summary>Same size when it fits (otherwise shrunk to the work area), position clamped inside <paramref name="work"/>.</summary>
    public static Rect FitInto(Rect window, Rect work)
    {
        double width = Math.Min(window.Width, work.Width), height = Math.Min(window.Height, work.Height);
        double left = Math.Clamp(window.Left, work.Left, work.Right - width);
        double top = Math.Clamp(window.Top, work.Top, work.Bottom - height);
        return new Rect(left, top, width, height);
    }

    /// <summary>
    /// Where the window should be, or null to leave it: back at <paramref name="preferred"/> (the user's last own
    /// placement) when that is reachable again, unchanged when <paramref name="current"/> is reachable, otherwise
    /// fitted into the nearest work area.
    /// </summary>
    public static Rect? Target(Rect current, Rect preferred, IReadOnlyList<Rect> workAreas, double band, double inset)
    {
        if (workAreas.Count == 0)
            return null;
        if (!preferred.IsEmpty && IsVisible(preferred, workAreas, band, inset))
            return preferred == current ? null : preferred;
        if (IsVisible(current, workAreas, band, inset))
            return null;
        return FitInto(current, Nearest(current, workAreas));
    }
}
