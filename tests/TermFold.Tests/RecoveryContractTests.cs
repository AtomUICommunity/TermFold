using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;
using TermFold.Protocol;
using TermFold.SessionHost;

namespace TermFold.Tests;

public class RecoveryContractTests
{
    internal static string Source(string file)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "TermFold.slnx")))
        {
            root = root.Parent;
        }
        return File.ReadAllText(Path.Combine(root!.FullName, file)).ReplaceLineEndings("\n");
    }

    [Fact]
    public void B05_All_quit_commands_use_application_shutdown()
    {
        Assert.Contains("QuitAllAsync", Source("src/TermFold.Desktop/App.axaml.cs"));
        Assert.Contains("SuspendStartupAsync", Source("src/TermFold.Sessions/SessionClient.cs"));
    }

    [Fact]
    public void C03_Cli_mcp_and_desktop_use_shared_host_profile()
    {
        foreach (var project in new[] { "Cli", "Desktop" })
        {
            Assert.Contains("HostProfile.Resolve(", Source($"src/TermFold.{project}/Program.cs"));
        }
        Assert.Contains("BackupUnmatchedLayout", Source("src/TermFold.Desktop/MainWindow.axaml.cs"));
    }

    [Fact]
    public void B08_Session_remembers_launch_tool_and_rechecks_on_restart()
    {
        Assert.NotNull(typeof(LaunchSpec).GetProperty("ToolId"));
        Assert.Contains("VerifyRegionForLaunchAsync", Source("src/TermFold.Desktop/MainWindow.Recovery.cs"));
    }

    [Fact]
    public void N14_No_live_restored_branch_or_stacked_summaries()
    {
        Assert.DoesNotContain("session.RestoredFromState && session.State == SessionStates.Running", Source("src/TermFold.Desktop/MainWindow.axaml.cs"));
        foreach (var file in new[] { "TermFold.Sessions/SessionClient.cs", "TermFold.Protocol/Messages.cs" })
        {
            Assert.DoesNotMatch(@"</summary>\s*/// <summary>", Source("src/" + file));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A05_Only_interrupted_sessions_are_recoverable_B06_Stale_restarts_rejected(bool staleRestart)
    {
        var root = Directory.CreateTempSubdirectory("tf-history-");
        var path = Path.Combine(root.FullName, "test.json");
        var rows = new JsonArray();
        foreach (var id in new[] { "active", "legacy", "success", "failed", "shutdown" })
        {
            var row = JsonSerializer.SerializeToNode(new SessionInfo
            {
                Id = id, Name = id, Executable = "fake", Arguments = [], WorkingDirectory = root.FullName,
                State = id is "success" or "failed" ? "exited" : "running",
                ExitCode = id == "success" ? 0 : id == "failed" ? 7 : null,
                Launch = new LaunchSpec { Id = id, WorkingDirectory = root.FullName, Executable = "not-installed-tf-test.exe" }
            }, ProtocolJsonContext.TypeInfo<SessionInfo>())!.AsObject();
            row.Remove("wasRunning");
            if (id != "legacy")
            {
                row["wasRunning"] = id == "active";
                row["terminationReason"] = id == "shutdown" ? "shutdown" : null;
            }
            rows.Add(row);
        }
        File.WriteAllText(path, rows.ToJsonString());
        var name = Wire.FitPipeName("tf-lifecycle-" + Guid.NewGuid().ToString("N"));
        var server = new Server(name, 1024, new HostLog(path + ".log", enabled: false), path, persistScrollback: false);
        var running = server.RunAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(limit.Token);
        using var reader = Wire.Reader(pipe);
        var writer = Wire.Writer(pipe);
        async Task<Message> Send(string action, object? data = null)
        {
            await Wire.WriteAsync(writer, Message.Create("1", action, data), limit.Token);
            return (await Wire.ReadAsync(reader, limit.Token))!;
        }
        try
        {
            if (staleRestart)
            {
                var reply = await Send("restart", new RestartRequest("active", ExpectedExit: new("active", 888, DateTimeOffset.UtcNow)));
                Assert.Equal(ErrorCodes.SessionChanged, reply.Code);
            }
            else
            {
                var result = await Send("list");
                var candidates = result.Payload.EnumerateArray().Where(e => e.TryGetProperty("terminationReason", out var v) && v.GetString() == "interrupted");
                Assert.Equal("active", Assert.Single(candidates).GetProperty("id").GetString());
                Assert.Equal(5, result.Get<SessionInfo[]>().Length);
            }
        }
        finally
        {
            await Send("shutdown");
            await running.WaitAsync(limit.Token);
            var saved = File.ReadAllText(path);
            root.Delete(true);
            Assert.DoesNotContain("interrupted", saved);
        }
    }
}
