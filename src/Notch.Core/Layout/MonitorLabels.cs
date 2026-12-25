using System.Globalization;

namespace Notch.Core.Layout;

/// <summary>Names monitors for the settings picker, so you can tell them apart. Pure.</summary>
public static class MonitorLabels
{
    /// <summary>
    /// "LG ULTRAGEAR (1920 × 1080)" for each monitor, in the order you gave them. If two would read the same, they also
    /// say where they are on the desktop: "…, 1st from left".
    /// </summary>
    public static IReadOnlyList<string> For(IReadOnlyList<(string Name, PixelRect Bounds)> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        var labels = monitors
            .Select(m => string.Create(CultureInfo.InvariantCulture, $"{m.Name} ({m.Bounds.Width} × {m.Bounds.Height})"))
            .ToArray();
        var twins = labels.GroupBy(l => l, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        if (twins.Count == 0)
        {
            return labels;
        }

        var order = Enumerable.Range(0, monitors.Count).OrderBy(i => monitors[i].Bounds.X).ThenBy(i => monitors[i].Bounds.Y).ToList();
        return [.. labels.Select((label, i) => twins.Contains(label) ? $"{label}, {Ordinal(order.IndexOf(i) + 1)} from left" : label)];
    }

    private static string Ordinal(int n) => n switch
    {
        1 => "1st",
        2 => "2nd",
        3 => "3rd",
        _ => string.Create(CultureInfo.InvariantCulture, $"{n}th"),
    };
}
