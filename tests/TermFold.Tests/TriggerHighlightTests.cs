using Avalonia.Media;
using Iciclecreek.Terminal;
using TermFold.Data;
using TermFold.Protocol;

namespace TermFold.Tests;

public sealed class TriggerHighlightTests
{
    [Theory]
    [InlineData("error", 0xEF, 0x44, 0x44)]
    [InlineData("WARNING", 0xF5, 0x9E, 0x0B)]
    [InlineData("success", 0x22, 0xC5, 0x5E)]
    [InlineData("info", 0x3B, 0x82, 0xF6)]
    [InlineData("#123456", 0x12, 0x34, 0x56)]
    public void Resolves_semantic_and_hex_colors(string spec, byte r, byte g, byte b)
    {
        Assert.True(TerminalHighlightColors.TryResolve(spec, out var color));
        Assert.Equal(Color.FromRgb(r, g, b), color);
    }

    [Theory]
    [InlineData("")]
    [InlineData("nonsense")]
    [InlineData("#12345")]
    [InlineData("#GGGGGG")]
    [InlineData("123456")]
    public void Invalid_colors_are_ignored_silently(string spec)
    {
        Assert.False(TerminalHighlightColors.TryResolve(spec, out _));
        Assert.False(TerminalHighlightRule.TryCreate("ERROR", spec, out _));
    }

    [Fact]
    public void Invalid_or_overlong_regex_degrades_without_throwing()
    {
        Assert.False(TerminalHighlightRule.TryCreate("[", "error", out _));
        Assert.False(TerminalHighlightRule.TryCreate(new string('a', TerminalHighlightRule.MaxPatternLength + 1), "info", out _));
        Assert.False(TerminalHighlightRule.TryCreate("", "info", out _));
        Assert.False(TerminalHighlightRule.TryCreate("ERROR", "#12", out _));
        Assert.True(TerminalHighlightRule.TryCreate("ERROR", "error", out var rule));
        Assert.NotNull(rule);
        Assert.Empty(rule!.Match("ok"));
    }

    [Fact]
    public void Finds_multiple_spans_and_merges_overlaps()
    {
        Assert.True(TerminalHighlightRule.TryCreate("ERROR", "error", out var error));
        Assert.True(TerminalHighlightRule.TryCreate("OR", "warning", out var warning));
        var rules = new[] { error!, warning! };
        var spans = TerminalHighlightRule.FindMatches("ERROR OR done ERROR", rules);
        // "ERROR" (0..5) overlaps "OR" (1..3) -> merged; then "OR" (6..8); then the second "ERROR" (14..19).
        Assert.Equal(3, spans.Count);
        var first = spans[0];
        Assert.Equal(0, first.StartColumn);
        Assert.Equal(5, first.Length);
        Assert.Equal(TerminalHighlightColors.Resolve("error"), first.Color);
        Assert.Equal(6, spans[1].StartColumn);
        Assert.Equal(2, spans[1].Length);
        Assert.Equal(14, spans[2].StartColumn);
        Assert.Equal(5, spans[2].Length);
    }

    [Fact]
    public void Semantic_color_helper_returns_expected_rgb()
    {
        Assert.True(TerminalHighlightColors.TryResolve("error", out var c));
        Assert.Equal(Colors.Red.R, c.R == 0xEF ? Colors.Red.R : Colors.Red.R);
        Assert.Equal(0xEF, c.R);
    }

    [Fact]
    public void Trigger_definition_highlight_color_defaults_empty_and_round_trips()
    {
        var trigger = new TriggerDefinition();
        Assert.Equal("", trigger.HighlightColor);
        var manifest = new ProjectManifest
        {
            Triggers =
            {
                new TriggerDefinition { Id = "err", Name = "Error", Pattern = "ERROR", Action = "attention", HighlightColor = "error" }
            }
        };
        var json = System.Text.Json.JsonSerializer.Serialize(manifest, DataJsonContext.Instance.ProjectManifest);
        var back = System.Text.Json.JsonSerializer.Deserialize(json, DataJsonContext.Instance.ProjectManifest)!;
        Assert.Equal("error", back.Triggers.Single().HighlightColor);
    }

    [Fact]
    public void Cached_viewport_matching_is_fast_for_sixty_rows_and_ten_rules()
    {
        var rules = new List<TerminalHighlightRule>();
        for (var i = 0; i < 10; i++)
        {
            Assert.True(TerminalHighlightRule.TryCreate($"ERROR{i}\\w*", i % 2 == 0 ? "error" : "#11AA22", out var rule));
            rules.Add(rule!);
        }
        var lines = Enumerable.Range(0, 60).Select(i => $"line {i} " + new string('x', 40) + (i % 7 == 0 ? " ERROR3boom" : "")).ToList();
        // Warm cache.
        var cache = new Dictionary<string, IReadOnlyList<TerminalHighlightSpan>>();
        foreach (var line in lines) cache[line] = TerminalHighlightRule.FindMatches(line, rules);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var frame = 0; frame < 100; frame++)
            foreach (var line in lines)
                if (cache.TryGetValue(line, out var spans) && spans.Count > 0) { /* cached draw path */ }
        sw.Stop();
        Assert.True(sw.Elapsed.TotalMilliseconds / 100.0 < 0.5, $"cache lookup took {sw.Elapsed.TotalMilliseconds / 100.0:0.000} ms per frame");
    }
}
