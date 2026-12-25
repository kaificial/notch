namespace Notch.Core.Dots;

/// <summary>
/// Colour maths for the bevelled surfaces. The primary button is the accent sunk into the card colour, deep enough that
/// you can still read light text on it (≥ 4.5:1), with a brighter accent edge.
/// </summary>
public static class AccentTint
{
    /// <summary>
    /// A straight mix in sRGB: <paramref name="amount"/> = 1 gives <paramref name="top"/>, 0 gives
    /// <paramref name="bottom"/>.
    /// </summary>
    public static (byte R, byte G, byte B) Mix((byte R, byte G, byte B) top, (byte R, byte G, byte B) bottom, double amount)
    {
        var t = Math.Clamp(amount, 0, 1);
        return (Lerp(bottom.R, top.R, t), Lerp(bottom.G, top.G, t), Lerp(bottom.B, top.B, t));

        static byte Lerp(byte a, byte b, double t) => (byte)Math.Round(a + ((b - a) * t));
    }

    /// <summary>The WCAG 2 contrast ratio between two solid colours (1 to 21).</summary>
    public static double Contrast((byte R, byte G, byte B) a, (byte R, byte G, byte B) b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>
    /// The primary button's fill: <paramref name="accent"/> mixed into <paramref name="card"/> at
    /// <paramref name="preferred"/>, then taken down step by step until <paramref name="text"/> on it reaches
    /// <paramref name="minContrast"/>.
    /// </summary>
    public static (byte R, byte G, byte B) Deep(
        (byte R, byte G, byte B) accent,
        (byte R, byte G, byte B) card,
        (byte R, byte G, byte B) text,
        double preferred = 0.55,
        double minContrast = 4.5)
    {
        for (var amount = Math.Clamp(preferred, 0, 1); amount > 0; amount -= 0.02)
        {
            var fill = Mix(accent, card, amount);
            if (Contrast(fill, text) >= minContrast)
            {
                return fill;
            }
        }

        return card;
    }

    private static double Luminance((byte R, byte G, byte B) c) =>
        (0.2126 * Channel(c.R)) + (0.7152 * Channel(c.G)) + (0.0722 * Channel(c.B));

    private static double Channel(byte v)
    {
        var s = v / 255.0;
        return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }
}
