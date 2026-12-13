using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using TermFold.Protocol;

namespace TermFold.SessionHost;

// Only explicit launch overrides opt in. Never cache a successful check across input frames;
// only concurrent callers with identical configuration share an in-flight verification.
internal static class ProxyGuard
{
    const string Prefix = "TERMFOLD_GUARD_";
    static readonly ConcurrentDictionary<string, Task> InFlight = new(StringComparer.Ordinal);
    static readonly HttpClient Local = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
        MaxResponseHeadersLength = 32
    }) { MaxResponseContentBufferSize = 2 * 1024 * 1024 };

    static string Read(IReadOnlyDictionary<string, string> env, string key) =>
        env.TryGetValue(Prefix + key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim() : throw new InvalidDataException();

    static int Port(IReadOnlyDictionary<string, string> env, string key) =>
        int.TryParse(Read(env, key), out int port) && port is > 0 and <= 65535 ? port : throw new InvalidDataException();

    static bool Enabled(IReadOnlyDictionary<string, string> env)
    {
        foreach (var key in env.Keys)
            if (key.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    internal static void Apply(Dictionary<string, string> env)
    {
        if (!Enabled(env)) return;
        var proxy = $"http://127.0.0.1:{Port(env, "PORT")}";
        foreach (var key in env.Keys.Where(k => k.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)).ToArray()) env.Remove(key);
        foreach (var key in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY" })
            env[key.ToLowerInvariant()] = env[key] = key == "NO_PROXY" ? "" : proxy;
    }

    internal static Task VerifyAsync(LaunchSpec launch, CancellationToken cancellation, HttpClient? mock = null)
    {
        var env = launch.Environment;
        if (!Enabled(env)) return Task.CompletedTask;
        cancellation.ThrowIfCancellationRequested();

        var guardEntries = env
            .Where(pair => pair.Key.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => $"{pair.Key.ToUpperInvariant()}={pair.Value}");
        var key = $"{(mock is null ? 0 : RuntimeHelpers.GetHashCode(mock))}|{string.Join(';', guardEntries)}";

        while (true)
        {
            if (InFlight.TryGetValue(key, out var existing))
                return existing.WaitAsync(cancellation);

            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (InFlight.TryAdd(key, tcs.Task))
            {
                _ = VerifyLeaderAsync(key, tcs, env, mock);
                return tcs.Task.WaitAsync(cancellation);
            }
        }
    }

    private static async Task VerifyLeaderAsync(string key, TaskCompletionSource tcs, IReadOnlyDictionary<string, string> env, HttpClient? mock)
    {
        try
        {
            await VerifyCoreAsync(env, mock).ConfigureAwait(false);
            tcs.TrySetResult();
        }
        catch (Exception ex)
        {
            tcs.TrySetException(ex);
        }
        finally
        {
            InFlight.TryRemove(new KeyValuePair<string, Task>(key, tcs.Task));
        }
    }

    private static async Task VerifyCoreAsync(IReadOnlyDictionary<string, string> env, HttpClient? mock)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(1200));
        try
        {
            var controller = Port(env, "API_PORT");
            var proxy = Port(env, "PORT");
            var group = Read(env, "GROUP");
            var node = Read(env, "NODE");
            var domains = Read(env, "DOMAINS").Split(',', StringSplitOptions.TrimEntries);
            if (Read(env, "MODE") != "strict" || group is "." or ".." || group.IndexOfAny(['/', '\\']) >= 0
                || node is "." or ".." || node.IndexOfAny(['/', '\\']) >= 0
                || node is "DIRECT" or "REJECT" or "PASS" || proxy == controller
                || domains.Any(d => Uri.CheckHostName(d) != UriHostNameType.Dns || !d.Contains('.') || d.EndsWith('.')))
                throw new InvalidDataException();

            async Task<JsonElement> Get(string resource)
            {
                var bytes = await (mock ?? Local).GetByteArrayAsync($"http://127.0.0.1:{controller}/{resource}", deadline.Token);
                using var doc = JsonDocument.Parse(bytes);
                return doc.RootElement.Clone();
            }
            var config = await Get("configs");
            if (config.GetProperty("mode").GetString() != "rule" ||
                !(HasPort("mixed-port") || HasPort("port"))) throw new InvalidDataException();
            bool HasPort(string key) => config.TryGetProperty(key, out var p) && p.GetInt32() == proxy;
            var rules = (await Get("rules")).GetProperty("rules");
            foreach (var domain in domains)
                if (!Matches(rules, domain, group)) throw new InvalidDataException();
            var selection = await Get("proxies/" + Uri.EscapeDataString(group));
            if (selection.GetProperty("type").GetString() != "Selector" || selection.GetProperty("now").GetString() != node)
                throw new InvalidDataException();
            var endpoint = await Get("proxies/" + Uri.EscapeDataString(node));
            if (endpoint.TryGetProperty("all", out _) || endpoint.GetProperty("name").GetString() != node
                || endpoint.GetProperty("type").GetString() is not ("Shadowsocks" or "ShadowsocksR" or "Vmess" or "Vless" or "Trojan" or "Hysteria2" or "Tuic" or "Http" or "Socks5" or "WireGuard")
                || !endpoint.GetProperty("alive").GetBoolean())
                throw new InvalidDataException();
            deadline.Token.ThrowIfCancellationRequested();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or JsonException
            or InvalidOperationException or InvalidDataException or KeyNotFoundException or FormatException or ArgumentException)
        {
            throw new InvalidOperationException("Proxy guard blocked launch/input: verify local controller, rule mode, proxy port, domain rules and selected node.");
        }
    }

    static bool Matches(JsonElement rules, string domain, string group)
    {
        foreach (var rule in rules.EnumerateArray())
        {
            var payload = rule.GetProperty("payload").GetString();
            if (string.IsNullOrEmpty(payload)) return false;
            var exact = domain.Equals(payload, StringComparison.OrdinalIgnoreCase);
            var matches = rule.GetProperty("type").GetString() switch
            {
                "Domain" => exact,
                "DomainSuffix" => exact || domain.EndsWith("." + payload, StringComparison.OrdinalIgnoreCase),
                "DomainKeyword" => domain.Contains(payload, StringComparison.OrdinalIgnoreCase),
                _ => throw new InvalidDataException() // earlier opaque rules can shadow an apparently valid match
            };
            if (matches) return rule.GetProperty("proxy").GetString() == group;
        }
        return false;
    }
}
