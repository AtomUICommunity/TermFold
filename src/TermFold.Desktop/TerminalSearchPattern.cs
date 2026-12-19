using System.Text.RegularExpressions;

namespace TermFold.Desktop;

internal readonly record struct TerminalRegexMatch(int Line, int Column, int Length);

/// <summary>Pure regex search helper for the terminal find bar.</summary>
internal static class TerminalSearchPattern
{
    public static IReadOnlyList<TerminalRegexMatch> FindRegex(
        IReadOnlyList<string> lines, string pattern, bool caseSensitive, bool wholeWord, int maxHits = 1000)
    {
        if (string.IsNullOrEmpty(pattern) || maxHits <= 0) return [];
        try
        {
            var expression = wholeWord ? $@"\b(?:{pattern})\b" : pattern;
            var options = RegexOptions.CultureInvariant | (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
            var regex = new Regex(expression, options, TimeSpan.FromMilliseconds(250));
            var matches = new List<TerminalRegexMatch>();
            for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++)
            {
                foreach (Match match in regex.Matches(lines[lineIndex]))
                {
                    if (!match.Success) continue;
                    matches.Add(new TerminalRegexMatch(lineIndex, match.Index, match.Length));
                    if (matches.Count >= maxHits) return matches;
                }
            }
            return matches;
        }
        catch (ArgumentException) { return []; }
        catch (RegexMatchTimeoutException) { return []; }
    }

    public static bool IsValidPattern(string pattern, bool caseSensitive, bool wholeWord)
    {
        try
        {
            var expression = wholeWord ? $@"\b(?:{pattern})\b" : pattern;
            var options = RegexOptions.CultureInvariant | (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
            _ = new Regex(expression, options, TimeSpan.FromMilliseconds(250));
            return true;
        }
        catch (ArgumentException) { return false; }
    }
}
