using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using TermFold.Protocol;

if (args is ["--worker"])
{
    Console.WriteLine($"READY:{Environment.ProcessId}!");
    while (Console.ReadLine() is { } line)
    {
        if (line == "burst")
        {
            var data = new string('X', 88);
            for (int i = 0; i < 65536; ++i)
            {
                Console.WriteLine($"{i:D5}:{data}");
                if (i == 4096) File.WriteAllText("started", "");
                if (i % 256 == 0) Thread.Sleep(3);
            }
            File.WriteAllText("finished", "");
        }
        else Console.WriteLine($"ACK:{line}!");
    }
    return;
}

if (args is not [var hostPath]) throw new ArgumentException("HostRace <published Native AOT SessionHost executable>");
hostPath = Path.GetFullPath(hostPath);
if (!File.Exists(hostPath) || Path.GetExtension(hostPath).Equals(".dll", StringComparison.OrdinalIgnoreCase)
    || File.Exists(Path.ChangeExtension(hostPath, ".runtimeconfig.json")))
    throw new ArgumentException("Expected the Native AOT SessionHost publish output");
using (var binary = File.OpenRead(hostPath))
    Console.WriteLine($"SessionHost: {hostPath} SHA256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(binary))}");
var root = Directory.CreateTempSubdirectory("tf-race-");
var pipe = "tf-race-" + Guid.NewGuid().ToString("N");
string Local(string name) => Path.Combine(root.FullName, name);
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
var ct = deadline.Token;
var exe = Path.Combine(AppContext.BaseDirectory, "HostRace" + (OperatingSystem.IsWindows() ? ".exe" : ""));
Process Start() => Process.Start(new ProcessStartInfo(hostPath)
{
    WorkingDirectory = root.FullName, UseShellExecute = false,
    ArgumentList = { "--pipe", pipe,
        "--state", Local("state.json"), "--log", Local("host.log") }
})!;

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

async Task<Message> Call(string action, object? payload = null)
{
    using var link = new Link(pipe);
    var result = await link.Open(action, payload, ct);
    Require(result.Action == "ok", $"{action}: {result.Code} {result.Error}");
    return result;
}

async Task<SessionInfo> Create(string id) => (await Call("create", new LaunchSpec
{
    Id = id, Executable = exe, Arguments = ["--worker"], WorkingDirectory = root.FullName
})).Get<SessionInfo>();

async Task<Link> Attach(SessionInfo expected)
{
    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
    timeout.CancelAfter(5000);
    while (true)
    {
        var link = new Link(pipe);
        try
        {
            var response = await link.Open("attach", new SessionId(expected.Id), timeout.Token);
            if (response.Code != ErrorCodes.AlreadyAttached)
            {
                Require(response.Action == "ok" && response.Get<AttachResult>().Session.Pid == expected.Pid,
                    $"stale or failed attach: {response.Code}, expected {expected.Pid}");
                await link.Expect($"READY:{expected.Pid}!", timeout.Token);
                return link;
            }
        }
        catch { link.Dispose(); throw; }
        link.Dispose();
        await Task.Delay(10, timeout.Token);
    }
}

