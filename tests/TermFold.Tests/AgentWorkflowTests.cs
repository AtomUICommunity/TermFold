using Avalonia;
using TermFold.Data;
using TermFold.Desktop;
using TermFold.Protocol;

namespace TermFold.Tests;

/// <summary>Resume by agent session, attention order, pane rearranging, layout templates and worktrees.</summary>
public sealed class AgentWorkflowTests
{
    [Theory]
    [InlineData("working", "working")]
    [InlineData("Busy", "working")]
    [InlineData("needs-input", "blocked")]
    [InlineData("waiting", "blocked")]
    [InlineData("finished", "done")]
    [InlineData("idle", "idle")]
    [InlineData("nonsense", null)]
    [InlineData(null, null)]
    public void AgentStatesParseSynonyms(string? input, string? expected) => Assert.Equal(expected, AgentStates.Parse(input));

    [Fact]
    public void ResumeFillsInTheRecordedAgentSession()
    {
        string[] template = ["--resume", AgentResume.Placeholder];
        Assert.Equal(["--resume", "abc"], AgentResume.Arguments(template, "abc"));
        // Without an id a template that names the session is not used: a guess could reopen another conversation.
        Assert.Null(AgentResume.Arguments(template, null));
        Assert.Equal(["--continue"], AgentResume.Arguments(["--continue"], null));
        Assert.Null(AgentResume.Arguments([], "abc"));
    }

    [Fact]
    public void DefaultAgentPresetsResumeTheirOwnSession()
    {
        var tools = TermFoldStore.CreateDefaultTools();
        Assert.Contains(AgentResume.Placeholder, tools.Single(t => t.Id == "claude").ResumeArguments);
        Assert.Contains(AgentResume.Placeholder, tools.Single(t => t.Id == "codex").ResumeArguments);
        Assert.Equal(TermFoldStore.AgentSessionPlaceholder, AgentResume.Placeholder);
        Assert.All(tools.Where(t => t.Id is not ("claude" or "codex")), t => Assert.Empty(t.ResumeArguments));
    }

    private static SessionInfo Session(string id, string agentState, DateTimeOffset? attentionAt = null) => new()
    {
        Id = id, Name = id, Executable = "x", Arguments = [], WorkingDirectory = ".",
        State = SessionStates.Running, AgentState = agentState, AttentionAt = attentionAt,
        Launch = new LaunchSpec { Id = id, Name = id, Executable = "x" }
    };

    [Fact]
    public void NextAttentionVisitsBlockedFirstThenUnread()
    {
        var now = DateTimeOffset.UtcNow;
        var sessions = new[]
        {
            Session("a", AgentStates.Idle),
            Session("b", AgentStates.Blocked, now),
            Session("c", AgentStates.Blocked, now.AddMinutes(-5)),
            Session("d", AgentStates.Done)
        };
        var unread = new Dictionary<string, string> { ["d"] = "done" };
        Assert.Equal(["c", "b", "d"], MainWindow.NextAttentionOrder(sessions, unread, current: null).Select(s => s.Id));
        // The terminal already shown is skipped, so pressing again moves on.
        Assert.Equal(["b", "d"], MainWindow.NextAttentionOrder(sessions, unread, current: "c").Select(s => s.Id));
        Assert.Empty(MainWindow.NextAttentionOrder([Session("a", AgentStates.Idle)], new Dictionary<string, string>(), null));
    }

    [Theory]
    [InlineData(50, 50, "center")]
    [InlineData(5, 50, "left")]
    [InlineData(95, 50, "right")]
    [InlineData(50, 5, "top")]
    [InlineData(50, 95, "bottom")]
    public void DropZoneFollowsTheNearestEdge(double x, double y, string expected) =>
        Assert.Equal(expected, MainWindow.DropZone(new Rect(0, 0, 100, 100), new Point(x, y)));

    private static PaneNode Tree() => new()
    {
        Orientation = "vertical", Ratio = 0.3,
        First = PaneLayout.Single("a"),
        Second = new PaneNode { Orientation = "horizontal", First = PaneLayout.Single("b"), Second = PaneLayout.Single("c") }
    };

