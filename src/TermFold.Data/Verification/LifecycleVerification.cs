using System.Text.Json;
using Microsoft.Data.Sqlite;
using TermFold.Data;

internal static class LifecycleVerification
{
    public static async Task RunAsync(string root, Action<bool, string> check)
    {
        var store = new TermFoldStore(Path.Combine(root, "lifecycle"));
        var defaults = store.LoadSettings();
        check(defaults.CloseOnExit == "graceful" && defaults.RestoreOnHostRestart == "auto" && defaults.ConfirmCloseRunningSessions && !defaults.ShowSidebarTerminals,
            "lifecycle settings default to graceful/auto/confirm");
        check(!defaults.ShowSidebarTerminals, "sidebar terminal nodes are hidden by default");
        check(store.LoadTools().All(t => t.Id is "claude" or "codex"
                ? t.ResumeArguments.Contains(TermFoldStore.AgentSessionPlaceholder)
                : t.ResumeArguments.Count == 0),
            "only the Claude and Codex presets resume, and only their own recorded session");
        var cleared = store.LoadTools().Single(t => t.Id == "claude");
        cleared.ResumeArguments = new();
        store.SaveTool(cleared);
        check(new TermFoldStore(store.DataDirectory).LoadTools().Single(t => t.Id == "claude").ResumeArguments.Count == 0,
            "a resume command the user cleared is not seeded again on the next start");
        cleared.ResumeArguments = TermFoldStore.DefaultResumeArguments("claude")!;
        store.SaveTool(cleared);
        store.SaveSettings(new() { ShowSidebarTerminals = true });
        check(new TermFoldStore(store.DataDirectory).LoadSettings().ShowSidebarTerminals, "sidebar terminal node setting persists across reopen");        check(!defaults.SidebarCollapsed, "sidebar starts expanded");
        check(Math.Abs(defaults.SidebarWidth - 248) < 0.01, "sidebar starts at its default width");
        // A merge import must not replace global settings; a replace import still applies them.
        store.SaveSettings(new() { Theme = "light" });
        var mergePath = Path.Combine(store.DataDirectory, "merge-import.json");
        await File.WriteAllTextAsync(mergePath, JsonSerializer.Serialize(new TermFoldSnapshot { Settings = new AppSettings { Theme = "dark" }, Layout = new SavedLayout() }));
        await store.ImportAsync(mergePath, replace: false);
        check(store.LoadSettings().Theme == "light", "merge import preserves existing settings");
        await store.ImportAsync(mergePath, replace: true);
        check(store.LoadSettings().Theme == "dark", "replace import applies imported settings");
        store.SaveSettings(new());
        check(defaults.BackdropMaterial == "transparent", "backdrop material defaults to sharp transparency like Windows Terminal");
        store.SaveSettings(new() { BackdropMaterial = "mica" });
        check(new TermFoldStore(store.DataDirectory).LoadSettings().BackdropMaterial == "mica", "backdrop material persists across reopen");
        var beforeBackdrop = JsonSerializer.Serialize(store.LoadSnapshot());
        ExpectArgument(() => store.SaveSettings(new() { BackdropMaterial = "glass" }));
        ExpectArgument(() => store.SaveSettings(new() { BackdropMaterial = "" }));
        check(JsonSerializer.Serialize(store.LoadSnapshot()) == beforeBackdrop, "invalid backdrop materials leave SQLite unchanged");
        store.SaveSettings(new());
        store.SaveSettings(new() { SidebarWidth = 312 });
        check(Math.Abs(new TermFoldStore(store.DataDirectory).LoadSettings().SidebarWidth - 312) < 0.01, "sidebar width persists across reopen");
        var beforeSidebar = JsonSerializer.Serialize(store.LoadSnapshot());
        ExpectArgument(() => store.SaveSettings(new() { SidebarWidth = 120 }));
        ExpectArgument(() => store.SaveSettings(new() { SidebarWidth = 900 }));
        ExpectArgument(() => store.SaveSettings(new() { SidebarWidth = double.NaN }));
        check(JsonSerializer.Serialize(store.LoadSnapshot()) == beforeSidebar, "invalid sidebar widths leave SQLite unchanged");
        store.SaveSettings(new());
        store.SaveSettings(new() { SidebarCollapsed = true });
        check(new TermFoldStore(store.DataDirectory).LoadSettings().SidebarCollapsed, "sidebar collapsed state persists across reopen");
        store.SaveSettings(new());
        check(defaults.Shortcuts.Count == 0, "shortcut overrides start empty");
        store.SaveSettings(new() { Shortcuts = new() { ["terminal.new"] = "Ctrl+Alt+T" } });
        check(new TermFoldStore(store.DataDirectory).LoadSettings().Shortcuts.TryGetValue("terminal.new", out var rebound) && rebound == "Ctrl+Alt+T",
            "shortcut overrides persist across reopen");
        var beforeShortcuts = JsonSerializer.Serialize(store.LoadSnapshot());
        ExpectArgument(() => store.SaveSettings(new() { Shortcuts = new() { ["terminal.new"] = "   " } }));
        ExpectArgument(() => store.SaveSettings(new() { Shortcuts = new() { [""] = "Ctrl+T" } }));
        ExpectArgument(() => store.SaveSettings(new() { Shortcuts = null! }));
        check(JsonSerializer.Serialize(store.LoadSnapshot()) == beforeShortcuts, "invalid shortcut overrides leave SQLite unchanged");
        store.SaveSettings(new());
        store.SaveSettings(new() { ShowSidebarTerminals = false });
        check(!new TermFoldStore(store.DataDirectory).LoadSettings().ShowSidebarTerminals, "sidebar terminal node setting can return to the default");
        foreach (var close in new[] { "graceful", "always", "never" })
        foreach (var restore in new[] { "ask", "auto", "never" })
        {
            store.SaveSettings(new() { CloseOnExit = close, RestoreOnHostRestart = restore, ConfirmCloseRunningSessions = false });
            var loaded = new TermFoldStore(store.DataDirectory).LoadSettings();
            check(loaded.CloseOnExit == close && loaded.RestoreOnHostRestart == restore && !loaded.ConfirmCloseRunningSessions,
                $"lifecycle SQLite settings round trip {close}/{restore}");
        }
        var before = JsonSerializer.Serialize(store.LoadSnapshot());
        foreach (var bad in new string?[] { "invalid", "", "Graceful", null })
        {
            ExpectArgument(() => store.SaveSettings(new() { CloseOnExit = bad! }));
            ExpectArgument(() => store.SaveSettings(new() { RestoreOnHostRestart = bad! }));
        }
        check(JsonSerializer.Serialize(store.LoadSnapshot()) == before, "invalid lifecycle settings leave SQLite unchanged");

        var project = new ProjectProfile("p", "history project", root);
        var tool = new ToolProfile { Id = "agent", Name = "Agent", Executable = "agent", Arguments = new() { "normal" }, ResumeArguments = new() { "resume", "--last", "id with spaces" } };
        store.SaveProject(project);
        store.SaveTool(tool);
        var loadedTool = new TermFoldStore(store.DataDirectory).LoadTools().Single(t => t.Id == tool.Id);
        check(loadedTool.ResumeArguments.SequenceEqual(tool.ResumeArguments), "explicit resume arguments persist without token changes");
        check(EnvironmentResolver.ResolveLaunch(defaults, loadedTool, project, includeProcessEnvironment: false).Arguments.SequenceEqual(tool.Arguments),
            "normal launch does not use configured resume arguments");
        before = JsonSerializer.Serialize(store.LoadSnapshot());
        foreach (var bad in new List<string>?[] { null, new() { null! }, new() { "bad\0argument" } })
            ExpectArgument(() => store.SaveTool(new() { Id = tool.Id, Name = tool.Name, ResumeArguments = bad! }));
        check(JsonSerializer.Serialize(store.LoadSnapshot()) == before, "invalid resume arguments leave SQLite unchanged");

        store.SaveSession(new() { Id = "history-ok", ProjectId = "p", ToolId = tool.Id, Title = "successful history", WorkingDirectory = root, ExitCode = 0 });
        store.SaveSession(new() { Id = "history-error", ProjectId = "p", ToolId = tool.Id, Title = "failed history", WorkingDirectory = root, ExitCode = 7 });
        store.SaveSession(new() { Id = "unrelated", ProjectId = "p", ToolId = tool.Id, WorkingDirectory = root });
        var workspace = new WorkspacePaneState
        {
            Id = "history-workspace", ProjectId = "p", Name = "retained history", SelectedSessionId = "history-error", SecondarySessionId = "history-ok",
            Panes = PaneLayout.Split(PaneLayout.Single("history-ok"), "history-ok", "history-error", "horizontal")
        };
        workspace.Panes.Ratio = 0.3;
        var layout = new SavedLayout { WorkspaceTabs = new() { workspace } };
        WorkspaceLayout.Select(layout, workspace, "p");
        WorkspaceLayout.Capture(layout);
        store.SaveLayout(layout);
        store.DeleteSession("unrelated");
        var loadedLayout = new TermFoldStore(store.DataDirectory).LoadLayout();
        WorkspaceLayout.Select(loadedLayout, WorkspaceLayout.Current(loadedLayout), "p");
        check(PaneLayout.SessionIds(loadedLayout.Panes).SequenceEqual(new[] { "history-ok", "history-error" })
            && loadedLayout.Panes?.Ratio == 0.3 && loadedLayout.Panes.Orientation == "horizontal"
            && loadedLayout.SelectedSessionId == "history-error" && loadedLayout.SecondarySessionId == "history-ok"
            && loadedLayout.WorkspaceTabs.Single().Name == "retained history",
            "exited session IDs, split ratio, titles and selection survive migration reload and unrelated deletion");
        check(store.LoadSessions("p").All(s => s.ExitCode is not null && s.WorkingDirectory == root), "exited metadata and cwd remain persisted");
        var exportPath = Path.Combine(root, "lifecycle.json");
        await store.ExportAsync(exportPath);
        var imported = new TermFoldStore(Path.Combine(root, "lifecycle-import"));
        await imported.ImportAsync(exportPath, replace: true);
        check(JsonSerializer.Serialize(imported.LoadSnapshot()) == JsonSerializer.Serialize(store.LoadSnapshot()),
            "lifecycle settings resume arguments and history layout export import round trip");
        before = JsonSerializer.Serialize(imported.LoadSnapshot());
        foreach (var property in new[] { "CloseOnExit", "RestoreOnHostRestart" })
        {
            await File.WriteAllTextAsync(exportPath, "{\"SchemaVersion\":1,\"Settings\":{\"" + property + "\":\"invalid\"}}");
            try { await imported.ImportAsync(exportPath, replace: true); throw new InvalidOperationException("Invalid lifecycle import accepted."); }
            catch (ArgumentException) { }
        }
        await File.WriteAllTextAsync(exportPath, "{\"SchemaVersion\":1,\"Tools\":[{\"Id\":\"bad\",\"Name\":\"bad\",\"ResumeArguments\":null}]}");
        try { await imported.ImportAsync(exportPath, replace: true); throw new InvalidOperationException("Null resume import accepted."); }
        catch (ArgumentException) { }
        check(JsonSerializer.Serialize(imported.LoadSnapshot()) == before, "invalid lifecycle and resume replace imports are atomic");

        // Exercise old schema-1 documents through the store's source-generated JSON path, not reflection serialization.
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = store.DatabasePath, Pooling = false }.ToString()))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "UPDATE documents SET json=$json WHERE kind='settings';";
            command.Parameters.AddWithValue("$json", "{\"Theme\":\"light\",\"FutureSetting\":true}");
            command.ExecuteNonQuery();
            command.CommandText = "UPDATE documents SET json=$json WHERE kind='tool' AND id='agent';";
            command.Parameters["$json"].Value = "{\"Id\":\"agent\",\"Name\":\"legacy\",\"Executable\":\"agent\",\"Arguments\":[\"normal\"],\"FutureToolSetting\":true}";
            command.ExecuteNonQuery();
            command.CommandText = "PRAGMA user_version;";
            check(Convert.ToInt32(command.ExecuteScalar()) == 1, "additive lifecycle fields preserve database schema 1");
        }
        var legacy = new TermFoldStore(store.DataDirectory);
        defaults = legacy.LoadSettings();
        check(defaults.Theme == "light" && defaults.CloseOnExit == "graceful" && defaults.RestoreOnHostRestart == "auto" && defaults.ConfirmCloseRunningSessions && !defaults.ShowSidebarTerminals
            && defaults.Shortcuts.Count == 0
            && legacy.LoadTools().Single(t => t.Id == "agent").ResumeArguments.Count == 0,
            "legacy schema-1 SQLite documents acquire defaults and tolerate unknown fields");
        await File.WriteAllTextAsync(exportPath, "{\"SchemaVersion\":1,\"Settings\":{\"Theme\":\"light\"},\"Tools\":[{\"Id\":\"old\",\"Name\":\"old\",\"Executable\":\"agent\"}]}");
        await imported.ImportAsync(exportPath, replace: true);
        defaults = imported.LoadSettings();
        check(defaults.CloseOnExit == "graceful" && defaults.RestoreOnHostRestart == "auto" && defaults.ConfirmCloseRunningSessions && !defaults.ShowSidebarTerminals
            && imported.LoadTools().Single().ResumeArguments.Count == 0, "legacy schema-1 snapshot imports with lifecycle defaults");
    }

    private static void ExpectArgument(Action action)
    {
        try { action(); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("Invalid lifecycle value accepted.");
    }
}
