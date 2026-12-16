using TermFold.Desktop.Localization;

namespace TermFold.Tests;

public sealed class LocalizationTests
{
    [Theory]
    [InlineData("zh-TW")]
    [InlineData("en-US")]
    public void Every_language_has_exactly_the_simplified_chinese_keys(string code)
    {
        var reference = Strings.Table("zh-CN").Keys.ToHashSet();
        var other = Strings.Table(code).Keys.ToHashSet();
        Assert.Empty(reference.Except(other).Order());
        Assert.Empty(other.Except(reference).Order());
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("zh-TW")]
    [InlineData("en-US")]
    public void Format_placeholders_agree_across_languages(string code)
    {
        static int[] Holes(string s) => System.Text.RegularExpressions.Regex.Matches(s, @"\{(\d+)").Select(m => int.Parse(m.Groups[1].Value)).Distinct().Order().ToArray();
        var reference = Strings.Table("zh-CN");
        foreach (var (key, value) in Strings.Table(code))
            if (reference.TryGetValue(key, out var zh))
                Assert.True(Holes(zh).SequenceEqual(Holes(value)), $"{code} {key}: placeholders differ from zh-CN");
    }
}
