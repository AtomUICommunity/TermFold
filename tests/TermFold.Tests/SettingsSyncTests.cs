using System.Text.Json;
using TermFold.Data;

namespace TermFold.Tests;

public sealed class SettingsSyncTests
{
    private static string NewTempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"tf-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Cleanup(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }

    [Fact]
    public async Task Export_import_round_trip_preserves_portable_fields_and_local_paths()
    {
        var root = NewTempDir("sync");
        try
        {
            var sourceStore = new TermFoldStore(Path.Combine(root, "source"));
            var source = new AppSettings
            {
                Theme = "light",
                FontSize = 17,
                ScrollbackLines = 12345,
                Language = "en-US",
                EnableTerminalImages = false,
                TerminalBackgroundImage = @"C:\local\bg.png",
                GlobalProxy = "http://user:secret@proxy.local:8080",
                GlobalEnvironment = new Dictionary<string, string> { ["API_TOKEN"] = "super-secret-token" },
                ErrorExplainCommand = @"C:\local\tools\explain.exe",
                GlobalHotkey = "Ctrl+Alt+Space",
                Worktrees = { new ManagedWorktree { Path = @"C:\repo-wt", Repository = @"C:\repo", Branch = "tf/x" } },
                SshHosts = { new SshHostMetadata { HostAlias = "local-box", Group = "Local" } },
                Shortcuts = new Dictionary<string, string> { ["terminal.new"] = "Ctrl+Alt+T" },
                CommandTemplates =
                {
                    new CommandTemplate { Id = "g1", Name = "Global One", Command = "echo global", Scope = "global" },
                    new CommandTemplate { Id = "p1", Name = "Project One", Command = "echo project", Scope = "project", ScopeId = "proj" }
                },
                LayoutTemplates =
                {
                    new LayoutTemplate { Id = "l1", Name = "Two", PaneCount = 2, Preset = "grid" }
                }
            };
            sourceStore.SaveSettings(source);
            var path = Path.Combine(root, "portable", "termfold-config.json");
            await new SettingsSyncService(sourceStore).ExportToFileAsync(path);
            var json = await File.ReadAllTextAsync(path);
            Assert.DoesNotContain("super-secret-token", json);
            Assert.DoesNotContain("proxy.local", json);
            Assert.DoesNotContain(@"C:\local\bg.png", json);
            Assert.DoesNotContain(@"C:\repo-wt", json);
            Assert.Contains("\"SchemaVersion\": 1", json);
            Assert.Contains("\"FontSize\": 17", json);

            var destinationStore = new TermFoldStore(Path.Combine(root, "destination"));
            var destination = new AppSettings
            {
                FontSize = 11,
                Theme = "dark",
                TerminalBackgroundImage = @"D:\dest\wallpaper.png",
                GlobalProxy = "http://dest-proxy:9000",
                GlobalEnvironment = new Dictionary<string, string> { ["LOCAL_SECRET"] = "keep-me" },
                ErrorExplainCommand = @"D:\dest\explain.cmd",
                GlobalHotkey = "Ctrl+Shift+F12",
                Worktrees = { new ManagedWorktree { Path = @"D:\dest-wt", Repository = @"D:\dest-repo", Branch = "tf/y" } },
                SshHosts = { new SshHostMetadata { HostAlias = "dest-box", Group = "Dest" } },
                CommandTemplates =
                {
                    new CommandTemplate { Id = "p2", Name = "Dest Project", Command = "echo dest", Scope = "project", ScopeId = "dest-proj" }
                }
            };
            destinationStore.SaveSettings(destination);

            var imported = await new SettingsSyncService(destinationStore).ImportFromFileAsync(path, overwriteKeybindings: true);
            var loaded = destinationStore.LoadSettings();
            Assert.Equal(17, loaded.FontSize);
            Assert.Equal("light", loaded.Theme);
            Assert.Equal(12345, loaded.ScrollbackLines);
            Assert.False(loaded.EnableTerminalImages);
            Assert.Equal(@"D:\dest\wallpaper.png", loaded.TerminalBackgroundImage);
            Assert.Equal("http://dest-proxy:9000", loaded.GlobalProxy);
            Assert.Equal("keep-me", loaded.GlobalEnvironment["LOCAL_SECRET"]);
            Assert.Equal(@"D:\dest\explain.cmd", loaded.ErrorExplainCommand);
            Assert.Equal("Ctrl+Shift+F12", loaded.GlobalHotkey);
            Assert.Equal(@"D:\dest-wt", loaded.Worktrees.Single().Path);
            Assert.Equal("dest-box", loaded.SshHosts.Single().HostAlias);
            Assert.Equal("Ctrl+Alt+T", loaded.Shortcuts["terminal.new"]);
            Assert.Contains(loaded.CommandTemplates, t => t.Id == "g1" && t.Scope == "global");
            Assert.Contains(loaded.CommandTemplates, t => t.Id == "p2" && t.Scope == "project");
            Assert.DoesNotContain(loaded.CommandTemplates, t => t.Id == "p1");
            Assert.Contains(loaded.LayoutTemplates, t => t.Id == "l1");
            Assert.Equal(17, imported.FontSize);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public async Task Import_can_preserve_existing_keybindings_when_not_overwriting()
    {
        var root = NewTempDir("sync-keys");
        try
        {
            var sourceStore = new TermFoldStore(Path.Combine(root, "src"));
            sourceStore.SaveSettings(new AppSettings
            {
                Shortcuts = new Dictionary<string, string>
                {
                    ["terminal.new"] = "Ctrl+Alt+T",
                    ["workspace.new"] = "Ctrl+Alt+N"
                }
            });
            var path = Path.Combine(root, "keys.json");
            await new SettingsSyncService(sourceStore).ExportToFileAsync(path);

            var destStore = new TermFoldStore(Path.Combine(root, "dst"));
            destStore.SaveSettings(new AppSettings
            {
                Shortcuts = new Dictionary<string, string> { ["terminal.new"] = "Ctrl+F1" }
            });
            await new SettingsSyncService(destStore).ImportFromFileAsync(path, overwriteKeybindings: false);
            var loaded = destStore.LoadSettings();
            Assert.Equal("Ctrl+F1", loaded.Shortcuts["terminal.new"]);
            Assert.Equal("Ctrl+Alt+N", loaded.Shortcuts["workspace.new"]);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public async Task Import_rejects_oversized_and_unsupported_bundle_files()
    {
        var root = NewTempDir("sync-bad");
        try
        {
            var store = new TermFoldStore(Path.Combine(root, "data"));
            var service = new SettingsSyncService(store);
            var big = Path.Combine(root, "big.json");
            await File.WriteAllTextAsync(big, new string(' ', (int)SettingsSyncService.MaxFileBytes + 1));
            await Assert.ThrowsAsync<InvalidDataException>(() => service.ImportFromFileAsync(big, true));

            var badVersion = Path.Combine(root, "v2.json");
            await File.WriteAllTextAsync(badVersion, "{\"SchemaVersion\":2,\"Settings\":{}}");
            await Assert.ThrowsAsync<InvalidDataException>(() => service.ImportFromFileAsync(badVersion, true));

            var malformed = Path.Combine(root, "bad.json");
            await File.WriteAllTextAsync(malformed, "{not json");
            await Assert.ThrowsAsync<InvalidDataException>(() => service.ImportFromFileAsync(malformed, true));
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public void Bundle_is_registered_in_aot_json_context_and_defaults_are_backward_compatible()
    {
        Assert.NotNull(DataJsonContext.Instance.GetTypeInfo(typeof(SettingsSyncBundle)));
        var bundle = new SettingsSyncBundle();
        Assert.Equal(1, bundle.SchemaVersion);
        var json = JsonSerializer.Serialize(bundle, DataJsonContext.Instance.SettingsSyncBundle);
        var back = JsonSerializer.Deserialize(json, DataJsonContext.Instance.SettingsSyncBundle)!;
        Assert.Equal(1, back.SchemaVersion);
        Assert.True(new AppSettings().EnableTerminalImages);
        Assert.Empty(new AppSettings().SshHosts);
    }

    [Fact]
    public void Sixel_and_kitty_escape_sequences_parse_without_throwing()
    {
        for (var i = 0; i < 20; i++)
        {
            var options = new XTerm.Options.TerminalOptions { Rows = 24, Cols = 80 };
            var terminal = new XTerm.Terminal(options);
            var sixel = "\u001bPq\"1;1;4;4#0;2;100;0;0#1~~@@vv@@~~\u001b\\";
            var kitty = "\u001b_Ga=T,f=32,s=1,v=1;AAAA\u001b\\";
            var kittyDelete = "\u001b_Ga=d,d=A\u001b\\";
            Assert.Null(Record.Exception(() =>
            {
                terminal.Write(sixel);
                terminal.Write(kitty);
                terminal.Write(kittyDelete);
                terminal.Write("ok\r\n");
            }));
            Assert.NotNull(terminal.Buffer);
        }
    }
}
