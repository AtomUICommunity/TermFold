using System.Net;

namespace TermFold.Data;

/// <summary>Country or region entry used by pre-launch egress region detection.</summary>
public sealed record RegionEntry(string Code, string NameZh, string NameEn);

/// <summary>Result of a pre-launch egress IP region check.</summary>
public sealed record RegionCheckResult(bool Checked, bool Allowed, string? DetectedRegion, string? ProxyUrl);

public enum RegionCheckFailure { EmptyAllowlist, InvalidProxy, ProbeFailed, Timeout, NotAllowed }

/// <summary>Only safe diagnostics go to callers. Transport exceptions can contain proxy credentials.</summary>
public sealed class RegionCheckException(
    RegionCheckFailure failure, string toolName, string? detectedRegion, string? proxyUrl,
    IReadOnlyList<string> allowedRegions) : InvalidOperationException($"Region check failed ({failure}).")
{
    public RegionCheckFailure Failure { get; } = failure;
    public string ToolName { get; } = toolName;
    public string? DetectedRegion { get; } = detectedRegion;
    public string? ProxyUrl { get; } = proxyUrl;
    public IReadOnlyList<string> AllowedRegions { get; } = allowedRegions;
}

/// <summary>
/// Per-CLI pre-launch egress IP region detection. Resolves the exact proxy environment the CLI will use
/// (HTTPS_PROXY / HTTP_PROXY / ALL_PROXY, or direct connection if unset), probes the real egress country code,
/// and blocks launch unless the detected code is in the tool's allowlist.
/// </summary>
public static class RegionGuard
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);

    public static IReadOnlyList<RegionEntry> Catalog { get; } =
    [
        new("TW", "台湾", "Taiwan"),
        new("US", "美国", "United States"),
        new("JP", "日本", "Japan"),
        new("SG", "新加坡", "Singapore"),
        new("KR", "韩国", "South Korea"),
        new("HK", "香港", "Hong Kong"),
        new("MO", "澳门", "Macau"),
        new("GB", "英国", "United Kingdom"),
        new("DE", "德国", "Germany"),
        new("CA", "加拿大", "Canada"),
        new("AU", "澳大利亚", "Australia"),
        new("FR", "法国", "France"),
        new("NL", "荷兰", "Netherlands"),
        new("CH", "瑞士", "Switzerland"),
        new("SE", "瑞典", "Sweden"),
        new("NO", "挪威", "Norway"),
        new("FI", "芬兰", "Finland"),
        new("IE", "爱尔兰", "Ireland"),
        new("IT", "意大利", "Italy"),
        new("ES", "西班牙", "Spain"),
        new("PT", "葡萄牙", "Portugal"),
        new("PL", "波兰", "Poland"),
        new("IN", "印度", "India"),
        new("MY", "马来西亚", "Malaysia"),
        new("TH", "泰国", "Thailand"),
        new("VN", "越南", "Vietnam"),
        new("ID", "印度尼西亚", "Indonesia"),
        new("PH", "菲律宾", "Philippines"),
        new("NZ", "新西兰", "New Zealand"),
        new("BR", "巴西", "Brazil"),
        new("MX", "墨西哥", "Mexico"),
        new("AR", "阿根廷", "Argentina"),
        new("TR", "土耳其", "Turkey"),
        new("AE", "阿联酋", "United Arab Emirates"),
        new("IL", "以色列", "Israel"),
        new("ZA", "南非", "South Africa"),
        new("RU", "俄罗斯", "Russia"),
        new("CN", "中国", "China")
    ];

    public static RegionEntry? Find(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var normalized = code.Trim().ToUpperInvariant();
        return Catalog.FirstOrDefault(r => string.Equals(r.Code, normalized, StringComparison.OrdinalIgnoreCase));
    }

    public static string DisplayLabel(string code, bool english = false)
    {
        var normalized = code.Trim().ToUpperInvariant();
        var entry = Find(normalized);
        if (entry is null) return normalized;
        return english ? $"{entry.Code} {entry.NameEn}" : $"{entry.Code} {entry.NameZh}";
    }

    public static IReadOnlyList<RegionEntry> Search(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return Catalog;
        var q = query.Trim();
        return Catalog
            .Where(r =>
                r.Code.Contains(q, StringComparison.OrdinalIgnoreCase)
                || r.NameZh.Contains(q, StringComparison.OrdinalIgnoreCase)
                || r.NameEn.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>Returns the built-in preset default (Enabled, AllowedRegions) for a tool.</summary>
    public static (bool Enabled, IReadOnlyList<string> AllowedRegions) GetPresetDefault(ToolProfile tool)
    {
        var name = tool.Name ?? "";
        var exe = Path.GetFileNameWithoutExtension(tool.Executable ?? "");
        if (name.Contains("claude", StringComparison.OrdinalIgnoreCase)
            || exe.Equals("claude", StringComparison.OrdinalIgnoreCase))
        {
            return (false, ["TW"]);
        }
        if (name.Contains("antigravity", StringComparison.OrdinalIgnoreCase)
            || exe.Equals("antigravity", StringComparison.OrdinalIgnoreCase)
            || exe.Equals("agy", StringComparison.OrdinalIgnoreCase))
        {
            return (true, ["TW"]);
        }
        return (false, []);
    }

    public static bool IsCheckEnabled(ToolProfile? tool)
    {
        if (tool is null) return false;
        return tool.RegionCheckEnabled ?? GetPresetDefault(tool).Enabled;
    }

    public static IReadOnlyList<string> GetAllowedRegions(ToolProfile? tool)
    {
        if (tool is null) return [];
        if (tool.AllowedRegions is not null)
        {
            return tool.AllowedRegions
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Select(r => r.Trim().ToUpperInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        return GetPresetDefault(tool).AllowedRegions;
    }

    /// <summary>
    /// Resolves the proxy URL a child process would actually use given <paramref name="launchEnvironment" />
    /// overlaid on the current process environment (empty string clears an inherited variable).
    /// </summary>
    public static string? ResolveEffectiveProxyUrl(IReadOnlyDictionary<string, string>? launchEnvironment)
    {
        string? ReadVar(string name)
        {
            if (launchEnvironment is not null)
            {
                foreach (var kv in launchEnvironment)
                {
                    if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
                        return string.IsNullOrWhiteSpace(kv.Value) ? null : kv.Value.Trim();
                }
            }
            var inherited = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrWhiteSpace(inherited) ? null : inherited.Trim();
        }

        return ReadVar("HTTPS_PROXY")
            ?? ReadVar("HTTP_PROXY")
            ?? ReadVar("ALL_PROXY");
    }

    public static ToolProfile? ResolveTool(IEnumerable<ToolProfile> tools, string? id, string executable)
    {
        static string Stem(string path) => Path.GetFileNameWithoutExtension(path.Replace('\\', '/'));
        var tool = tools.FirstOrDefault(t => t.Id == id);
        if (tool is not null && string.Equals(Stem(tool.Executable), Stem(executable), StringComparison.OrdinalIgnoreCase))
        {
            return tool;
        }
        return tools.FirstOrDefault(t => string.Equals(t.Executable, executable, StringComparison.OrdinalIgnoreCase))
            ?? tools.FirstOrDefault(t => string.Equals(Stem(t.Executable), Stem(executable), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Probes the real egress IP country/region through the CLI's effective proxy (or direct if unset)
    /// and throws <see cref="RegionCheckException" /> if not allowed, failed, or timed out.
    /// </summary>
    public static async Task<RegionCheckResult> VerifyLaunchAsync(
        ToolProfile? tool,
        IReadOnlyDictionary<string, string>? launchEnvironment,
        CancellationToken cancellationToken = default,
        HttpMessageHandler? testHandler = null)
    {
        if (tool is null || !IsCheckEnabled(tool))
            return new RegionCheckResult(false, true, null, null);

        var allowed = GetAllowedRegions(tool);
        var toolName = string.IsNullOrWhiteSpace(tool.Name) ? tool.Executable : tool.Name;
        if (allowed.Count == 0)
        {
            throw new RegionCheckException(RegionCheckFailure.EmptyAllowlist, toolName, null, null, allowed);
        }

        var proxyUrl = ResolveEffectiveProxyUrl(launchEnvironment);
        Uri? proxyUri = null;
        if (proxyUrl is not null && !Uri.TryCreate(proxyUrl, UriKind.Absolute, out proxyUri))
        {
            throw new RegionCheckException(RegionCheckFailure.InvalidProxy, toolName, null, null, allowed);
        }
        var proxyServer = proxyUri?.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);

        HttpMessageHandler handler;
        bool disposeHandler = false;
        if (testHandler is not null)
        {
            handler = testHandler;
        }
        else
        {
            var sockets = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                ConnectTimeout = ProbeTimeout
            };
            if (proxyUri is not null)
            {
                sockets.UseProxy = true;
                sockets.Proxy = new WebProxy(proxyUri);
            }
            else
            {
                sockets.UseProxy = false;
            }
            handler = sockets;
            disposeHandler = true;
        }

        using var client = new HttpClient(handler, disposeHandler)
        {
            Timeout = ProbeTimeout
        };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(ProbeTimeout);

        string? detected = null;
        bool timedOut = false;

        try
        {
            detected = await ProbeCloudflareTraceAsync(client, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            timedOut = ex is OperationCanceledException;
        }

        if (detected is null && !cancellationToken.IsCancellationRequested)
        {
            try
            {
                detected = await ProbeIpInfoCountryAsync(client, cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                timedOut |= ex is OperationCanceledException;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(detected))
        {
            var failure = timedOut ? RegionCheckFailure.Timeout : RegionCheckFailure.ProbeFailed;
            throw new RegionCheckException(failure, toolName, null, proxyServer, allowed);
        }

        var normalizedDetected = detected.Trim().ToUpperInvariant();
        if (!allowed.Contains(normalizedDetected, StringComparer.OrdinalIgnoreCase))
        {
            throw new RegionCheckException(RegionCheckFailure.NotAllowed, toolName, normalizedDetected, proxyServer, allowed);
        }

        return new RegionCheckResult(true, true, normalizedDetected, proxyServer);
    }

    private static async Task<string?> ProbeCloudflareTraceAsync(HttpClient client, CancellationToken ct)
    {
        var body = await client.GetStringAsync("https://cloudflare.com/cdn-cgi/trace", ct).ConfigureAwait(false);
        foreach (var rawLine in body.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("loc=", StringComparison.OrdinalIgnoreCase))
            {
                var code = line["loc=".Length..].Trim().ToUpperInvariant();
                if (IsCountryCode(code)) return code;
            }
        }
        return null;
    }

    private static async Task<string?> ProbeIpInfoCountryAsync(HttpClient client, CancellationToken ct)
    {
        var body = (await client.GetStringAsync("https://ipinfo.io/country", ct).ConfigureAwait(false)).Trim().ToUpperInvariant();
        return IsCountryCode(body) ? body : null;
    }

    private static bool IsCountryCode(string value) =>
        value.Length == 2 && char.IsAsciiLetterUpper(value[0]) && char.IsAsciiLetterUpper(value[1]);

    private sealed record KnownCliSpec(string Id, string DisplayName, string[] Commands, string Color);

    private static readonly KnownCliSpec[] KnownAiClis =
    [
        new("claude", "Claude Code", ["claude"], "#D97757"),
        new("antigravity", "Antigravity (agy)", ["agy", "antigravity"], "#5B8CFF"),
        new("codex", "Codex", ["codex"], "#10A37F"),
        new("gemini", "Gemini CLI", ["gemini"], "#4285F4"),
        new("qoder", "Qoder CLI", ["qoder", "qodercli"], "#22C55E"),
        new("opencode", "OpenCode", ["opencode"], "#8B5CF6")
    ];

    /// <summary>
    /// Scans PATH for installed AI CLIs (such as claude, agy/antigravity, codex, gemini, qoder, opencode)
    /// that are not yet present in <paramref name="existingTools" />.
    /// </summary>
    public static List<ToolProfile> DiscoverMissingAiClis(IEnumerable<ToolProfile> existingTools)
    {
        var existing = existingTools.ToList();
        var discovered = new List<ToolProfile>();
        foreach (var spec in KnownAiClis)
        {
            var alreadyPresent = existing.Any(t => MatchesSpec(t, spec));
            if (alreadyPresent) continue;

            foreach (var cmd in spec.Commands)
            {
                if (FindExecutableOnPath(cmd) is not null)
                {
                    discovered.Add(new ToolProfile
                    {
                        Id = spec.Id,
                        Name = spec.DisplayName,
                        Executable = cmd,
                        Color = spec.Color
                    });
                    break;
                }
            }
        }
        return discovered;
    }

    private static bool MatchesSpec(ToolProfile tool, KnownCliSpec spec)
    {
        var exeStem = Path.GetFileNameWithoutExtension(tool.Executable ?? "");
        foreach (var cmd in spec.Commands)
        {
            if (string.Equals(exeStem, cmd, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return string.Equals(tool.Id, spec.Id, StringComparison.OrdinalIgnoreCase)
            || (tool.Name ?? "").Contains(spec.Id, StringComparison.OrdinalIgnoreCase);
    }

    private static string? FindExecutableOnPath(string command)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv)) return null;
        string[] extensions = OperatingSystem.IsWindows()
            ? ["", ".exe", ".cmd", ".bat", ".ps1"]
            : [""];

        foreach (var rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = rawDir.Trim().Trim('"');
            if (dir.Length == 0) continue;
            foreach (var ext in extensions)
            {
                try
                {
                    var candidate = Path.Combine(dir, command + ext);
                    if (File.Exists(candidate)) return candidate;
                }
                catch { /* ignore invalid PATH entry */ }
            }
        }
        return null;
    }
}
