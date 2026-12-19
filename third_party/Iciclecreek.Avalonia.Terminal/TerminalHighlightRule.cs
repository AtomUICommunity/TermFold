using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia.Media;

namespace Iciclecreek.Terminal
{
    /// <summary>A column span on one terminal row that should receive a translucent highlight.</summary>
    public readonly record struct TerminalHighlightSpan(int StartColumn, int Length, Color Color)
    {
        public int EndColumn => StartColumn + Length;
    }

    /// <summary>
    /// A compiled keyword/regex rule that highlights matches in the visible viewport. Parsing and
    /// matching are pure and guarded by a 20 ms regex timeout so a bad pattern can never stall a frame.
    /// </summary>
    public sealed class TerminalHighlightRule
    {
        public const int MaxPatternLength = 512;
        public static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(20);

        public string Pattern { get; }
        public string ColorSpec { get; }
        public Color Color { get; }
        public Regex Expression { get; }

        private TerminalHighlightRule(string pattern, string colorSpec, Color color, Regex expression)
        {
            Pattern = pattern;
            ColorSpec = colorSpec;
            Color = color;
            Expression = expression;
        }

        public static bool TryCreate(string? pattern, string? colorSpec, out TerminalHighlightRule? rule)
        {
            rule = null;
            if (string.IsNullOrWhiteSpace(pattern) || pattern.Length > MaxPatternLength) return false;
            if (!TerminalHighlightColors.TryResolve(colorSpec, out var color)) return false;
            try
            {
                var expression = new Regex(pattern, RegexOptions.CultureInvariant, MatchTimeout);
                rule = new TerminalHighlightRule(pattern, colorSpec ?? "", color, expression);
                return true;
            }
            catch (ArgumentException) { return false; }
        }

        /// <summary>Matches on one line, catching regex timeouts and returning spans ordered by column.</summary>
        public IReadOnlyList<(int StartColumn, int Length)> Match(string? line)
        {
            if (string.IsNullOrEmpty(line)) return Array.Empty<(int, int)>();
            try
            {
                var matches = Expression.Matches(line);
                var spans = new List<(int StartColumn, int Length)>();
                foreach (Match match in matches)
                {
                    if (!match.Success || match.Length <= 0) continue;
                    spans.Add((match.Index, match.Length));
                    if (spans.Count >= 64) break;
                }
                return spans;
            }
            catch (RegexMatchTimeoutException) { return Array.Empty<(int, int)>(); }
        }

        /// <summary>
        /// Computes all spans for a line across rules and merges overlapping ones. Adjacent but
        /// non-overlapping matches stay separate so each keeps its own rounded highlight.
        /// </summary>
        public static IReadOnlyList<TerminalHighlightSpan> FindMatches(string? line, IReadOnlyList<TerminalHighlightRule>? rules)
        {
            if (string.IsNullOrEmpty(line) || rules is null || rules.Count == 0)
                return Array.Empty<TerminalHighlightSpan>();
            if (line.Length > 8192) return Array.Empty<TerminalHighlightSpan>();

            var raw = new List<(int Start, int Length, Color Color, int Order)>();
            var order = 0;
            foreach (var rule in rules)
            {
                if (rule is null) continue;
                foreach (var (start, length) in rule.Match(line))
                    raw.Add((Math.Clamp(start, 0, line.Length), Math.Min(length, line.Length - Math.Clamp(start, 0, line.Length)), rule.Color, order));
                order++;
            }
            if (raw.Count == 0) return Array.Empty<TerminalHighlightSpan>();

            raw.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start)
                : a.Order != b.Order ? a.Order.CompareTo(b.Order)
                : b.Length.CompareTo(a.Length));

            var merged = new List<TerminalHighlightSpan>();
            foreach (var item in raw)
            {
                if (item.Length <= 0) continue;
                if (merged.Count > 0)
                {
                    var last = merged[^1];
                    if (item.Start < last.EndColumn)
                    {
                        var end = Math.Max(last.EndColumn, item.Start + item.Length);
                        merged[^1] = last with { Length = end - last.StartColumn };
                        continue;
                    }
                }
                merged.Add(new TerminalHighlightSpan(item.Start, item.Length, item.Color));
            }
            return merged;
        }
    }

    /// <summary>Semantic and #RRGGBB colour resolution for trigger highlights.</summary>
    public static class TerminalHighlightColors
    {
        public static Color Resolve(string? spec, Color? fallback = null) =>
            TryResolve(spec, out var color) ? color : fallback ?? Colors.Transparent;

        public static bool TryResolve(string? spec, out Color color)
        {
            color = default;
            if (string.IsNullOrWhiteSpace(spec)) return false;
            var text = spec.Trim();
            switch (text.ToLowerInvariant())
            {
                case "error": color = Color.FromRgb(0xEF, 0x44, 0x44); return true;
                case "warning": color = Color.FromRgb(0xF5, 0x9E, 0x0B); return true;
                case "success": color = Color.FromRgb(0x22, 0xC5, 0x5E); return true;
                case "info": color = Color.FromRgb(0x3B, 0x82, 0xF6); return true;
            }
            if (text.Length == 7 && text[0] == '#' &&
                int.TryParse(text.AsSpan(1, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var r) &&
                int.TryParse(text.AsSpan(3, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var g) &&
                int.TryParse(text.AsSpan(5, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var b))
            {
                color = Color.FromRgb((byte)r, (byte)g, (byte)b);
                return true;
            }
            return false;
        }
    }
}
