using System.Diagnostics;
using System.Text.Json;
using TermFold.Data;

// CI points this outside the checkout: the git-status checks assert "not a repository", so the
// evidence must not live inside a working tree. The override only changes where evidence is written.
var root = Environment.GetEnvironmentVariable("TERMFOLD_VERIFY_DIR") is { Length: > 0 } configuredEvidence
    ? Path.Combine(Path.GetFullPath(configuredEvidence), Guid.NewGuid().ToString("N"))
    : Path.Combine(Path.GetTempPath(), "TermFold.Data.Verification", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var checks = new List<string>();
void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException("FAIL: " + name);
    checks.Add(name);
    Console.WriteLine("PASS " + name);
}
async Task Run(string executable, string cwd, params string[] args)
{
    var info = new ProcessStartInfo(executable) { WorkingDirectory = cwd, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var arg in args) info.ArgumentList.Add(arg);
    using var process = Process.Start(info) ?? throw new InvalidOperationException("Fixture process failed to start.");
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    await process.WaitForExitAsync(timeout.Token);
    await Task.WhenAll(output, error);
    if (process.ExitCode != 0) throw new InvalidOperationException("Fixture process failed: " + executable);
}

var storePath = Path.Combine(root, "original");
var store = new TermFoldStore(storePath, "");
Check(store.LoadTools().Select(t => t.Id).SequenceEqual(OperatingSystem.IsWindows() ? new[] { "powershell", "cmd", "claude", "codex", "custom" } : new[] { "bash", "sh", "claude", "codex", "custom" }), "five default tools");
var presetDb = Path.Combine(root, "preset-db");
var presetBin = Directory.CreateDirectory(Path.Combine(root, "preset-bin")).FullName;
Check(!new TermFoldStore(presetDb, presetBin).LoadTools().Any(t => t.Id == "aider"), "absent tool stays hidden");
File.WriteAllText(Path.Combine(presetBin, OperatingSystem.IsWindows() ? "aider.cmd" : "aider"), "");
var detected = new TermFoldStore(presetDb, presetBin);
var aider = detected.LoadTools().Single(t => t.Id == "aider");
detected.DeleteTool("aider");
var reopened = new TermFoldStore(presetDb, presetBin);
Check(!reopened.LoadTools().Any(t => t.Id == "aider"), "dismissed tool stays hidden after restart");
reopened.SaveTool(aider);
Check(new TermFoldStore(presetDb, presetBin).LoadTools().Count(t => t.Id == "aider") == 1, "restored tool survives restart");
var historyPath = Path.Combine(root, "history");
var historyStore = new TermFoldStore(historyPath, "");
using (var legacyDb = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={historyStore.DatabasePath};Pooling=False"))
{
    legacyDb.Open();
    using var seed = legacyDb.CreateCommand();
    seed.CommandText = """
        DROP INDEX recent_history;
        WITH RECURSIVE seq(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM seq WHERE i<10000)
        INSERT INTO documents SELECT 'command-history', printf('%05d',i),
          json_object('Id',printf('%05d',i),'Command','echo '||i,'LastUsedAt',strftime('%Y-%m-%dT%H:%M:%SZ',i,'unixepoch'),'Count',1)
        FROM seq;
        """;
    seed.ExecuteNonQuery();
}
historyStore = new TermFoldStore(historyPath, "");
var queryTime = Stopwatch.StartNew();
var latest = historyStore.LoadCommandHistory(200);
Console.WriteLine($"Recent 200 of 10000 read in {queryTime.Elapsed.TotalMilliseconds:F2} ms");
Check(latest.Count == 200 && latest[0].Command == "echo 10000" && latest[^1].Command == "echo 9801", "legacy history indexed in time order");
historyStore.AddCommandHistory("echo newest");
var retained = historyStore.LoadCommandHistory(10001);
Check(retained.Count == 10000 && retained[0].Command == "echo newest" && retained[^1].Command == "echo 2", "history capacity keeps newest entries");
var defaults = store.LoadSettings();
Check(defaults.Theme == "dark" && defaults.ColorTheme == "termfold" && defaults.FontSize == 14 && defaults.FontFamily == "Cascadia Mono" && defaults.CloseToTray && defaults.ReplayEnabled && !defaults.LogEnabled, "settings defaults");
var project = new ProjectProfile("project';--", "项目 Unicode", root, true) { Environment = new() { ["LAYER"] = "project", ["PROJECT_ONLY"] = "yes" } };
var tool = new ToolProfile { Id = "test-tool", Name = "Custom shell", Executable = "dotnet", Arguments = new() { "--info", "a b", "& literal" }, Environment = new() { ["LAYER"] = "tool", ["TOOL_ONLY"] = "yes" }, Color = "#123456" };
var settings = new AppSettings { Theme = "light", ColorTheme = "vscode", FontSize = 16, LogEnabled = true, GlobalProxy = "http://127.0.0.1:7890", GlobalEnvironment = new() { ["LAYER"] = "global", ["GLOBAL_ONLY"] = "yes", ["HTTPS_PROXY"] = "custom-proxy" } };
var plan = new ProjectLaunchPlan { Id = "plan", ProjectId = project.Id, ToolId = tool.Id, Name = "开发", Arguments = new() { "--version" }, WorkingDirectory = root, Environment = new() { ["LAYER"] = "launch" } };
var session = new SessionMetadata { Id = "session", ProjectId = project.Id, ToolId = tool.Id, LaunchPlanId = plan.Id, Title = "恢复 metadata", WorkingDirectory = root, ExitCode = 7, IsPinned = true };
var layout = new SavedLayout { SelectedProjectId = project.Id, SelectedSessionId = session.Id, SecondarySessionId = session.Id, SplitOrientation = "horizontal" };
store.SaveProject(project); store.SaveTool(tool); store.SaveSettings(settings); store.SaveLaunchPlan(plan); store.SaveSession(session); store.SaveLayout(layout);
store = new TermFoldStore(storePath, "");
Check(store.LoadProjects().Single().Name == project.Name && store.LoadTools().Single(t => t.Id == tool.Id).Arguments.SequenceEqual(tool.Arguments), "SQLite reopen and parameterized ID round trip");
Check(store.LoadSettings().Theme == "light" && store.LoadSettings().ColorTheme == "vscode" && store.LoadLaunchPlans(project.Id).Single().Arguments!.Single() == "--version" && store.LoadSessions(project.Id).Single().ExitCode == 7 && store.LoadLayout().SecondarySessionId == session.Id, "settings plans sessions layout persistence");
store.DeleteTool("custom");
Check(!new TermFoldStore(storePath, "").LoadTools().Any(t => t.Id == "custom"), "deleted presets stay deleted");
var export = Path.Combine(root, "snapshot.json");
await store.ExportAsync(export);
var target = new TermFoldStore(Path.Combine(root, "imported"));
target.SaveProject(new("obsolete", "obsolete", root));
var imported = await target.ImportAsync(export, replace: true);
Check(imported.Projects == 1 && imported.Tools == 5 && imported.LaunchPlans == 1 && imported.Sessions == 1 && imported.Replaced, "JSON import counts");
Check(JsonSerializer.Serialize(store.LoadSnapshot()) == JsonSerializer.Serialize(target.LoadSnapshot()), "full JSON/SQLite snapshot round trip");
var before = JsonSerializer.Serialize(target.LoadSnapshot());
var invalid = Path.Combine(root, "invalid.json");
await File.WriteAllTextAsync(invalid, "{\"SchemaVersion\":1,\"Projects\":[{\"Id\":\"bad\",\"Name\":\"bad\",\"Directory\":\"x\"}],\"Settings\":{\"Theme\":\"invalid\"}}");
try { await target.ImportAsync(invalid, replace: true); throw new InvalidOperationException("Invalid import was accepted."); }
catch (ArgumentException) { }
Check(JsonSerializer.Serialize(target.LoadSnapshot()) == before, "invalid replace import leaves database unchanged");
await File.WriteAllTextAsync(invalid, "{\"SchemaVersion\":99}");
try { await target.ImportAsync(invalid); throw new InvalidOperationException("Future schema was accepted."); }
catch (InvalidDataException) { }
Check(JsonSerializer.Serialize(target.LoadSnapshot()) == before, "future snapshot schema rejected atomically");
var merged = EnvironmentResolver.Resolve(settings, tool, project, plan, false);
Check(merged["LAYER"] == "launch" && merged["PROJECT_ONLY"] == "yes" && merged["TOOL_ONLY"] == "yes" && merged["GLOBAL_ONLY"] == "yes", "environment launch > project > tool > global");
Check(EnvironmentResolver.Resolve(settings, tool, project, includeProcessEnvironment: false)["LAYER"] == "project" && EnvironmentResolver.Resolve(settings, tool, includeProcessEnvironment: false)["LAYER"] == "tool" && EnvironmentResolver.Resolve(settings, includeProcessEnvironment: false)["LAYER"] == "global", "each environment override layer");
Check(merged["HTTP_PROXY"] == settings.GlobalProxy && merged["HTTPS_PROXY"] == "custom-proxy", "proxy defaults below explicit environment");
if (OperatingSystem.IsWindows())
{
    var caseProject = new ProjectProfile("case", "case", root) { Environment = new() { ["layer"] = "case override" } };
    Check(EnvironmentResolver.Resolve(settings, tool, caseProject, includeProcessEnvironment: false)["LAYER"] == "case override", "Windows environment keys are case insensitive");
}
Check(EnvironmentResolver.ResolveLaunch(settings, tool, project, plan, false).Arguments.Single() == "--version", "launch arguments replace tool arguments");
plan.Arguments = null;
Check(EnvironmentResolver.ResolveLaunch(settings, tool, project, plan, false).Arguments.SequenceEqual(tool.Arguments), "null launch arguments inherit tool arguments");
plan.Arguments = new();
Check(EnvironmentResolver.ResolveLaunch(settings, tool, project, plan, false).Arguments.Count == 0, "empty launch arguments intentionally clear tool arguments");
target.DeleteProject(project.Id);
Check(target.LoadProjects().Count == 0 && target.LoadLaunchPlans().Count == 0 && target.LoadSessions().Count == 0 && target.LoadLayout().SelectedSessionId is null && target.LoadLayout().SelectedProjectId is null && target.LoadLayout().SecondarySessionId is null, "project deletion cascades metadata and clears layout");

var legacy = new SavedLayout { SelectedProjectId = "p", SelectedSessionId = "one", SecondarySessionId = "two", Panes = PaneLayout.Split(PaneLayout.Single("one"), "one", "two", "vertical") };
WorkspaceLayout.Migrate(legacy);
Check(legacy.WorkspaceTabs.Count == 1 && WorkspaceLayout.Current(legacy)?.ProjectId == "p" && PaneLayout.SessionIds(WorkspaceLayout.Current(legacy)?.Panes).Count() == 2, "legacy global pane layout migrates to one workspace");
WorkspaceLayout.Migrate(legacy);
Check(legacy.WorkspaceTabs.Count == 1, "workspace migration is idempotent");
var directoryLegacy = new SavedLayout { SelectedProjectId = "p", Workspaces = new() { ["p"] = new() { SelectedSessionId = "one", Panes = PaneLayout.Single("one") } } };
WorkspaceLayout.Migrate(directoryLegacy);
Check(directoryLegacy.WorkspaceTabs.Single().ProjectId == "p" && directoryLegacy.Workspaces.Count == 0, "per directory legacy snapshots migrate without resurrection");
var originalWorkspace = legacy.WorkspaceTabs.Single();
var secondWorkspace = new WorkspacePaneState { ProjectId = "p", Name = "second", SelectedSessionId = "three", Panes = PaneLayout.Single("three") };
legacy.WorkspaceTabs.Add(secondWorkspace); WorkspaceLayout.Capture(legacy); WorkspaceLayout.Select(legacy, secondWorkspace, "p");
WorkspaceLayout.Select(legacy, originalWorkspace, "p");
Check(PaneLayout.SessionIds(legacy.Panes).SequenceEqual(new[] { "one", "two" }), "multiple workspaces preserve independent split trees");
var workspaceStore = new TermFoldStore(Path.Combine(root, "workspaces"));
workspaceStore.SaveProject(new("p", "workspace directory", root)); workspaceStore.SaveLayout(legacy);
var roundtripWorkspace = new TermFoldStore(Path.Combine(root, "workspaces")).LoadLayout();
Check(roundtripWorkspace.WorkspaceTabs.Count == 2 && roundtripWorkspace.SelectedWorkspaceId == originalWorkspace.Id, "multiple workspaces and selection survive SQLite reload using source generated JSON");
WorkspaceLayout.RemoveSession(roundtripWorkspace, "two");
Check(PaneLayout.SessionIds(roundtripWorkspace.Panes).SequenceEqual(new[] { "one" }) && PaneLayout.SessionIds(roundtripWorkspace.WorkspaceTabs.Single(w => w.Id == secondWorkspace.Id).Panes).Single() == "three", "removing pane collapses only its owning workspace");
workspaceStore.DeleteProject("p");
Check(workspaceStore.LoadLayout().WorkspaceTabs.Count == 0 && Directory.Exists(root), "removing directory clears workspace metadata and preserves disk directory");
var diagnostics = new DiagnosticsService();
var dotnet = await diagnostics.CheckAsync(new ToolProfile { Executable = "dotnet" }, root);
Check(dotnet.Executable.Found && dotnet.WorkingDirectoryExists && dotnet.Version.Succeeded && dotnet.Version.Version is not null && !dotnet.Connectivity.Attempted, "real dotnet resolution/version and no default network request");
var missing = await diagnostics.CheckAsync(new ToolProfile { Executable = "workbench-no-such-tool-51be" }, root);
Check(!missing.Executable.Found && !missing.Version.Attempted && !missing.Connectivity.Attempted, "missing executable is a failed diagnostic");
var missingCwd = await diagnostics.CheckAsync(new ToolProfile { Executable = "dotnet" }, Path.Combine(root, "missing"));
Check(!missingCwd.WorkingDirectoryExists && !missingCwd.Version.Attempted, "missing cwd does not launch process");
if (OperatingSystem.IsWindows())
{
    var fixtureBin = Path.Combine(root, "bin with spaces");
    Directory.CreateDirectory(fixtureBin);
    var cmdPath = Path.Combine(fixtureBin, "fixture.cmd");
    await File.WriteAllTextAsync(cmdPath, "@echo off\r\necho fixture 1.2.3\r\necho PRIVATE_TOKEN_FIXTURE_DO_NOT_RETURN\r\n");
    var fixtureEnvironment = EnvironmentResolver.Resolve(new AppSettings());
    fixtureEnvironment["PATH"] = fixtureBin;
    fixtureEnvironment["PATHEXT"] = ".CMD;.BAT;.EXE";
    var cmd = await diagnostics.CheckAsync(new ToolProfile { Executable = "fixture" }, root, fixtureEnvironment);
    Console.WriteLine("CMD diagnostic: " + JsonSerializer.Serialize(cmd));
    Check(string.Equals(cmd.Executable.FullPath, cmdPath, StringComparison.OrdinalIgnoreCase) && cmd.Version.Version == "1.2.3" && !JsonSerializer.Serialize(cmd).Contains("PRIVATE_TOKEN"), "Windows PATH/PATHEXT .cmd resolution and version-only output");
    var batPath = Path.Combine(fixtureBin, "fixture-bat.bat");
    await File.WriteAllTextAsync(batPath, "@echo off\r\necho fixture 2.3.4\r\n");
    Check((await diagnostics.CheckAsync(new ToolProfile { Executable = "fixture-bat" }, root, fixtureEnvironment)).Version.Version == "2.3.4", "Windows .bat version probe");
    await File.WriteAllTextAsync(cmdPath, "@echo off\r\necho PRIVATE_TOKEN_FIXTURE_DO_NOT_RETURN\r\nexit /b 7\r\n");
    var bad = await diagnostics.CheckAsync(new ToolProfile { Executable = "fixture" }, root, fixtureEnvironment);
    Check(!bad.Version.Succeeded && bad.Version.ExitCode == 7 && !JsonSerializer.Serialize(bad).Contains("PRIVATE_TOKEN"), "nonzero version exit has truthful status and redacted output");
    var pwsh = diagnostics.ResolveExecutable("pwsh", root).FullPath ?? throw new InvalidOperationException("pwsh required for timeout fixture.");
    await File.WriteAllTextAsync(cmdPath, "@echo off\r\n\"" + pwsh + "\" -NoLogo -NoProfile -Command \"Start-Sleep -Seconds 10\"\r\n");
    var watch = Stopwatch.StartNew();
    var slow = await diagnostics.CheckAsync(new ToolProfile { Executable = "fixture" }, root, fixtureEnvironment, timeout: TimeSpan.FromMilliseconds(300));
    Check(slow.Version.TimedOut && !slow.Version.Succeeded && watch.Elapsed < TimeSpan.FromSeconds(5), "version timeout kills process tree promptly");
    using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
    try { await diagnostics.CheckAsync(new ToolProfile { Executable = "fixture" }, root, fixtureEnvironment, cancellationToken: cancellation.Token); throw new InvalidOperationException("Cancellation ignored."); }
    catch (OperationCanceledException) { Check(true, "diagnostic caller cancellation propagates"); }
}
var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
listener.Start();
var endpoint = (System.Net.IPEndPoint)listener.LocalEndpoint;
var headObserved = false;
var localServer = Task.Run(async () =>
{
    using var client = await listener.AcceptTcpClientAsync();
    await using var network = client.GetStream();
    using var reader = new StreamReader(network, leaveOpen: true);
    headObserved = (await reader.ReadLineAsync())?.StartsWith("HEAD /probe ", StringComparison.Ordinal) == true;
    while (!string.IsNullOrEmpty(await reader.ReadLineAsync())) { }
    await network.WriteAsync(System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 503 Service Unavailable\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
});
try
{
    var connectivity = await diagnostics.CheckConnectivityAsync(new Uri($"http://127.0.0.1:{endpoint.Port}/probe"));
    await localServer;
    Check(headObserved && connectivity.Attempted && connectivity.Reachable && connectivity.StatusCode == 503, "explicit connectivity HEAD reports HTTP response independently of health");
}
finally { listener.Stop(); }
try { await diagnostics.CheckConnectivityAsync(new Uri("file:///fixture")); throw new InvalidOperationException("Non-HTTP URI accepted."); }
catch (ArgumentException) { Check(true, "connectivity rejects non-HTTP URI before any request"); }
var git = new GitService();
var nongit = await git.GetStatusAsync(root);
Check(!nongit.Succeeded && nongit.ExitCode != 0, "non-repository Git status remains failure");
var repo = Path.Combine(root, "git-fixture");
Directory.CreateDirectory(repo);
await Run("git", repo, "init", "-b", "workbench-fixture");
var literalFile = "literal & [value].txt";
await File.WriteAllTextAsync(Path.Combine(repo, literalFile), "fixture line\n");
var status = await git.GetStatusAsync(repo);
Check(status.Succeeded && status.Branch == "workbench-fixture" && status.Entries.Single().Path == literalFile, "Git initial branch and special-character status path");
Check(status.Ahead == 0 && status.Behind == 0, "Git status has zero upstream counts without tracking");
Check((await git.GetBranchAsync(repo)).Output == "workbench-fixture", "Git branch API");
await Run("git", repo, "add", "--", literalFile);
var diff = await git.GetDiffAsync(repo, literalFile, staged: true);
Check(diff.Succeeded && diff.Output.Contains("+fixture line"), "Git staged diff uses literal argv path");
Check((await git.GetDiffAsync(repo, "literal & *.txt", staged: true)).Output.Length == 0, "Git pathspec wildcard remains literal");
await File.WriteAllTextAsync(Path.Combine(repo, literalFile), "fixture line\nworking change\n");
Check((await git.GetDiffAsync(repo, literalFile)).Output.Contains("+working change"), "Git working-tree diff");
await Run("git", repo, "config", "user.email", "verify@example.invalid");
await Run("git", repo, "config", "user.name", "UI Verification");
await Run("git", repo, "add", "--", literalFile);
await Run("git", repo, "commit", "-m", "fixture");
var remote = Path.Combine(root, "git-remote-fixture");
Directory.CreateDirectory(remote);
await Run("git", remote, "init", "-b", "workbench-fixture");
await Run("git", remote, "config", "user.email", "verify@example.invalid");
await Run("git", remote, "config", "user.name", "UI Verification");
await File.WriteAllTextAsync(Path.Combine(remote, "remote.txt"), "remote\n");
await Run("git", remote, "add", "--", "remote.txt");
await Run("git", remote, "commit", "-m", "remote fixture");
await Run("git", repo, "remote", "add", "origin", remote);
await Run("git", repo, "fetch", "origin");
await Run("git", repo, "config", "branch.workbench-fixture.remote", "origin");
await Run("git", repo, "config", "branch.workbench-fixture.merge", "refs/heads/workbench-fixture");
var upstreamStatus = await git.GetStatusAsync(repo);
Check(upstreamStatus.Succeeded && upstreamStatus.Ahead == 1 && upstreamStatus.Behind == 1, "Git porcelain branch tracking counts ahead and behind");
await Run("git", repo, "config", "branch.workbench-fixture.merge", "refs/heads/not-present");
var noTrackingStatus = await git.GetStatusAsync(repo);
Check(noTrackingStatus.Succeeded && noTrackingStatus.Ahead == 0 && noTrackingStatus.Behind == 0, "Git zero counts when upstream is absent");

await File.WriteAllTextAsync(Path.Combine(root, "results.json"), JsonSerializer.Serialize(new { Passed = checks.Count, Checks = checks, DotnetVersion = dotnet.Version.Version }, new JsonSerializerOptions { WriteIndented = true }));
await LifecycleVerification.RunAsync(root, Check);
await UpdateInstallerVerification.RunAsync(root, Check);

var shellStore = new TermFoldStore(Path.Combine(root, "shell-validation-db"));
var shellSettings = shellStore.LoadSettings();
shellSettings.DefaultShell = "discovered:Git Bash";
shellStore.SaveSettings(shellSettings);
Check(shellStore.LoadSettings().DefaultShell == "discovered:Git Bash", "DefaultShell accepts custom and discovered tool IDs");
var emptyShellRejected = false;
try { shellStore.SaveSettings(new AppSettings { DefaultShell = "   " }); } catch (ArgumentException) { emptyShellRejected = true; }
Check(emptyShellRejected, "DefaultShell rejects empty or whitespace values");
var badImgOpacityRejected = false;
try { shellStore.SaveSettings(new AppSettings { TerminalBackgroundImageOpacity = 150 }); } catch (ArgumentException) { badImgOpacityRejected = true; }
Check(badImgOpacityRejected, "TerminalBackgroundImageOpacity rejects out-of-range values");

Console.WriteLine($"VERIFIED {checks.Count} checks; evidence: {root}");