    [Fact]
    public void SwapExchangesPanesAndKeepsSizes()
    {
        var swapped = PaneLayout.Swap(Tree(), "a", "c");
        Assert.Equal(["c", "b", "a"], PaneLayout.SessionIds(swapped));
        Assert.Equal(0.3, swapped.Ratio);
    }

    [Fact]
    public void MovePlacesThePaneBesideTheTargetAndClosesTheGap()
    {
        var moved = PaneLayout.Move(Tree(), "a", "c", "top");
        Assert.Equal(["b", "a", "c"], PaneLayout.SessionIds(moved));
        // "a" left the root split, so the tree is now b over (a over c).
        Assert.Equal("horizontal", moved.Orientation);
        Assert.Throws<ArgumentException>(() => PaneLayout.Move(Tree(), "a", "a", "left"));
        Assert.Throws<ArgumentException>(() => PaneLayout.Move(Tree(), "a", "b", "middle"));
    }

    [Fact]
    public void LayoutTemplateCapturesTreeAndRelativeFolders()
    {
        var project = Path.Combine(Path.GetTempPath(), "tf-template-project");
        var launches = new Dictionary<string, LayoutPaneLaunch>
        {
            ["a"] = new("claude", "claude", [], project, null),
            ["b"] = new(null, "npm", ["run", "dev"], Path.Combine(project, "web"), "dev server"),
            ["c"] = new("pwsh", "pwsh", ["-NoLogo"], Path.GetTempPath(), null)
        };
        var tree = LayoutTemplates.Capture(Tree(), project, id => launches[id]);
        var panes = LayoutTemplates.Panes(tree).ToList();
        Assert.Equal(3, panes.Count);
        Assert.Equal("", panes[0].RelativeDirectory);
        Assert.Equal("web", panes[1].RelativeDirectory);
        Assert.Equal(["run", "dev"], panes[1].Arguments);
        // A folder outside the project cannot travel with the template.
        Assert.Equal("", panes[2].RelativeDirectory);
        Assert.Equal(0.3, tree!.Ratio);
    }

    [Fact]
    public void TemplateFoldersStayInsideTheProject()
    {
        var project = Path.Combine(Path.GetTempPath(), "tf-template-project");
        Assert.Equal(Path.Combine(project, "web"), LayoutTemplates.ResolveDirectory(project, "web"));
        Assert.Equal(project, LayoutTemplates.ResolveDirectory(project, "../elsewhere"));
        Assert.Equal(project, LayoutTemplates.ResolveDirectory(project, Path.GetTempPath()));
        Assert.Equal(project, LayoutTemplates.ResolveDirectory(project, null));
    }

    [Fact]
    public async Task LayoutTemplatesRoundTripThroughAFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tf-layouts-{Guid.NewGuid():N}.json");
        try
        {
            var template = new LayoutTemplate
            {
                Name = "Agents", Tree = new LayoutTemplateNode
                {
                    Orientation = "vertical", Ratio = 0.6,
                    First = new LayoutTemplateNode { ToolId = "claude" },
                    Second = new LayoutTemplateNode { Executable = "npm", Arguments = ["test"], RelativeDirectory = "web" }
                }
            };
            await LayoutTemplates.ExportAsync(path, [template]);
            var imported = Assert.Single(await LayoutTemplates.ImportAsync(path));
            Assert.Equal("Agents", imported.Name);
            Assert.NotEqual(template.Id, imported.Id);
            Assert.Equal(2, imported.PaneCount);
            Assert.Equal(["test"], LayoutTemplates.Panes(imported.Tree).Last().Arguments);

            await File.WriteAllTextAsync(path, """{"SchemaVersion":1,"Templates":[{"Name":"bad","Tree":{"Orientation":"diagonal","First":{"ToolId":"a"},"Second":{"ToolId":"b"}}}]}""");
            await Assert.ThrowsAsync<InvalidDataException>(() => LayoutTemplates.ImportAsync(path));
            await File.WriteAllTextAsync(path, """{"SchemaVersion":1,"Templates":[{"Name":"empty","Tree":{}}]}""");
            await Assert.ThrowsAsync<InvalidDataException>(() => LayoutTemplates.ImportAsync(path));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("Fix Login Bug!", "fix-login-bug")]
    [InlineData("../../etc", "etc")]
    [InlineData("feature.lock", "feature")]
    [InlineData("修复", null)]
    public void WorktreeNamesAreSafeFolderAndBranchNames(string input, string? expected)
    {
        var name = GitWorktrees.SanitizeName(input);
        if (expected is null) Assert.StartsWith("task-", name);
        else Assert.Equal(expected, name);
        Assert.Matches("^[a-z0-9._-]+$", name);
    }

