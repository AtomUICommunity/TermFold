using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Iciclecreek.Terminal
{
    /// <summary>
    /// Finds the file path written under a cell. Text only: whether a candidate is a real file is the
    /// host's answer (<see cref="TerminalView.PathLinkResolver"/>), so a wrong guess never becomes a link.
    /// </summary>
    internal static partial class PathLinkScanner
    {
        /// <summary>How many hard-broken rows a path is followed across, in each direction.</summary>
        private const int MaxJoinedRows = 2;

        /// <summary>One logical line: its text and the cell each character came from.</summary>
        internal sealed record Row(int FirstLine, int LastLine, string Text, List<(int Line, int Col)> Map);

        [GeneratedRegex(@"file://|(?<![A-Za-z0-9])[A-Za-z]:[\\/]", RegexOptions.IgnoreCase)]
        private static partial Regex AbsoluteStart { get; }

        /// <param name="row">The logical line holding the cell.</param>
        /// <param name="hit">Index into the row's text of the character under the pointer.</param>
        /// <param name="cols">Grid width; only a row reaching past its middle can have been broken by wrapping.</param>
        /// <param name="rowAt">The logical line containing a buffer line, or null outside the buffer.</param>
        /// <param name="resolve">The host's resolver: the link target for a candidate, or null.</param>
        internal static (string Target, List<(int Line, int StartCol, int EndCol)> Segments)? Find(
            Row row, int hit, int cols, Func<int, Row?> rowAt, Func<string, string?> resolve)
        {
            if (hit < 0 || hit >= row.Text.Length || !IsPathChar(row.Text[hit]))
                return null;

            int start = hit, end = hit + 1;
            while (start > 0 && IsPathChar(row.Text[start - 1])) start--;
            while (end < row.Text.Length && IsPathChar(row.Text[end])) end++;

            // Full-screen programs wrap long paths themselves, with a real line break and an indent, so the
            // buffer has no wrap flag to follow. The pieces are joined on trial and kept only if they resolve.
            var before = new List<(Row Row, int Start, int End)>();
            var after = new List<(Row Row, int Start, int End)>();
            var edge = (Row: row, Start: start, End: end);
            while (before.Count < MaxJoinedRows && edge.Start == ContentStart(edge.Row) &&
                   rowAt(edge.Row.FirstLine - 1) is { } previous)
            {
                var tail = ContentEnd(previous);
                var head = tail;
                while (head > 0 && IsPathChar(previous.Text[head - 1])) head--;
                if (head == tail || !ReachesRight(previous, cols)) break;
                edge = (previous, head, tail);
                before.Insert(0, edge);
            }

            edge = (row, start, end);
            while (after.Count < MaxJoinedRows && edge.End == ContentEnd(edge.Row) && ReachesRight(edge.Row, cols) &&
                   rowAt(edge.Row.LastLine + 1) is { } next)
            {
                var head = ContentStart(next);
                var tail = head;
                while (tail < next.Text.Length && IsPathChar(next.Text[tail])) tail++;
                if (head == tail) break;
                edge = (next, head, tail);
                after.Add(edge);
            }

            // Longest first: the start of a broken path is often an existing folder by itself.
            for (var joined = before.Count + after.Count; joined >= 0; joined--)
            {
                for (var up = Math.Min(joined, before.Count); up >= 0 && joined - up <= after.Count; up--)
                {
                    var text = new StringBuilder();
                    var map = new List<(int Line, int Col)>();
                    void Append((Row Row, int Start, int End) piece)
                    {
                        text.Append(piece.Row.Text, piece.Start, piece.End - piece.Start);
                        map.AddRange(piece.Row.Map.GetRange(piece.Start, piece.End - piece.Start));
                    }

                    for (var i = before.Count - up; i < before.Count; i++) Append(before[i]);
                    var at = text.Length + hit - start;
                    Append((row, start, end));
                    for (var i = 0; i < joined - up; i++) Append(after[i]);

                    if (Trim(text.ToString(), at) is not { } range) continue;
                    if (resolve(text.ToString(range.Start, range.Length)) is not { Length: > 0 } target) continue;
                    return (target, Segments(map, range.Start, range.Length));
                }
            }

            return null;
        }

        /// <summary>Drops what surrounds a path in prose; null when the pointer was on the dropped part.</summary>
        private static (int Start, int Length)? Trim(string text, int at)
        {
            var start = 0;
            foreach (Match match in AbsoluteStart.Matches(text))
            {
                if (match.Index > at) break;
                start = match.Index;
                // The drive inside "file:///C:/..." belongs to that URI.
                if (match.Length == "file://".Length) break;
            }

            while (start < text.Length && text[start] is '(' or '[' or '{' or '@') start++;
            var end = text.Length;
            while (end > start && (text[end - 1] is '.' or ':' or '!' || IsUnopened(text.AsSpan(start, end - start)))) end--;
            return at >= start && at < end ? (start, end - start) : null;
        }

        /// <summary>Whether the text ends in a closing bracket it never opened, as in "(see src/a.cs)".</summary>
        private static bool IsUnopened(ReadOnlySpan<char> text)
        {
            var close = text[^1];
            var open = close switch { ')' => '(', ']' => '[', '}' => '{', _ => '\0' };
            return open != '\0' && text.Count(open) < text.Count(close);
        }

        private static List<(int Line, int StartCol, int EndCol)> Segments(List<(int Line, int Col)> map, int start, int length)
        {
            var segments = new List<(int Line, int StartCol, int EndCol)>();
            for (var i = start; i < start + length; i++)
            {
                var (line, col) = map[i];
                if (segments.Count > 0 && segments[^1].Line == line)
                    segments[^1] = (line, segments[^1].StartCol, Math.Max(segments[^1].EndCol, col));
                else
                    segments.Add((line, col, col));
            }
            return segments;
        }

        /// <summary>
        /// Blanks, quotes and list punctuation end a path. Outside ASCII only letters, digits and marks
        /// belong to one, which stops at full-width punctuation and box drawing but keeps CJK folder names.
        /// </summary>
        private static bool IsPathChar(char c) => c < 0x80
            ? c > ' ' && c != 0x7f && !"\"'`<>|*?,;=".Contains(c)
            : char.IsLetterOrDigit(c) || char.IsSurrogate(c) ||
              char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark
                  or System.Globalization.UnicodeCategory.SpacingCombiningMark;

        private static int ContentStart(Row row)
        {
            var i = 0;
            while (i < row.Text.Length && IsBlank(row.Text[i])) i++;
            return i;
        }

        private static int ContentEnd(Row row)
        {
            var i = row.Text.Length;
            while (i > 0 && IsBlank(row.Text[i - 1])) i--;
            return i;
        }

        private static bool IsBlank(char c) => c is ' ' or '\0' or '\u00a0';

        private static bool ReachesRight(Row row, int cols) =>
            ContentEnd(row) is > 0 and var end && row.Map[end - 1].Col >= cols / 2;
    }
}
