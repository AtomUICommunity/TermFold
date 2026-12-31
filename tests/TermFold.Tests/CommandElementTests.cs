using System.Text;
using TermFold.Data;
using TermFold.Desktop;
using TermFold.Protocol;
using TermFold.SessionHost;

namespace TermFold.Tests;

[Collection("Shell integration files")]
public sealed class OscAndCommandBlockTests
{
    private static OscObservation Feed(string text) => new OscDirectoryTracker().FeedAll(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void Osc133_prompt_command_lifecycle_tracks_state_and_exit_code()
    {
        var tracker = new OscDirectoryTracker();
        var a = tracker.FeedAll("\u001b]133;A\u0007"u8);
        Assert.Equal(AgentStates.Idle, a.AgentState);
        var b = tracker.FeedAll("\u001b]133;B\u0007"u8);
        Assert.Equal(AgentStates.Idle, b.AgentState); // the prompt is complete, nothing runs yet
        var c = tracker.FeedAll("\u001b]133;C\u0007"u8);
        Assert.Equal(AgentStates.Working, c.AgentState);
        var d = tracker.FeedAll("\u001b]133;D;7\u0007"u8);
        Assert.Equal(AgentStates.Idle, d.AgentState);
        Assert.Equal(7, d.CommandExitCode);
        var d0 = tracker.FeedAll("\u001b]133;D\u0007"u8);
        Assert.Equal(0, d0.CommandExitCode);
    }

    [Fact]
    public void Osc633_is_also_accepted_and_working_clears_previous_exit_code()
    {
        var tracker = new OscDirectoryTracker();
        var d = tracker.FeedAll("\u001b]633;D;2\u0007"u8);
        Assert.Equal(2, d.CommandExitCode);
        var next = tracker.FeedAll("\u001b]633;C\u0007"u8);
        Assert.Null(next.CommandExitCode);
        Assert.Equal(AgentStates.Working, next.AgentState);
    }

    [Fact]
    public void Shell_integration_injects_osc133_without_new_fork_helpers_in_prompt_hook()
    {
        var env = new Dictionary<string, string>();
        ShellIntegration.Prepare("pwsh", [], env);
        var root = Path.Combine(Path.GetTempPath(), "termfold-shell-integration");
        var pwsh = File.ReadAllText(Path.Combine(root, "termfold-pwsh.ps1"));
        Assert.Contains("133;D;", pwsh);
        Assert.Contains("133;A", pwsh);
        Assert.Contains("133;B", pwsh);
        Assert.Contains("133;C", pwsh);

        ShellIntegration.PrepareBash(["-i"], env, System.Globalization.CultureInfo.GetCultureInfo("en-US"));
        var bash = File.ReadAllText(Path.Combine(root, "termfold-bash.sh"));
        Assert.Contains("133;D;%s", bash);
        Assert.Contains("133;A", bash);
        Assert.Contains("133;B", bash);
        Assert.Contains("133;C", bash);
        Assert.DoesNotContain("sed ", bash);
        Assert.DoesNotContain("awk ", bash);

        ShellIntegration.Prepare("zsh", [], env);
        var zsh = File.ReadAllText(Path.Combine(root, "zsh", ".zshrc"));
        Assert.Contains("133;D;%s", zsh);
        Assert.Contains("133;A", zsh);
        Assert.Contains("133;B", zsh);
        Assert.Contains("133;C", zsh);
    }

    [Theory]
    [InlineData("claude -p", new[] { "claude", "-p" })]
    [InlineData("codex exec \"fix this\" --flag", new[] { "codex", "exec", "fix this", "--flag" })]
    [InlineData("  tool\t'a b'  ", new[] { "tool", "a b" })]
    public void Command_line_parser_splits_quotes_and_whitespace(string input, string[] expected)
        => Assert.Equal(expected, CommandLineParser.Split(input));

    [Fact]
    public void Error_explain_setting_defaults_empty_and_previous_prompt_shortcuts_exist()
    {
        Assert.Equal("", new AppSettings().ErrorExplainCommand);
        Assert.Contains(ShortcutMap.Commands, c => c.Id == "terminal.previous-prompt");
        Assert.Contains(ShortcutMap.Commands, c => c.Id == "terminal.next-prompt");
    }
}