    [Fact]
    public void WorktreesLiveBesideTheRepository()
    {
        var repo = Path.Combine(Path.GetTempPath(), "shop");
        Assert.Equal(Path.Combine(Path.GetTempPath(), "shop-worktrees", "fix"), GitWorktrees.PlanPath(repo, "fix"));
    }

    [Fact]
    public async Task WorktreeLifecycleKeepsUnmergedWork()
    {
        if (!GitAvailable()) return;
        var root = Path.Combine(Path.GetTempPath(), $"tf-wt-{Guid.NewGuid():N}");
        var repo = Path.Combine(root, "repo");
        Directory.CreateDirectory(Path.Combine(repo, "src"));
        try
        {
            Git(repo, "init", "-q");
            Git(repo, "config", "user.email", "test@example.invalid");
            Git(repo, "config", "user.name", "Test");
            await File.WriteAllTextAsync(Path.Combine(repo, "src", "a.txt"), "a");
            await File.WriteAllTextAsync(Path.Combine(repo, ".gitignore"), ".env\n");
            await File.WriteAllTextAsync(Path.Combine(repo, ".env"), "SECRET=1");
            await File.WriteAllTextAsync(Path.Combine(repo, GitWorktrees.IncludeFile), "# copied into worktrees\n.env\n../outside\n");
            Git(repo, "add", ".");
            Git(repo, "commit", "-q", "-m", "init");

            var worktrees = new GitWorktrees();
            var created = await worktrees.CreateAsync(Path.Combine(repo, "src"), "Fix It");
            Assert.Equal("tf/fix-it", created.Branch);
            Assert.True(File.Exists(Path.Combine(created.Path, "src", "a.txt")));
            Assert.Equal("SECRET=1", await File.ReadAllTextAsync(Path.Combine(created.Path, ".env")));
            Assert.Equal(Path.Combine(created.Path, "src"), GitWorktrees.MapDirectory(created, Path.Combine(repo, "src")));
            Assert.True((await worktrees.GetStateAsync(created)).IsClean);

            await File.WriteAllTextAsync(Path.Combine(created.Path, "src", "b.txt"), "b");
            Git(created.Path, "add", ".");
            Git(created.Path, "commit", "-q", "-m", "work");
            await File.WriteAllTextAsync(Path.Combine(created.Path, "src", "c.txt"), "c");
            var state = await worktrees.GetStateAsync(created);
            Assert.Equal(1, state.ChangedFiles);
            Assert.Equal(1, state.UnmergedCommits);

            // The folder goes, but the branch with its own commit stays.
            var branchDeleted = await worktrees.RemoveAsync(created, force: true);
            Assert.False(branchDeleted);
            Assert.False(Directory.Exists(created.Path));
            Assert.Contains("tf/fix-it", Git(repo, "branch", "--list", "tf/fix-it"));
        }
        finally { ForceDelete(root); }
    }

    private static bool GitAvailable()
    {
        try { Git(Path.GetTempPath(), "--version"); return true; }
        catch (Exception) { return false; }
    }

    private static string Git(string cwd, params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {process.StandardError.ReadToEnd()}");
        return output;
    }

    private static void ForceDelete(string path)
    {
        if (!Directory.Exists(path)) return;
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(path, recursive: true);
    }
}
