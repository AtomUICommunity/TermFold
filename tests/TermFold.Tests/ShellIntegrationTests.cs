using System.Globalization;
using TermFold.SessionHost;

namespace TermFold.Tests;

[Collection("Shell integration files")]
public sealed class ShellIntegrationTests
{
    private static string BashScriptPath => Path.Combine(Path.GetTempPath(), "termfold-shell-integration", "termfold-bash.sh");

    [Theory]
    [InlineData("en-US", "en_US.UTF-8")]
    [InlineData("zh-CN", "zh_CN.UTF-8")]
    [InlineData("zh-TW", "zh_CN.UTF-8")]
    public void Bash_fallback_lang_follows_ui_culture(string culture, string expected)
    {
        var env = new Dictionary<string, string>();
        ShellIntegration.PrepareBash(["-i"], env, CultureInfo.GetCultureInfo(culture));
        var script = File.ReadAllText(BashScriptPath);
        Assert.Contains($"export LANG=\"${{LANG:-{expected}}}\"", script);
    }

    [Fact]
    public void Configured_lang_is_kept_for_bash()
    {
        var env = new Dictionary<string, string> { ["LANG"] = "fr_FR.UTF-8" };
        ShellIntegration.PrepareBash(["-i"], env, CultureInfo.GetCultureInfo("en-US"));
        Assert.Equal("fr_FR.UTF-8", env["LANG"]);
        Assert.Contains("export LANG=\"${LANG:-", File.ReadAllText(BashScriptPath));
    }
}
