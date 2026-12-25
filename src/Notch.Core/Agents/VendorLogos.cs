using System.Globalization;
using System.Numerics;

namespace Notch.Core.Agents;

/// <summary>
/// One piece of a logo outline: M move, L line, C cubic curve (A and B are its control points), Z close.
/// </summary>
public readonly record struct LogoSegment(char Kind, Vector2 To, Vector2 A = default, Vector2 B = default);

/// <summary>
/// A vendor's logo, split up so it can act as a character: the silhouette, plus the two details inside it that move by
/// themselves (Grok's two slots are its eyes, Codex's are the prompt's chevron and cursor). The outlines are absolute
/// SVG path data in the logo file's own 24-unit space, and <see cref="Cells"/> fits them to the mascot's box.
/// </summary>
/// <param name="Min">The silhouette's top left, in logo units.</param>
/// <param name="Size">The silhouette's width and height (both logos are as wide as they are tall).</param>
public sealed record VendorLogo(AgentVendor Vendor, string Body, string Left, string Right, Vector2 Min, float Size)
{
    /// <summary>
    /// An outline in mascot cells. The silhouette is <see cref="VendorLogos.Rows"/> cells tall and centred in the 12 ×
    /// 8 box, which leaves two cells on each side for the mood props.
    /// </summary>
    public IReadOnlyList<LogoSegment> Cells(string path)
    {
        var scale = VendorLogos.Rows / Size;
        var origin = new Vector2((VendorLogos.Cols - VendorLogos.Rows) / 2f, 0);
        return [.. VendorLogos.Parse(path).Select(s => new LogoSegment(s.Kind, Fit(s.To), Fit(s.A), Fit(s.B)))];

        Vector2 Fit(Vector2 p) => origin + ((p - Min) * scale);
    }
}

/// <summary>
/// The Codex and Grok logos that take the mascot's slot on the notch, from src/Notch.App/Assets/agents/*.svg. Claude
/// has its own mascot, so it isn't in here. This is just data, and the App draws and moves it.
/// </summary>
public static class VendorLogos
{
    public const int Cols = 12;
    public const int Rows = 8;

    /// <summary>The cloud with the terminal prompt inside it: left is the chevron, right is the cursor.</summary>
    public static readonly VendorLogo Codex = new(
        AgentVendor.Codex,
        Body: "M9.06,3.34 C9.79,3.05 10.57,2.94 11.35,3.03 C12.35,3.15 13.24,3.57 14.02,4.31 "
            + "C14.03,4.32 14.05,4.32 14.06,4.33 C14.07,4.33 14.09,4.33 14.1,4.33 C15.12,4.07 16.19,4.16 17.15,4.6 "
            + "L17.2,4.63 L17.31,4.68 C18.31,5.19 19.09,6.04 19.5,7.08 C19.71,7.59 19.81,8.12 19.81,8.68 "
            + "C19.83,9.09 19.78,9.5 19.68,9.9 C19.67,9.94 19.68,9.98 19.71,10.01 "
            + "C20.3,10.62 20.7,11.34 20.89,12.18 C21.18,13.61 20.89,14.89 20.01,16.04 L19.87,16.2 "
            + "C19.29,16.87 18.52,17.35 17.67,17.59 C17.63,17.6 17.6,17.63 17.59,17.67 "
            + "C17.4,18.22 17.21,18.69 16.85,19.16 C15.95,20.35 14.63,21.01 13.14,21 "
            + "C11.95,20.99 10.9,20.56 9.98,19.7 C9.95,19.67 9.91,19.66 9.88,19.67 C9.49,19.8 9.1,19.82 8.67,19.81 "
            + "C8,19.81 7.33,19.65 6.73,19.35 C6.09,19.03 5.54,18.57 5.12,18.01 C4.96,17.81 4.81,17.62 4.7,17.39 "
            + "C4.55,17.09 4.43,16.76 4.33,16.43 C4.13,15.68 4.13,14.89 4.32,14.14 "
            + "C4.32,14.12 4.33,14.1 4.32,14.08 C4.32,14.06 4.31,14.04 4.3,14.03 C3.84,13.56 3.48,13 3.26,12.38 "
            + "C3.12,12 3.03,11.6 3.01,11.19 C2.98,10.65 3.02,10.11 3.15,9.59 C3.49,8.48 4.14,7.6 5.09,6.97 "
            + "C5.3,6.83 5.5,6.72 5.69,6.64 C5.9,6.55 6.11,6.48 6.33,6.41 C6.36,6.4 6.39,6.38 6.4,6.35 "
            + "C6.56,5.76 6.84,5.21 7.23,4.73 C7.71,4.12 8.34,3.64 9.06,3.34 Z",
        Left: "M8.46,9.23 C8.35,9.04 8.14,8.93 7.92,8.93 C7.7,8.93 7.49,9.05 7.38,9.24 "
            + "C7.26,9.43 7.25,9.66 7.36,9.86 L8.63,12.09 L7.36,14.22 C7.21,14.52 7.32,14.89 7.61,15.06 "
            + "C7.9,15.23 8.27,15.15 8.46,14.87 L9.91,12.42 C10.03,12.22 10.03,11.97 9.92,11.78 L8.46,9.23 Z",
        Right: "M12.55,13.91 C12.21,13.93 11.95,14.21 11.95,14.54 C11.95,14.88 12.21,15.16 12.55,15.18 L16.18,15.18 "
            + "L16.22,15.18 C16.57,15.18 16.85,14.9 16.86,14.54 C16.85,14.19 16.57,13.91 16.22,13.91 L16.18,13.91 "
            + "L12.55,13.91 Z",
        Min: new(3, 3),
        Size: 18);

