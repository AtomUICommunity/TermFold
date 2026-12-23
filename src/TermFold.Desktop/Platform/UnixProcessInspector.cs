using System.Diagnostics;

namespace TermFold.Desktop.Platform;

/// <summary>
/// Finds descendant process command lines on macOS and Linux using POSIX <c>ps</c>.
/// </summary>
internal static class UnixProcessInspector
{
    public static string? TryFindDescendantCommandLine(int rootPid, string executableName)
    {
        if (OperatingSystem.IsWindows() || rootPid <= 0 || string.IsNullOrWhiteSpace(executableName)) return null;
        try
        {
            var start = new ProcessStartInfo("ps")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.ArgumentList.Add("-eo");
            start.ArgumentList.Add("pid=,ppid=,args=");
            using var process = Process.Start(start);
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(1500) || process.ExitCode != 0) return null;
            return ParsePsTable(output, rootPid, executableName);
        }
        catch { return null; }
    }

    internal static string? ParsePsTable(string psOutput, int rootPid, string executableName)
    {
        if (string.IsNullOrWhiteSpace(psOutput) || rootPid <= 0 || string.IsNullOrWhiteSpace(executableName))
            return null;

        var children = new Dictionary<int, List<(int Pid, string Args)>>();
        foreach (var rawLine in psOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;
            var firstSpace = line.IndexOfAny([' ', '\t']);
            if (firstSpace <= 0 || !int.TryParse(line[..firstSpace], out var pid)) continue;
            var rest = line[firstSpace..].TrimStart();
            var secondSpace = rest.IndexOfAny([' ', '\t']);
            if (secondSpace <= 0 || !int.TryParse(rest[..secondSpace], out var ppid)) continue;
            var args = rest[secondSpace..].TrimStart();
            if (args.Length == 0) continue;
            if (!children.TryGetValue(ppid, out var list))
            {
                list = new List<(int, string)>();
                children[ppid] = list;
            }
            list.Add((pid, args));
        }

        var queue = new Queue<int>();
        var visited = new HashSet<int> { rootPid };
        queue.Enqueue(rootPid);
        while (queue.Count > 0)
        {
            var pid = queue.Dequeue();
            if (!children.TryGetValue(pid, out var list)) continue;
            foreach (var (childPid, args) in list)
            {
                if (!visited.Add(childPid)) continue;
                var firstToken = args.Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries)[0];
                var baseName = Path.GetFileName(firstToken);
                if (string.Equals(baseName, executableName, StringComparison.Ordinal))
                    return args;
                queue.Enqueue(childPid);
            }
        }
        return null;
    }
}
