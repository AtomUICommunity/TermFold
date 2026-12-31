using System.Diagnostics;
using System.Text.Json;
using TermFold.SessionHost;

// Loads and saves the host's session list with damaged, legacy and large state files.
var directory = Directory.CreateTempSubdirectory("termfold-recovery-").FullName;
void Check(bool ok, string message) { if (!ok) { throw new InvalidOperationException(message); } }
string Row(string id) => "{\"id\":\"" + id + "\",\"name\":\"test\",\"executable\":\"test\",\"arguments\":[],\"workingDirectory\":\".\","
    + "\"launch\":{\"environment\":{},\"arguments\":[],\"resumeArguments\":[],\"name\":\"test\",\"executable\":\"test\",\"workingDirectory\":\".\"}}";
try
{
    // A directory cannot be written as a log file; that must not throw.
    new HostLog(directory).Write("directory is not a writable log file");
    var logPath = Path.Combine(directory, "test.log");
    var log = new HostLog(logPath);
    Server Open(string file) => new("unused", 0, log, file);

    var mixed = $"[{Row("a")},42,null,{Row("a")},{{}},{Row("b")}]";
    foreach (var sample in new[] { "[broken", "[null,42]", "null", "[]", mixed })
    {
        var path = Path.Combine(directory, Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, sample);
        var server = Open(path);
        server.LoadState();
        server.MarkDirty();
        server.SaveState();
        server.SaveState();
        using var saved = JsonDocument.Parse(File.ReadAllText(path));
        var rows = saved.RootElement.EnumerateArray().ToArray();
        if (sample == mixed)
        {
            Check(rows.Select(r => r.GetProperty("id").GetString()).Order().SequenceEqual(["a", "b"])
                && rows.All(r => r.GetProperty("state").GetString() == "exited" && r.GetProperty("restoredFromState").GetBoolean()), "mixed recovery failed");
        }
        else
        {
            Check(rows.Length == 0, "state not saved");
        }
        var copies = Directory.GetFiles(directory, Path.GetFileName(path) + ".invalid-*");
        Check(sample == "[]" ? copies.Length == 0 : copies.Length == 1 && File.ReadAllText(copies[0]) == sample, "the damaged original was not preserved");
        Console.WriteLine("PASS recovery");
    }

    var retry = Path.Combine(directory, "retry.json");
    File.WriteAllText(retry, "[broken");
    var blocked = Open(retry);
    blocked.LoadState();
    blocked.MarkDirty();
    Directory.CreateDirectory(retry + ".tmp");
    blocked.SaveState();
    Check(File.ReadAllText(retry) == "[broken" && File.ReadAllLines(logPath).Any(l => l.Contains("state save: ") && !l.Contains("state save: preserved")),
        "failed write not diagnosed");
    Directory.Delete(retry + ".tmp");
    blocked.SaveState();
    Check(File.ReadAllText(retry) == "[]" && Directory.GetFiles(directory, "retry.json.invalid-*").Length == 1, "retry failed");
    Console.WriteLine("PASS write failure and retry");

    var legacy = Path.Combine(directory, "legacy.json");
    var key = "TF_TEST_" + Guid.NewGuid().ToString("N");
    File.WriteAllText(legacy, "[" + Row("a").Replace("\"environment\":{}",
        "\"environment\":{\"" + key + "\":\"process\",\"" + key + "_PROXY\":\"http://proxy.invalid\",\"" + key + "_REMOVE\":\"\"}") + "]");
    Environment.SetEnvironmentVariable(key, "process");
    for (var pass = 0; pass < 2; pass++)
    {
        var server = Open(legacy);
        server.LoadState();
        server.MarkDirty();
        server.SaveState();
        using var saved = JsonDocument.Parse(File.ReadAllText(legacy));
        var environment = saved.RootElement.EnumerateArray().Single().GetProperty("launch").GetProperty("environment").EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.GetString());
        Check(environment.Count == 2 && environment[key + "_PROXY"] == "http://proxy.invalid" && environment[key + "_REMOVE"] == "", "legacy environment changed");
    }
    Console.WriteLine("PASS legacy environment compatibility");

    foreach (var n in new[] { 100, 1000, 10000 })
    {
        var path = Path.Combine(directory, n + ".json");
        File.WriteAllText(path, "[" + string.Join(",", Enumerable.Range(1, n).Select(i => Row(i.ToString()))) + "]");
        var server = Open(path);
        var timer = Stopwatch.StartNew();
        server.LoadState();
        var load = timer.ElapsedMilliseconds;
        server.MarkDirty();
        timer.Restart();
        server.SaveState();
        var save = timer.ElapsedMilliseconds;
        using var saved = JsonDocument.Parse(File.ReadAllText(path));
        Check(saved.RootElement.GetArrayLength() == n && saved.RootElement[0].GetProperty("restoredFromState").GetBoolean(), "roundtrip failed");
        Console.WriteLine($"PASS n={n} load={load}ms save={save}ms");
    }
}
finally
{
    Directory.Delete(directory, recursive: true);
}
