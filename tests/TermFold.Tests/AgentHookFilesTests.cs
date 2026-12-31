using System.Text;
using System.Text.Json.Nodes;
using TermFold.Data;
using AgentHooks = TermFold.Cli.AgentHooks;

namespace TermFold.Tests;

public sealed class AgentHookFilesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("tf-hookfiles-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private string Write(string name, string text)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes(text));
        return path;
    }

    private static void Apply(string kind, string path, bool uninstall) => AgentHookFiles.Write(AgentHookFiles.Plan(kind, path, uninstall));

    public static TheoryData<string, string> Files => new()
    {
        { "claude", "{\n    \"model\": \"名稱\",\n  \"hooks\": { \"Stop\": [ { \"hooks\": [ { \"type\": \"command\", \"command\": \"mine\" } ] } ] }\n}" },
        { "claude", "\uFEFF{\r\n\t\"a\": 1\r\n}\r\n" },
        { "gemini", "{}" },
        { "codex", "model = \"x\"\r\nnotify = [\r\n  \"notify-send\", # mine\r\n  'C:\\tools\\a b.exe',\r\n]\r\n\r\n[t]\r\nk = 1\r\n" },
        { "codex", "[t]\nnotify = 1" },
        { "codex", "" },
    };

    [Theory]
    [MemberData(nameof(Files))]
    public void B09_install_then_uninstall_gives_back_the_same_bytes(string kind, string text)
    {
        var path = Write("settings", text);
        var before = File.ReadAllBytes(path);
        Apply(kind, path, uninstall: false);
        Assert.NotEqual(before, File.ReadAllBytes(path));
        if (text.Contains("\r\n"))
        {
            Assert.DoesNotContain("\n", File.ReadAllText(path).Replace("\r\n", ""));
        }
        var installed = File.ReadAllBytes(path);
        Apply(kind, path, uninstall: false);
        Assert.Equal(installed, File.ReadAllBytes(path));
        Apply(kind, path, uninstall: true);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Single(Directory.GetFiles(_root));
    }

    [Theory]
    [InlineData("claude")]
    [InlineData("codex")]
    public void B09_a_file_that_did_not_exist_is_gone_after_uninstall(string kind)
    {
        var path = Path.Combine(_root, "new", "settings");
        Apply(kind, path, uninstall: false);
        Assert.True(File.Exists(path));
        Apply(kind, path, uninstall: true);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public void B09_a_hook_of_the_user_in_our_group_and_later_edits_stay()
    {
        var path = Write("settings.json", "{}");
        Apply("claude", path, uninstall: false);
        var root = JsonNode.Parse(File.ReadAllText(path))!;
        ((JsonArray)root["hooks"]!["Stop"]![0]!["hooks"]!).Add((JsonNode)new JsonObject { ["type"] = "command", ["command"] = "mine" });
        root["theme"] = "dark";
        File.WriteAllText(path, root.ToJsonString());
        Apply("claude", path, uninstall: true);
        var left = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal("dark", left["theme"]!.GetValue<string>());
        Assert.Equal("mine", left["hooks"]!["Stop"]![0]!["hooks"]!.AsArray().Single()!["command"]!.GetValue<string>());
        Assert.Single(left["hooks"]!.AsObject());
    }

    [Theory]
    [InlineData("claude", "{ broken")]
    [InlineData("claude", "{\"hooks\": []}")]
    [InlineData("codex", "notify = [\"a\", 1]\n")]
    [InlineData("codex", "notify = [\"a\"\n[t]\n")]
    public void B09_a_file_that_cannot_be_read_is_left_alone(string kind, string text)
    {
        var path = Write("settings", text);
        Assert.Throws<InvalidDataException>(() => AgentHookFiles.Plan(kind, path, uninstall: false));
        Assert.Equal(1, AgentHooks.Install(kind, path, preview: false, uninstall: false));
        Assert.Equal(text, File.ReadAllText(path));
    }

    [Fact]
    public void B09_a_multi_line_notify_is_chained_as_a_whole_and_a_preview_writes_nothing()
    {
        const string text = "notify = [\n  \"notify-send\",\n  \"Codex\",\n]\nmodel = \"x\"\n";
        var path = Write("config.toml", text);
        var change = AgentHookFiles.Plan("codex", path, uninstall: false);
        Assert.Equal("notify = [\"termfold\", \"hook\", \"codex-chain\", \"--\", \"notify-send\", \"Codex\"]\nmodel = \"x\"\n", change.After);
        Assert.Equal(text, File.ReadAllText(path));
        Assert.Equal("conflict", AgentIntegration.DetectCodex(path).State);
    }

    [Fact]
    public async Task B09_the_users_notification_still_runs_outside_TermFold()
    {
        var marker = Path.Combine(_root, "notified");
        var saved = Environment.GetEnvironmentVariable("TERMFOLD_SESSION_ID");
        Environment.SetEnvironmentVariable("TERMFOLD_SESSION_ID", null);
        try
        {
            string[] mine = OperatingSystem.IsWindows() ? ["cmd.exe", "/d", "/c", "echo x>" + marker + "&rem"] : ["/bin/sh", "-c", "touch '" + marker + "'"];
            Assert.Equal(0, await AgentHooks.RunAsync("tf-none-" + Guid.NewGuid().ToString("N"), ["codex-chain", "--", .. mine, "{}"]));
            for (var i = 0; i < 100 && !File.Exists(marker); i++)
            {
                await Task.Delay(50);
            }
            Assert.True(File.Exists(marker));
        }
        finally { Environment.SetEnvironmentVariable("TERMFOLD_SESSION_ID", saved); }
    }
}
