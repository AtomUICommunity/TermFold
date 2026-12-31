using TermFold.Data;

namespace TermFold.Desktop.Controls;

// Every navigation gets a new object, including a refresh or a trip from A to B and back to A.
internal sealed class SftpNavigation
{
    public SftpTarget Target { get; private set; } = new("", ".");
    public bool IsReady { get; private set; }
    public bool IsLoading { get; private set; }

    public SftpTarget Begin(string hostSpec, string directory)
    {
        IsReady = false;
        IsLoading = true;
        return Target = new(hostSpec, directory.Length == 0 ? "." : directory);
    }

    public bool Complete(SftpTarget target, bool succeeded)
    {
        if (target != Target)
        {
            return false;
        }
        IsReady = succeeded;
        IsLoading = false;
        return true;
    }
}

internal enum SftpConflictAction { Skip, Overwrite, Rename }

internal readonly record struct SftpUploadDecision(SftpConflictAction Action, bool ApplyToAll = false);

internal sealed class SftpTarget(string hostSpec, string directory)
{
    public string HostSpec { get; } = hostSpec;
    public string Directory { get; } = directory;
    public string Label => $"{CommandLineParser.Split(HostSpec).LastOrDefault()}:{Directory}";

    public string PathFor(string name) => Directory is "" or "." ? "./" + name : Directory.TrimEnd('/') + "/" + name;

    public async Task<int> UploadAsync(
        IEnumerable<string> paths,
        Func<SftpTarget, string, Task<SftpUploadDecision>> resolve,
        Func<string, string, Task<IReadOnlySet<string>>> listNames,
        Func<string, string, string, Task> upload)
    {
        SftpUploadDecision? remaining = null;
        var sent = 0;
        foreach (var path in paths)
        {
            // Recheck immediately before each transfer. The visible listing may be stale and the
            // previous upload in this batch may itself have created a name collision.
            var names = await listNames(HostSpec, Directory);
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            var destination = name;
            if (names.Contains(name))
            {
                var decision = remaining ?? await resolve(this, name);
                if (decision.ApplyToAll)
                {
                    remaining = decision;
                }
                if (decision.Action == SftpConflictAction.Skip)
                {
                    continue;
                }
                if (decision.Action == SftpConflictAction.Rename)
                {
                    var stem = Path.GetFileNameWithoutExtension(name);
                    var extension = Path.GetExtension(name);
                    for (var n = 2; names.Contains(destination); n++)
                    {
                        destination = $"{stem} ({n}){extension}";
                    }
                }
            }
            await upload(HostSpec, path, PathFor(destination));
            sent++;
        }
        return sent;
    }
}

internal sealed class SftpMetricsPolicy
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);
    internal const string Command = "if [ \"$(uname -s)\" = Linux ]; then nproc && cat /proc/loadavg && free -m; else echo TERMFOLD_UNSUPPORTED; fi";
    private readonly Dictionary<string, int> _failures = new(StringComparer.Ordinal);
    public bool CanPoll(string host) => _failures.GetValueOrDefault(host) < 2;
    public void Fail(string host) => _failures[host] = _failures.GetValueOrDefault(host) + 1;
    public void Reset(string host) => _failures.Remove(host);
    public bool Unsupported(string host) => _failures.GetValueOrDefault(host) == int.MaxValue;
    public bool Accept(string host, string output)
    {
        if (output.TrimEnd().EndsWith("TERMFOLD_UNSUPPORTED", StringComparison.Ordinal))
        {
            _failures[host] = int.MaxValue;
            return false;
        }
        Reset(host);
        return true;
    }
}
