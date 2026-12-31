using System.Text.RegularExpressions;

namespace TermFold.Desktop;

internal readonly record struct TerminalRegexMatch(int Line, int Column, int Length);

internal enum RegexSearchStatus { Complete, Invalid, TimedOut, LimitReached }

internal readonly record struct RegexSearchResult(IReadOnlyList<TerminalRegexMatch> Matches, RegexSearchStatus Status);

/// <summary>Pure regex search helper for the terminal find bar.</summary>
internal static class TerminalSearchPattern
{
    public static IReadOnlyList<TerminalRegexMatch> FindRegex(
        IReadOnlyList<string> lines, string pattern, bool caseSensitive, bool wholeWord, int maxHits = 1000)
        => Search(lines, pattern, caseSensitive, wholeWord, maxHits).Matches;

    internal static RegexSearchResult Search(IReadOnlyList<string> lines, string pattern, bool caseSensitive,
        bool wholeWord, int maxHits = 1000, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(pattern) || maxHits <= 0)
        {
            return new([], RegexSearchStatus.Complete);
        }
        var matches = new List<TerminalRegexMatch>();
        try
        {
            var expression = wholeWord ? $@"\b(?:{pattern})\b" : pattern;
            var options = RegexOptions.CultureInvariant | (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
            var regex = new Regex(expression, options, TimeSpan.FromMilliseconds(250));
            for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (Match match in regex.Matches(lines[lineIndex]))
                {
                    if (!match.Success) continue;
                    matches.Add(new TerminalRegexMatch(lineIndex, match.Index, match.Length));
                    if (matches.Count >= maxHits)
                    {
                        return new(matches, RegexSearchStatus.LimitReached);
                    }
                }
            }
            return new(matches, RegexSearchStatus.Complete);
        }
        catch (ArgumentException) { return new(matches, RegexSearchStatus.Invalid); }
        catch (RegexMatchTimeoutException) { return new(matches, RegexSearchStatus.TimedOut); }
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
