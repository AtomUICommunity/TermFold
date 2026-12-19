using System.IO.Enumeration;
using System.Text.RegularExpressions;

namespace TermFold.Data;

public sealed record SshHostConfig(
    string Alias,
    string? HostName,
    string? User,
    int? Port,
    string? IdentityFile,
    string? ProxyJump,
    int ServerAliveInterval,
    IReadOnlyList<string> LocalForwards,
    IReadOnlyList<string> RemoteForwards,
    IReadOnlyList<string> DynamicForwards)
{
    public string EffectiveHostName => string.IsNullOrWhiteSpace(HostName) ? Alias : HostName!;
    public int EffectivePort => Port is > 0 and <= 65535 ? Port!.Value : 22;
}

public static class SshConfigParser
{
    public static IReadOnlyList<SshHostConfig> ParseFile(string path, int maxDepth = 8)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return ParseFileCore(Path.GetFullPath(path), maxDepth, visited);
    }

    public static IReadOnlyList<SshHostConfig> Parse(string text, string? baseDirectory = null, int depth = 0)
        => ParseText(text, baseDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh"), depth, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    private static IReadOnlyList<SshHostConfig> ParseFileCore(string path, int depth, HashSet<string> visited)
    {
        if (depth <= 0 || !File.Exists(path) || !visited.Add(path)) return [];
        try { return ParseText(File.ReadAllText(path), Path.GetDirectoryName(path) ?? ".", depth, visited); }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    private static IReadOnlyList<SshHostConfig> ParseText(string text, string baseDirectory, int depth, HashSet<string> visited)
    {
        var result = new List<SshHostConfig>();
        Builder? current = null;
        var aliases = new List<string>();
        void Flush()
        {
            if (current is not null)
                foreach (var alias in aliases)
                    result.Add(current.Build(alias));
            current = null;
            aliases.Clear();
        }
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = StripComment(raw).Trim();
            if (line.Length == 0) continue;
            var keyEnd = line.IndexOfAny([' ', '\t', '=']);
            var key = (keyEnd < 0 ? line : line[..keyEnd]).Trim().ToLowerInvariant();
            var value = keyEnd < 0 ? "" : line[(keyEnd + 1)..].TrimStart(' ', '\t', '=').Trim();
            if (key == "host")
            {
                Flush();
                aliases.AddRange(value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)
                    .Where(a => !a.Contains('*') && !a.Contains('?') && !a.StartsWith('!')));
                continue;
            }
            if (key == "match")
            {
                Flush();
                continue;
            }
            if (key == "include")
            {
                if (depth <= 1) continue;
                foreach (var pattern in value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
                {
                    foreach (var included in ExpandInclude(pattern, baseDirectory))
                        result.AddRange(ParseFileCore(included, depth - 1, visited));
                }
                continue;
            }
            if (aliases.Count == 0) continue;
            current ??= new Builder();
            current.Apply(key, value);
        }
        Flush();
        return result;
    }

    public static IEnumerable<string> ExpandInclude(string pattern, string baseDirectory)
    {
        var expanded = pattern.Trim().Trim('"');
        if (expanded.StartsWith("~/", StringComparison.Ordinal))
            expanded = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), expanded[2..]);
        if (!Path.IsPathRooted(expanded)) expanded = Path.Combine(baseDirectory, expanded);
        expanded = Path.GetFullPath(expanded);
        var directory = Path.GetDirectoryName(expanded);
        var filePattern = Path.GetFileName(expanded);
        if (directory is null || !Directory.Exists(directory)) yield break;
        if (!filePattern.Contains('*') && !filePattern.Contains('?'))
        {
            if (File.Exists(expanded)) yield return expanded;
            yield break;
        }
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(directory); }
        catch (IOException) { yield break; }
        catch (UnauthorizedAccessException) { yield break; }
        foreach (var file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            if (FileSystemName.MatchesSimpleExpression(filePattern, Path.GetFileName(file), ignoreCase: true))
                yield return file;
    }

    private static string StripComment(string line)
    {
        var quote = '\0';
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '"' or '\'') { quote = c; continue; }
            if (c == '#') return line[..i];
        }
        return line;
    }

    public static IReadOnlyList<string> BuildArguments(SshHostConfig config, bool includeAlias = true)
    {
        var args = new List<string>();
        if (config.Port is > 0 and <= 65535 && config.Port != 22) { args.Add("-p"); args.Add(config.Port.Value.ToString()); }
        if (!string.IsNullOrWhiteSpace(config.IdentityFile)) { args.Add("-i"); args.Add(config.IdentityFile!); }
        if (!string.IsNullOrWhiteSpace(config.ProxyJump)) { args.Add("-J"); args.Add(config.ProxyJump!); }
        if (config.ServerAliveInterval > 0) { args.Add("-o"); args.Add($"ServerAliveInterval={config.ServerAliveInterval}"); }
        foreach (var forward in config.LocalForwards) { args.Add("-L"); args.Add(forward); }
        foreach (var forward in config.RemoteForwards) { args.Add("-R"); args.Add(forward); }
        foreach (var forward in config.DynamicForwards) { args.Add("-D"); args.Add(forward); }
        if (!string.IsNullOrWhiteSpace(config.HostName))
            args.Add(string.IsNullOrWhiteSpace(config.User) ? config.HostName! : $"{config.User}@{config.HostName}");
        else if (includeAlias) args.Add(config.Alias);
        return args;
    }

    private sealed class Builder
    {
        private string? _hostName, _user, _identityFile, _proxyJump;
        private int? _port;
        private int _serverAliveInterval = 30;
        private readonly List<string> _local = [], _remote = [], _dynamic = [];

        public void Apply(string key, string value)
        {
            switch (key)
            {
                case "hostname": _hostName = value; break;
                case "user": _user = value; break;
                case "port" when int.TryParse(value, out var port): _port = port; break;
                case "identityfile": _identityFile = value; break;
                case "proxyjump": _proxyJump = value; break;
                case "serveraliveinterval" when int.TryParse(value, out var interval): _serverAliveInterval = interval; break;
                case "localforward": _local.Add(value); break;
                case "remoteforward": _remote.Add(value); break;
                case "dynamicforward": _dynamic.Add(value); break;
            }
        }

        public SshHostConfig Build(string alias) => new(
            alias, _hostName, _user, _port, _identityFile, _proxyJump, _serverAliveInterval,
            _local.ToArray(), _remote.ToArray(), _dynamic.ToArray());
    }
}
