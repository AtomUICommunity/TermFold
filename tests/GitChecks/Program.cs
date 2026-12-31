using System.Diagnostics;
using TermFold.Data;
using TermFold.Desktop;

var root = Directory.CreateTempSubdirectory("tf-git-");
try
{
    string Init(string branch)
    {
        var dir = root.CreateSubdirectory(branch).FullName;
        var start = new ProcessStartInfo("git") { WorkingDirectory = dir, UseShellExecute = false,
            ArgumentList = { "init", "-q", "-b", branch } };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        using var p = Process.Start(start)!;
        p.WaitForExit();
        if (p.ExitCode != 0) throw new Exception("git init failed");
        return dir;
    }
    var a = Init("alpha");
    var b = Init("beta");
    var big = Init("large");
    // Each entry is about 128 bytes; together they must exceed the 256 KB output cap in ProcessRunner.
    for (int i = 0; i < 2600; i++) File.WriteAllText(Path.Combine(big, $"{i:0000}-{new string('x', 115)}.txt"), "");
    var status = await new TermFold.Data.GitService().GetStatusAsync(big);
    int invalid = status.Entries.Count(e => !File.Exists(Path.Combine(big, e.Path)));
    Console.WriteLine($"T08 truncated={status.Truncated} entries={status.Entries.Count} invalid={invalid}");
    bool switched = await new MainWindow().CheckSwitches(a,b);
    return status.Succeeded && status.Truncated && status.Entries.Count > 0 && invalid == 0 && switched ? 0 : 1;
}
finally
{
    if (root.Parent!.FullName == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) && root.Name.StartsWith("tf-git-"))
    {
        foreach (var file in root.EnumerateFiles("*", SearchOption.AllDirectories))
        {
            if (file.IsReadOnly)
            {
                file.IsReadOnly = false;
            }
        }
        root.Delete(true);
    }
}
