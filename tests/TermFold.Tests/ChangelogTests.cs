using TermFold.Desktop;

namespace TermFold.Tests;

public sealed class ChangelogTests
{
    [Fact]
    public void Parse_reads_versions_dates_items_and_continuations()
    {
        var entries = Changelog.Parse("# Changelog\n\nintro\n\n## 1.2.0 - 2026-01-02\n- one\n- two\n  continued\n\n## [1.1.0]\n- old\n");
        Assert.Equal(2, entries.Count);
        Assert.Equal(("1.2.0", "2026-01-02"), (entries[0].Version, entries[0].Date));
        Assert.Equal(["one", "two continued"], entries[0].Items);
        Assert.Equal(("1.1.0", (string?)null), (entries[1].Version, entries[1].Date));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("zh-CN")]
    [InlineData("zh-TW")]
    public void Embedded_changelogs_load_and_list_the_same_versions(string language)
    {
        var english = Changelog.Load("en-US").Select(e => e.Version).ToArray();
        var entries = Changelog.Load(language);
        Assert.NotEmpty(entries);
        Assert.All(entries, e => Assert.NotEmpty(e.Items));
        Assert.Equal(english, entries.Select(e => e.Version));
    }

    [Theory]
    [InlineData("zh-CN", "关于")]
    [InlineData("zh-TW", "關於")]
    [InlineData("en-US", "About")]
    public void Each_language_shows_its_own_text_not_the_english_fallback(string language, string word)
        => Assert.Contains(word, Changelog.Load(language).First(e => e.Version == "0.2.53").Items[0]);

    [Fact]
    public void Current_version_has_release_notes()
        => Assert.Contains(Changelog.Load("en-US"), e => e.Version == AppVersion.Current);
}
