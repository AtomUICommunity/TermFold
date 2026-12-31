using System.Diagnostics;
using System.Text.RegularExpressions;

namespace TermFold.Tests;

public sealed class PatchRecordTests
{
    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "TermFold.slnx")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName ?? throw new DirectoryNotFoundException("The repository root was not found.");
    }

    [Fact]
    public void F07_every_patch_names_an_existing_commit_and_when_it_can_go()
    {
        var root = Root();
        var rows = File.ReadAllLines(Path.Combine(root, "third_party/Iciclecreek.Avalonia.Terminal/PATCHES.md"))
            .Where(line => line.StartsWith("| ", StringComparison.Ordinal) && !line.StartsWith("| ---", StringComparison.Ordinal)
                && !line.StartsWith("| Commit", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(rows);
        var commits = new HashSet<string>();
        foreach (var row in rows)
        {
            var cells = row.Trim('|', ' ').Split(" | ");
            Assert.True(cells.Length == 6 && cells.All(cell => !string.IsNullOrWhiteSpace(cell)), row);
            var commit = Regex.Match(cells[0], "^`([0-9a-f]{7,40})`");
            Assert.True(commit.Success, "No commit: " + row);
            commits.Add(commit.Groups[1].Value);
        }
        if (!Path.Exists(Path.Combine(root, ".git")))
        {
            return; // a source archive has no history to look in
        }
        foreach (var commit in commits)
        {
            using var git = Process.Start(new ProcessStartInfo("git", ["-C", root, "cat-file", "-e", commit + "^{commit}"]) { RedirectStandardError = true })!;
            git.WaitForExit();
            Assert.True(git.ExitCode == 0, $"Commit {commit} does not exist.");
        }
    }

    [Fact]
    public void F03_every_suite_runs_in_ci_and_a_release_waits_for_it()
    {
        var workflows = Path.Combine(Root(), ".github", "workflows");
        var ci = File.ReadAllText(Path.Combine(workflows, "ci.yml"));
        foreach (var suite in new[] { "GitChecks", "ProxyChecks", "MacShortcutChecks", "EventPressure", "HostRecovery" })
        {
            Assert.Contains(suite, ci);
        }
        Assert.DoesNotContain("'**.md'", ci);
        var release = File.ReadAllText(Path.Combine(workflows, "release.yml"));
        Assert.Contains("uses: ./.github/workflows/ci.yml", release);
        Assert.Equal(2, Regex.Matches(release, @"needs: \[version, checks\]").Count);
        Assert.Contains("check-readme-packages.ps1", release);
    }
}
