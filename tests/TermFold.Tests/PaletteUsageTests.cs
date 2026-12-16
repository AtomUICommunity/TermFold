using TermFold.Desktop;

namespace TermFold.Tests;

public sealed class PaletteUsageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "termfold-tests-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "palette-usage.tsv");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Theory]
    [InlineData("Split Right", "", 1)]
    [InlineData("Split Right", "split", 4)]
    [InlineData("Split Right", "right", 3)]
    [InlineData("Split Right", "plit", 2)]
    [InlineData("Split Right", "sr", 1)]
    [InlineData("Split Right", "spr ght", 1)]
    [InlineData("Split Right", "rs", 0)]
    [InlineData("新建终端", "终端", 2)]
    [InlineData("新建终端", "新端", 1)]
    public void Match_ranks_prefix_word_substring_and_fuzzy(string title, string query, int expected)
        => Assert.Equal(expected, PaletteUsage.Match(title, query));

    [Fact]
    public void Score_is_zero_for_unused_and_grows_with_use()
    {
        var usage = new PaletteUsage(FilePath);
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(0, usage.Score("a", now));
        usage.Record("a");
        usage.Record("a");
        usage.Record("b");
        Assert.True(usage.Score("a", now) > usage.Score("b", now));
    }

    [Fact]
    public void Score_halves_every_week()
    {
        var usage = new PaletteUsage(FilePath);
        usage.Record("a");
        var fresh = usage.Score("a", DateTimeOffset.UtcNow);
        var weekLater = usage.Score("a", DateTimeOffset.UtcNow.AddDays(7));
        Assert.InRange(weekLater / fresh, 0.49, 0.51);
    }

    [Fact]
    public void History_survives_a_reload_and_skips_damaged_lines()
    {
        var usage = new PaletteUsage(FilePath);
        usage.Record("Palette.NewSession");
        usage.Record("Palette.NewSession");
        File.AppendAllText(FilePath, "garbage line without tabs\nkey\tnot-a-number\t1\n");

        var reloaded = new PaletteUsage(FilePath);
        var now = DateTimeOffset.UtcNow;
        Assert.InRange(reloaded.Score("Palette.NewSession", now), 1.9, 2.0);
        Assert.Equal(0, reloaded.Score("garbage line without tabs", now));
    }

    [Fact]
    public void Missing_or_unreadable_file_starts_empty()
    {
        var usage = new PaletteUsage(Path.Combine(_dir, "missing", "palette-usage.tsv"));
        Assert.Equal(0, usage.Score("x", DateTimeOffset.UtcNow));
    }
}
