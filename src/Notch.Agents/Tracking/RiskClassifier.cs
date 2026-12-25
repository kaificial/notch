using System.Text.RegularExpressions;
using Notch.Core.Agents;

namespace Notch.Agents.Tracking;

/// <summary>
/// Points out the risky parts of a permission request: destructive or network commands, force pushes, writes outside
/// the session's folder. If there's any risk, Allow takes a second click ("Allow anyway"). It's a highlighter, not a
/// security boundary, so when in doubt it flags.
/// </summary>
public static partial class RiskClassifier
{
    public static IReadOnlyList<RiskSpan> Find(string toolName, string detail, string cwd)
    {
        ArgumentNullException.ThrowIfNull(toolName);
        ArgumentNullException.ThrowIfNull(detail);
        if (detail.Length == 0)
        {
            return [];
        }

        return toolName switch
        {
            "Bash" or "PowerShell" => Merge(CommandRisk().Matches(detail).Select(m => new RiskSpan(m.Index, m.Length))),
            "Edit" or "MultiEdit" or "Write" or "NotebookEdit" => IsOutside(detail, cwd) ? [new RiskSpan(0, detail.Length)] : [],
            _ => [],
        };
    }

    /// <summary>
    /// True if <paramref name="path"/> isn't inside <paramref name="cwd"/> (or we can't work out one of them).
    /// </summary>
    internal static bool IsOutside(string path, string cwd)
    {
        if (string.IsNullOrWhiteSpace(cwd))
        {
            return false; // nothing to compare with, so don't cry wolf
        }

        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cwd)) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(cwd, path));
            return !full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true;
        }
    }

    private static List<RiskSpan> Merge(IEnumerable<RiskSpan> spans)
    {
        var merged = new List<RiskSpan>();
        foreach (var span in spans.OrderBy(s => s.Start))
        {
            if (merged.Count > 0 && span.Start <= merged[^1].Start + merged[^1].Length + 1) // touching, or one space apart
            {
                var last = merged[^1];
                var end = Math.Max(last.Start + last.Length, span.Start + span.Length);
                merged[^1] = new RiskSpan(last.Start, end - last.Start);
            }
            else
            {
                merged.Add(span);
            }
        }

        return merged;
    }

    [GeneratedRegex(
        """
        (?<![\w-])(?:rm|rmdir|rd|del|erase|Remove-Item|ri|mkfs|shred|sudo|runas|shutdown|Stop-Computer|Restart-Computer)(?![\w:-])
        | (?<![\w-])format\s+[a-z]:
        | (?<![\w-])git\s+push(?![\w-])
        | --force(?:-with-lease)?(?![\w-])
        | (?<![\w-])reset\s+--hard(?![\w-])
        | (?<![\w-])clean\s+-\w*f\w*
        | (?<![\w-])(?:curl|wget|iwr|irm|Invoke-WebRequest|Invoke-RestMethod|Start-BitsTransfer)(?![\w-])
        | \|\s*(?:sh|bash|zsh|pwsh|powershell|iex|Invoke-Expression|cmd)(?![\w-])
        | (?<![\w-])reg\s+delete(?![\w-])
        | (?<![\w-])dd\s+if=
        | (?<![\w-])chmod\s+-R(?![\w-])
        """,
        RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex CommandRisk();
}
