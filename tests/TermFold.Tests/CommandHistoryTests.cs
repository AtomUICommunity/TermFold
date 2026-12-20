using System.Runtime.CompilerServices;
using TermFold.Data;
using TermFold.Desktop;

namespace TermFold.Tests;

public sealed class CommandHistoryTests
{
    [Fact]
    public void Template_expansion_supports_clipboard_selection_and_interactive_inputs()
    {
        var raw = "deploy {{input:Environment|staging}} {clipboard} {selection}";
        var inputs = CommandTemplateEngine.FindInputs(raw);
        Assert.Single(inputs);
        Assert.Equal("Environment", inputs[0].Prompt);
        Assert.Equal("staging", inputs[0].DefaultValue);
        var substituted = CommandTemplateEngine.SubstituteInputs(raw, ["prod"]);
        Assert.Contains("deploy prod", substituted);
        var expanded = CommandTemplateEngine.Expand(substituted, "/p", "/p/w", "s1", "Pane", "main", "clip", "sel");
        Assert.Equal("deploy prod clip sel", expanded);
    }

    [Fact]
    public void History_writes_are_atomic_and_clear_is_scoped()
    {
        var dir = Directory.CreateTempSubdirectory("tf-history-");
        try
        {
            var store = new TermFoldStore(dir.FullName);
            Parallel.For(0, 12, i => store.AddCommandHistory("git status"));
            Assert.Equal(12, Assert.Single(store.LoadCommandHistory()).Count);
            store.AddCommandHistory("git log", at: DateTimeOffset.UnixEpoch);
            Assert.Equal("git status", Assert.Single(store.LoadCommandHistory(1)).Command);
            store.ClearCommandHistory();
            Assert.Empty(store.LoadCommandHistory());
            Assert.NotEmpty(store.LoadTools());
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("export PASSWORD=abc", true)]
    [InlineData("curl -H 'Authorization: Bearer xyz'", true)]
    [InlineData("echo API_TOKEN", true)]
    [InlineData("git status", false)]
    public void Sensitive_commands_are_filtered_from_history(string command, bool sensitive)
        => Assert.Equal(sensitive, CommandTemplateEngine.IsSensitiveCommand(command));

    [Fact]
    public void Command_history_persists_deduplicates_and_filters_sensitive()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tf-history-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new TermFoldStore(dir);
            var first = store.AddCommandHistory("dotnet build", "p1", dir, DateTimeOffset.UnixEpoch);
            Assert.NotNull(first);
            Assert.Null(store.AddCommandHistory("export PASSWORD=abc", "p1", dir, DateTimeOffset.UnixEpoch.AddMinutes(1)));
            Assert.Null(store.AddCommandHistory("   ", "p1", dir));
            store.AddCommandHistory("dotnet build", "p2", dir, DateTimeOffset.UnixEpoch.AddMinutes(2));
            store.AddCommandHistory("git status", "p1", dir, DateTimeOffset.UnixEpoch.AddMinutes(3));
            var history = store.LoadCommandHistory();
            Assert.Equal(2, history.Count);
            Assert.Equal("git status", history[0].Command);
            Assert.Equal("dotnet build", history[1].Command);
            Assert.Equal(2, history[1].Count);
            Assert.Equal("p2", history[1].ProjectId);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Command_template_new_fields_have_compatible_defaults()
    {
        var template = new CommandTemplate();
        Assert.Equal("", template.Category);
        Assert.False(template.Pinned);
        Assert.Equal("", template.ShortcutId);
    }

    [Fact]
    public void Main_window_expansion_accepts_clipboard_and_selection()
    {
        var window = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        typeof(MainWindow).GetField("_gitStatus", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(window, new GitStatusResult(true, "dev", false, [], 0, false, false, null));
        Assert.Equal("dev clip sel", window.ExpandCommandTemplate("{branch} {clipboard} {selection}", null, null, "clip", "sel"));
    }
}