var host = Start();
try
{
    Require((await Call("ping")).Get<HostInfo>().ProcessId == host.Id, "host mismatch");
    var active = await Create("active");
    int old = 0, busy = 0, next = 0, detaching = 0;
    for (var i = 0; i < 100; ++i)
    {
        var restart = Call("restart", new RestartRequest(active.Id));
        using (var contender = new Link(pipe))
        {
            var race = contender.Open("attach", new SessionId(active.Id), ct);
            await Task.WhenAll(restart, race);
            var replacement = (await restart).Get<SessionInfo>();
            var response = await race;
            if (response.Code == ErrorCodes.Restarting) busy++;
            else if (response.Code == ErrorCodes.AlreadyAttached && i > 0) detaching++;
            else
            {
                Require(response.Action == "ok", $"round {i}: {response.Code} {response.Error}");
                var pid = response.Get<AttachResult>().Session.Pid;
                if (pid == active.Pid) old++;
                else if (pid == replacement.Pid) next++;
                else throw new InvalidOperationException($"unexpected PID: {pid}");
            }
            active = replacement;
        }
        using var current = await Attach(active);
        var listed = (await Call("list")).Get<SessionInfo[]>().Single();
        Require(listed.Id == active.Id && listed.Pid == active.Pid && listed.State == "running", $"invalid list at {i}");
    }
    Require(busy > 0, "no overlapping restart observed");
    Console.WriteLine($"T04 PASS 100 restarts: old={old}, restarting={busy}, new={next}, detaching={detaching}; 100 confirmed post-restart PTYs");

    var slow = await Create("slow");
    using (var stalled = await Attach(slow))
    using (var fast = await Attach(active))
    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
    {
        timeout.CancelAfter(30000);
        await stalled.Input("burst", timeout.Token);
        while (!File.Exists(Local("started"))) await Task.Delay(5, timeout.Token);
        int count = 0;
        double worst = 0;
        while (!File.Exists(Local("finished")))
        {
            var clock = Stopwatch.StartNew();
            await fast.Input(count.ToString(), timeout.Token);
            await fast.Expect($"ACK:{count}!", timeout.Token);
            worst = Math.Max(worst, clock.Elapsed.TotalMilliseconds);
            count++;
            await Task.Delay(15, timeout.Token);
        }
        Require(count > 0, "no overlapping probes");
        Console.WriteLine($"T10 PASS 65536 lines, {count} probes, max={worst:F1} ms");
    }

    Require(File.Exists(Local("state.json")), "no saved state");
    host.Kill(entireProcessTree: true);
    await host.WaitForExitAsync(ct);
    host.Dispose();
    host = Start();
    Require((await Call("ping")).Get<HostInfo>().ProcessId == host.Id, "replacement host mismatch");
    var restored = (await Call("list")).Get<SessionInfo[]>();
    Require(restored.Select(x => x.Id).Order().SequenceEqual(new[] { "active", "slow" }) &&
        restored.All(x => x.RestoredFromState && x.State == "exited" && x.Pid == 0 && x.ExitCode != 0), "bad recovery");
    var resumed = (await Call("restart", new RestartRequest(active.Id))).Get<SessionInfo>();
    using (await Attach(resumed)) { }
    Console.WriteLine($"T11 PASS {restored.Length} interrupted records, exit={restored[0].ExitCode}, restart verified");
    await Call("shutdown");
    await host.WaitForExitAsync(ct);
}
finally
{
    if (!host.HasExited) host.Kill(entireProcessTree: true);
    host.WaitForExit();
    host.Dispose();
    if (root.Name.StartsWith("tf-race-", StringComparison.Ordinal) && root.Parent!.FullName == Path.TrimEndingDirectorySeparator(Path.GetTempPath()))
        root.Delete(recursive: true);
}

sealed class Link(string pipe) : IDisposable
{
    readonly NamedPipeClientStream stream = new(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    StreamReader reader = null!;
    StreamWriter writer = null!;
    public async Task<Message> Open(string action, object? payload, CancellationToken ct)
    {
        await stream.ConnectAsync(10000, ct);
        reader = Wire.Reader(stream);
        writer = Wire.Writer(stream);
        await Wire.WriteAsync(writer, Message.Create("1", action, payload), ct);
        return await Wire.ReadAsync(reader, ct) ?? throw new EndOfStreamException(action);
    }
    public Task Input(string line, CancellationToken ct) => Wire.WriteAsync(writer,
        Message.Create(null, "input", new InputRequest(Encoding.UTF8.GetBytes(line + "\r"))), ct);
    public async Task Expect(string marker, CancellationToken ct)
    {
        var text = "";
        while (await Wire.ReadAsync(reader, ct) is { Action: "output" } frame)
        {
            text += Encoding.ASCII.GetString(frame.Get<OutputFrame>().Data);
            if (text.Contains(marker, StringComparison.Ordinal)) return;
            if (text.Length > marker.Length) text = text[^marker.Length..];
        }
        throw new EndOfStreamException(marker);
    }
    public void Dispose() => stream.Dispose();
}
