using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Reflection;
using System.Threading.Channels;
using TermFold.Protocol;

// Run the actual server and named pipes in-process. Inject history changes directly so
// the test can inspect queue depth without adding a production diagnostics endpoint.
var tmp = Directory.CreateTempSubdirectory("tf-event-");
var pipe = "tf-event-" + Guid.NewGuid().ToString("N");
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
var ct = deadline.Token;
var assembly = Assembly.Load("TermFold.SessionHost");
const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
object New(string name, params object[] args) => Activator.CreateInstance(assembly.GetType("TermFold.SessionHost." + name, true)!, flags, null, args, null)!;
object Field(object owner, string name) => owner.GetType().GetField(name, flags)!.GetValue(owner)!;
var server = New("Server", pipe, 0, New("HostLog", Path.Combine(tmp.FullName, "log"), false), Path.Combine(tmp.FullName, "state"));
var history = (ConcurrentDictionary<string, SessionInfo>)Field(server, "_history");
var subscribers = (System.Collections.IDictionary)Field(server, "_eventSubscribers");
var publish = server.GetType().GetMethod("BroadcastEvent", flags)!.CreateDelegate<Action<SessionEvent>>(server);
var run = (Task)server.GetType().GetMethod("RunAsync", flags)!.Invoke(server, null)!;
void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
var session = new SessionInfo { Id = "test", Name = "initial", Arguments = [], WorkingDirectory = tmp.FullName,
    Executable = "test", Launch = new LaunchSpec { Id = "test", WorkingDirectory = tmp.FullName }, State = "exited" };
void Update(string name)
{
    session = session with { Name = name };
    history[session.Id] = session;
    publish(new SessionEvent("upsert", Session: session));
}
async Task WaitCount(int n)
{
    while (subscribers.Count != n) await Task.Delay(5, ct);
}
try
{
    using var fast = new Subscriber(pipe, ct);
    using var slow = new Subscriber(pipe, ct);
    await fast.Open();
    await slow.Open();
    var padding = new string('x', 8192);
    int peak = 0;
    for (int i = 0; i < 1024; i++)
    {
        Update(i + padding);
        var ev = await fast.Read();
        Check(ev.Kind == "upsert" && ev.Session?.Name == session.Name, "normal reader lost an event");
        foreach (object box in subscribers.Values)
        {
            var queue = (Channel<SessionEvent>)Field(box, "_queue");
            peak = Math.Max(peak, queue.Reader.Count);
        }
    }
    Check(peak == 128, $"expected bounded pressure; peak={peak}");
    Console.WriteLine($"PASS 1024 ordered normal events; stalled peak={peak}");
    history.Clear();
    publish(new SessionEvent("removed", SessionId: session.Id));
    Check((await fast.Read()).Kind == "removed", "missing removal");
    Update("latest");
    Check((await fast.Read()).Session?.Name == "latest", "missing latest");
    SessionEvent refresh;
    do { refresh = await slow.Read(); } while (refresh.Kind != "snapshot");
    Check(refresh.Sessions?.Single().Name == "latest", "stale overflow snapshot");
    Update("after-refresh");
    Check((await slow.Read()).Session?.Name == "after-refresh", "stale delta after snapshot");
    Console.WriteLine("PASS overflow resync and subsequent delta");
    slow.Dispose();
    await WaitCount(1);
    Update("missed");
    using (var reconnect = new Subscriber(pipe, ct))
        Check((await reconnect.Open()).Sessions?.Single().Name == "missed", "missing reconnect snapshot");
    fast.Dispose();
    await WaitCount(0);
    Console.WriteLine("PASS reconnect snapshot and idle disconnect cleanup");
}
finally
{
    ((CancellationTokenSource)Field(server, "_stopping")).Cancel();
    await run.WaitAsync(TimeSpan.FromSeconds(5));
    if (tmp.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetTempPath()) && tmp.Name.StartsWith("tf-event-", StringComparison.Ordinal))
        tmp.Delete(true);
}

sealed class Subscriber(string pipe, CancellationToken ct) : IDisposable
{
    readonly NamedPipeClientStream stream = new(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    StreamReader reader = null!;
    public async Task<SessionEvent> Open()
    {
        await stream.ConnectAsync(ct);
        reader = Wire.Reader(stream);
        await Wire.WriteAsync(Wire.Writer(stream), Message.Create("1", "subscribe-events"), ct);
        if ((await Wire.ReadAsync(reader, ct))?.Action != "ok") throw new IOException("subscription failed");
        var initial = await Read();
        return initial.Kind == "snapshot" ? initial : throw new IOException("missing initial snapshot");
    }
    public async Task<SessionEvent> Read() => (await Wire.ReadAsync(reader, ct))?.Get<SessionEvent>() ?? throw new EndOfStreamException();
    public void Dispose() => stream.Dispose();
}
