using System.Text;
using System.Text.Json;
using TermFold.Cli;
using TermFold.Protocol;
using TermFold.SessionHost;

namespace TermFold.Tests;

public sealed class OscProgressAndMcpTests
{
    [Theory]
    [InlineData("\x1b]9;4;1;45\x07", ProgressStates.Normal, 45)]
    [InlineData("\x1b]9;4;1;150\x07", ProgressStates.Normal, 100)]
    [InlineData("\x1b]9;4;2\x1b\\", ProgressStates.Error, 100)]
    [InlineData("\x1b]9;4;2;60\x07", ProgressStates.Error, 60)]
    [InlineData("\x1b]9;4;3\x07", ProgressStates.Indeterminate, 0)]
    [InlineData("\x1b]9;4;4;80\x07", ProgressStates.Paused, 80)]
    [InlineData("\x1b]9;4;0\x07", ProgressStates.None, 0)]
    public void Osc94ParsesProgressStatesWithoutRaisingAttention(string seq, int expectedState, int expectedValue)
    {
        var tracker = new OscDirectoryTracker();
        var obs = tracker.FeedAll(Encoding.UTF8.GetBytes(seq));

        Assert.Equal(expectedState, obs.ProgressState);
        Assert.Equal(expectedValue, obs.ProgressValue);
        Assert.False(obs.Attention);
        Assert.Null(obs.Notice);
    }

    [Fact]
    public void Osc94IgnoresOutOfRangeStateAndStillAllowsPlainOsc9()
    {
        var tracker = new OscDirectoryTracker();
        var invalid = tracker.FeedAll(Encoding.UTF8.GetBytes("\x1b]9;4;99;50\x07"));
        Assert.Null(invalid.ProgressState);
        Assert.False(invalid.Attention);

        var notice = tracker.FeedAll(Encoding.UTF8.GetBytes("\x1b]9;Build done\x07"));
        Assert.True(notice.Attention);
        Assert.Equal("Build done", notice.Notice);
    }

    [Fact]
    public async Task McpInitializeAndToolsListFollowProtocol()
    {
        var bridge = new FakeMcpBridge();

        var initRaw = await McpServer.HandleLineAsync(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05"}}""",
            bridge);
        Assert.NotNull(initRaw);
        using (var initDoc = JsonDocument.Parse(initRaw!))
        {
            Assert.Equal("2.0", initDoc.RootElement.GetProperty("jsonrpc").GetString());
            Assert.Equal(1, initDoc.RootElement.GetProperty("id").GetInt32());
            Assert.Equal("termfold", initDoc.RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
        }

        // Notifications must not produce a response.
        var notifRaw = await McpServer.HandleLineAsync(
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            bridge);
        Assert.Null(notifRaw);

        var listRaw = await McpServer.HandleLineAsync(
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""",
            bridge);
        Assert.NotNull(listRaw);
        using var listDoc = JsonDocument.Parse(listRaw!);
        var tools = listDoc.RootElement.GetProperty("result").GetProperty("tools")
            .EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToHashSet();
        Assert.Contains("list_sessions", tools);
        Assert.Contains("new_session", tools);
        Assert.Contains("read_pane", tools);
        Assert.Contains("send_input", tools);
        Assert.Contains("wait_state", tools);
        Assert.Contains("notify", tools);
        Assert.Contains("explain_session", tools);
    }

    [Fact]
    public async Task McpToolCallsDispatchToBridgeAndReportErrorsCleanly()
    {
        var bridge = new FakeMcpBridge();

        var sendRaw = await McpServer.HandleLineAsync(
            """{"jsonrpc":"2.0","id":10,"method":"tools/call","params":{"name":"send_input","arguments":{"session_id":"s1","text":"dotnet test","enter":true}}}""",
            bridge);
        using (var sendDoc = JsonDocument.Parse(sendRaw!))
        {
            Assert.False(sendDoc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        }
        Assert.Equal("s1", bridge.LastWrittenSession);
        Assert.Equal("dotnet test\r", Encoding.UTF8.GetString(bridge.LastWrittenBytes));

        var readRaw = await McpServer.HandleLineAsync(
            """{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{"name":"read_pane","arguments":{"session_id":"s1","lines":20}}}""",
            bridge);
        using (var readDoc = JsonDocument.Parse(readRaw!))
        {
            var text = readDoc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString();
            Assert.Equal("line1\nline2", text);
        }

        var unknownToolRaw = await McpServer.HandleLineAsync(
            """{"jsonrpc":"2.0","id":12,"method":"tools/call","params":{"name":"no_such_tool","arguments":{}}}""",
            bridge);
        using (var errDoc = JsonDocument.Parse(unknownToolRaw!))
        {
            Assert.True(errDoc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        }

        var parseErrRaw = await McpServer.HandleLineAsync("{not valid json", bridge);
        using var parseErrDoc = JsonDocument.Parse(parseErrRaw!);
        Assert.Equal(-32700, parseErrDoc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    private sealed class FakeMcpBridge : IMcpSessionBridge
    {
        public string? LastWrittenSession { get; private set; }
        public byte[] LastWrittenBytes { get; private set; } = [];

        private readonly SessionInfo _sample = new()
        {
            Id = "s1",
            Name = "Shell",
            Executable = "pwsh",
            Arguments = [],
            WorkingDirectory = "D:\\repo",
            State = SessionStates.Running,
            AgentState = AgentStates.Idle,
            ProgressState = ProgressStates.Normal,
            ProgressValue = 50,
            Launch = new LaunchSpec { Id = "s1", Name = "Shell", Executable = "pwsh", WorkingDirectory = "D:\\repo" }
        };

        public Task<IReadOnlyList<SessionInfo>> ListAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SessionInfo>>([_sample]);

        public Task<SessionInfo> CreateAsync(LaunchSpec spec, CancellationToken ct) =>
            Task.FromResult(_sample with { Name = spec.Name, Executable = spec.Executable, Launch = spec });

        public Task<string> ReadAsync(string sessionId, int lines, CancellationToken ct) =>
            Task.FromResult("line1\nline2");

        public Task WriteInputAsync(string sessionId, byte[] data, CancellationToken ct)
        {
            LastWrittenSession = sessionId;
            LastWrittenBytes = data;
            return Task.CompletedTask;
        }

        public Task<SessionInfo> NotifyAsync(string sessionId, string message, bool attention, CancellationToken ct) =>
            Task.FromResult(_sample with { Notice = message, AgentState = attention ? AgentStates.Blocked : _sample.AgentState });

        public Task<SessionInfo?> WaitStateAsync(string sessionId, string targetState, TimeSpan timeout, CancellationToken ct) =>
            Task.FromResult<SessionInfo?>(_sample with { AgentState = targetState });
    }
}