    /// <summary>The ball, with its two slanted eyes at the upper right.</summary>
    public static readonly VendorLogo Grok = new(
        AgentVendor.Grok,
        Body: "M21.68,8.36 C22.18,9.71 22.4,11.16 22.32,12.6 C22.24,13.95 21.89,15.28 21.3,16.5 "
            + "C19.29,20.67 14.71,23 10.14,22.17 C9.06,21.97 8.02,21.6 7.05,21.07 "
            + "C6.01,20.51 5.07,19.76 4.28,18.87 C3.44,17.93 2.77,16.82 2.33,15.64 C1.82,14.29 1.6,12.84 1.68,11.4 "
            + "C1.76,10.05 2.11,8.72 2.69,7.5 C4.71,3.33 9.29,1 13.86,1.83 C14.94,2.03 15.98,2.4 16.95,2.93 "
            + "C17.99,3.49 18.93,4.24 19.72,5.13 C20.56,6.07 21.23,7.18 21.68,8.36 Z",
        Left: "M12.01,6.14 L12.31,6.14 L12.6,6.2 L12.87,6.31 L13.11,6.49 L13.31,6.71 L13.49,6.94 L13.66,7.18 "
            + "L13.84,7.42 L14.01,7.67 L14.18,7.91 L14.34,8.16 L14.51,8.4 L14.67,8.65 L14.83,8.9 L14.99,9.15 "
            + "L15.12,9.42 L15.21,9.7 L15.22,10 L15.17,10.29 L15.05,10.56 L14.87,10.8 L14.64,10.98 L14.37,11.11 "
            + "L14.08,11.17 L13.79,11.16 L13.5,11.09 L13.23,10.95 L13,10.77 L12.82,10.54 L12.66,10.29 L12.5,10.04 "
            + "L12.33,9.79 L12.17,9.54 L12,9.3 L11.84,9.05 L11.67,8.81 L11.49,8.56 L11.32,8.32 L11.15,8.08 "
            + "L10.98,7.84 L10.87,7.57 L10.84,7.27 L10.89,6.98 L11.02,6.71 L11.21,6.49 L11.45,6.31 L11.72,6.2 Z",
        Right: "M16.39,4.05 L16.65,4.08 L16.91,4.16 L17.16,4.27 L17.39,4.41 L17.6,4.58 L17.79,4.76 L17.97,4.97 "
            + "L18.14,5.17 L18.31,5.39 L18.48,5.6 L18.63,5.82 L18.79,6.04 L18.93,6.27 L19.08,6.5 L19.21,6.73 "
            + "L19.35,6.96 L19.47,7.2 L19.59,7.44 L19.68,7.7 L19.74,7.96 L19.73,8.23 L19.66,8.49 L19.49,8.69 "
            + "L19.24,8.79 L18.97,8.77 L18.72,8.67 L18.49,8.53 L18.29,8.35 L18.12,8.14 L17.97,7.92 L17.85,7.68 "
            + "L17.72,7.44 L17.58,7.21 L17.44,6.98 L17.3,6.75 L17.15,6.52 L17,6.3 L16.84,6.08 L16.68,5.87 "
            + "L16.51,5.66 L16.34,5.45 L16.16,5.25 L16,5.03 L15.88,4.78 L15.84,4.52 L15.91,4.26 L16.12,4.1 Z",
        Min: new(1.665f, 1.667f),
        Size: 20.67f);

    /// <summary>A vendor's logo character, or null for Claude (who keeps the mascot).</summary>
    public static VendorLogo? For(AgentVendor vendor) => vendor switch
    {
        AgentVendor.Codex => Codex,
        AgentVendor.Grok => Grok,
        _ => null,
    };

    /// <summary>
    /// Reads absolute M / L / C / Z path data, with every command letter written out ("M1,2 C3,4 5,6 7,8 Z").
    /// </summary>
    public static IReadOnlyList<LogoSegment> Parse(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var segments = new List<LogoSegment>();
        for (var i = 0; i < path.Length;)
        {
            var kind = path[i++];
            var end = path.AsSpan(i).IndexOfAnyInRange('A', 'Z');
            end = end < 0 ? path.Length : i + end;
            var n = path[i..end].Split([' ', ','], StringSplitOptions.RemoveEmptyEntries)
                .Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
            i = end;
            segments.Add((kind, n.Length) switch
            {
                ('M' or 'L', 2) => new LogoSegment(kind, new(n[0], n[1])),
                ('C', 6) => new LogoSegment(kind, new(n[4], n[5]), new(n[0], n[1]), new(n[2], n[3])),
                ('Z', 0) => new LogoSegment(kind, default),
                _ => throw new FormatException($"Unsupported path command '{kind}' with {n.Length} numbers."),
            });
        }

        return segments;
    }
}
