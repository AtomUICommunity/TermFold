using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TermFold.Protocol;
using TermFold.SessionHost;

namespace TermFold.Tests;

public sealed class ScrollbackRecoveryTests
{
    [Theory]
    [InlineData("truncated")]
    [InlineData("invalid-row")]
    [InlineData("duplicate")]
    [InlineData("locked")]
    [InlineData("missing")]
    [InlineData("complete")]
    [InlineData("empty")]
    public async Task Only_complete_history_allows_pruning(string scenario)
    {
        var root = Directory.CreateTempSubdirectory("tf-scrollback-");
        try
        {
            var path = Path.Combine(root.FullName, "state.json");
            var scrollback = Directory.CreateDirectory(path + ".scrollback");
            var known = FileFor(scrollback, "known");
            var other = FileFor(scrollback, "other");
            File.WriteAllText(known, "first");
            File.WriteAllText(other, "second");
            var session = new SessionInfo
            {
                Id = "known", Name = "test", Executable = "fake", Arguments = [], WorkingDirectory = root.FullName,
                Launch = new LaunchSpec { Id = "known", WorkingDirectory = root.FullName }
            };
            var row = JsonSerializer.Serialize(session, ProtocolJsonContext.TypeInfo<SessionInfo>());
            var original = scenario switch
            {
                "truncated" => "[" + row[..^20],
                "invalid-row" => "[" + row + ",{\"id\":\"other\"}]",
                "duplicate" => $"[{row},{row}]",
                "empty" => "[]",
                _ => $"[{row}]"
            };
            if (scenario != "missing")
            {
                File.WriteAllText(path, original);
            }
            using (var fileLock = scenario == "locked" ? File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null)
            {
                await StartAndStopAsync(path);
            }

            if (scenario is "complete" or "empty")
            {
                Assert.False(File.Exists(other));
                Assert.Equal(scenario == "complete", File.Exists(known));
                return;
            }
            Assert.Equal("first", File.ReadAllText(known));
            Assert.Equal("second", File.ReadAllText(other));
            if (scenario == "locked")
            {
                Assert.Equal(original, File.ReadAllText(path));
            }
            if (scenario is "truncated" or "invalid-row" or "duplicate")
            {
                var backup = Assert.Single(root.GetFiles("state.json.invalid-*"));
                Assert.Equal(original, File.ReadAllText(backup.FullName));
                // A clean second startup can reclaim live orphans, but the recovery copy must survive.
                await StartAndStopAsync(path);
                Assert.Equal("first", File.ReadAllText(Path.Combine(backup.FullName + ".scrollback", Path.GetFileName(known))));
                Assert.Equal("second", File.ReadAllText(Path.Combine(backup.FullName + ".scrollback", Path.GetFileName(other))));
            }
        }
        finally
        {
            root.Delete(true);
        }
    }

    private static string FileFor(DirectoryInfo directory, string id) => Path.Combine(directory.FullName,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..32] + ".bin");

    private static async Task StartAndStopAsync(string path)
    {
        var name = Wire.FitPipeName("tf-recovery-" + Guid.NewGuid().ToString("N"));
        var server = new Server(name, 1024, new HostLog(path + ".log", enabled: false), path, persistScrollback: true);
        var running = server.RunAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(limit.Token);
        using var reader = Wire.Reader(pipe);
        await Wire.WriteAsync(Wire.Writer(pipe), Message.Create("s", "shutdown"), limit.Token);
        Assert.Equal("ok", (await Wire.ReadAsync(reader, limit.Token))!.Action);
        await running.WaitAsync(limit.Token);
    }
}
