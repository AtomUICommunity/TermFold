using System.Diagnostics;
using TermFold.Protocol;
using TermFold.SessionHost;

var fake = new LocalController();
using var client = new HttpClient(fake);
var env = new Dictionary<string,string>{
    ["TERMFOLD_GUARD_MODE"]="strict", ["TERMFOLD_GUARD_PORT"]="7890", ["TERMFOLD_GUARD_API_PORT"]="9090",
    ["TERMFOLD_GUARD_DOMAINS"]="api.example.org", ["TERMFOLD_GUARD_GROUP"]="A", ["TERMFOLD_GUARD_NODE"]="alpha"
};
await ProxyGuard.VerifyAsync(new LaunchSpec(), default, client);
if (fake.Count != 0) throw new Exception("Unguarded launch made requests");
var launch = new LaunchSpec { Environment = env };
async Task Check(string mode, bool expected)
{
    fake.Mode = mode;
    var allowed = false;
    try { await ProxyGuard.VerifyAsync(launch, default, client); allowed = true; }
    catch (InvalidOperationException e) when (e.Message.StartsWith("Proxy guard blocked")) { }
    if (allowed != expected) throw new Exception(mode);
    Console.WriteLine($"PASS {mode}: allowed={allowed}");
}
await Check("A", true);
foreach (var mode in new[] {"wrong", "direct", "opaque", "global", "other-port", "offline", "malformed", "timeout"}) await Check(mode, false);
env["TERMFOLD_GUARD_DOMAINS"]="api.other.org";
await Check("wrong-group", false);
env["TERMFOLD_GUARD_GROUP"]="B";
env["TERMFOLD_GUARD_NODE"]="beta";
await Check("B", true);
var spawn = new Dictionary<string,string>(env) { ["NO_PROXY"]="*" };
ProxyGuard.Apply(spawn);
if (spawn["HTTPS_PROXY"] != "http://127.0.0.1:7890" || spawn["NO_PROXY"] != "" || spawn.ContainsKey("TERMFOLD_GUARD_NODE")) throw new Exception("environment");

// R04: in-flight coalescing shares identical config checks and isolates distinct configs.
fake.Mode = "B";
fake.DelayMs = 20;
fake.Count = 0;
var concurrentSame = Enumerable.Range(0, 10).Select(_ => ProxyGuard.VerifyAsync(launch, default, client));
await Task.WhenAll(concurrentSame);
if (fake.Count != 4) throw new Exception($"Expected 4 coalesced GETs for 10 concurrent identical checks, got {fake.Count}");
Console.WriteLine($"PASS coalescing identical: 10 concurrent checks -> {fake.Count} HTTP GETs");

fake.Count = 0;
var otherLaunch = new LaunchSpec { Environment = new Dictionary<string, string>(env) { ["TERMFOLD_GUARD_GROUP"] = "A", ["TERMFOLD_GUARD_NODE"] = "alpha", ["TERMFOLD_GUARD_DOMAINS"] = "api.example.org" } };
await Task.WhenAll(ProxyGuard.VerifyAsync(launch, default, client), ProxyGuard.VerifyAsync(otherLaunch, default, client));
if (fake.Count != 8) throw new Exception($"Expected 8 GETs for 2 distinct configs, got {fake.Count}");
Console.WriteLine($"PASS coalescing isolation: 2 distinct configs -> {fake.Count} HTTP GETs");

// R04: 100-keystroke + paste P95 benchmark across disabled vs enabled.
fake.DelayMs = 0;
var disabledTimes = new List<double>(100);
var unguarded = new LaunchSpec();
var sw = new Stopwatch();
fake.Count = 0;
for (var i = 0; i < 100; i++)
{
    sw.Restart();
    await ProxyGuard.VerifyAsync(unguarded, default, client);
    sw.Stop();
    disabledTimes.Add(sw.Elapsed.TotalMilliseconds);
}
if (fake.Count != 0) throw new Exception("Disabled guard made requests");
disabledTimes.Sort();

var enabledTimes = new List<double>(100);
for (var i = 0; i < 100; i++)
{
    sw.Restart();
    await ProxyGuard.VerifyAsync(launch, default, client);
    sw.Stop();
    enabledTimes.Add(sw.Elapsed.TotalMilliseconds);
}
enabledTimes.Sort();
Console.WriteLine($"PASS R04 benchmark: disabled p95={disabledTimes[94]:F4}ms (0 requests), enabled p95={enabledTimes[94]:F3}ms");

env.Remove("TERMFOLD_GUARD_MODE");
await Check("incomplete", false);

// RegionGuard tests: preset defaults, search, proxy resolution, allow/block/fallback/failure.
var claudeTool = new TermFold.Data.ToolProfile { Name = "Claude Code", Executable = "claude" };
var qoderTool = new TermFold.Data.ToolProfile { Name = "Qoder CLI", Executable = "qoder" };
if (TermFold.Data.RegionGuard.IsCheckEnabled(claudeTool)
    || !TermFold.Data.RegionGuard.GetAllowedRegions(claudeTool).SequenceEqual(["TW"]))
    throw new Exception("Claude preset default mismatch");
if (TermFold.Data.RegionGuard.IsCheckEnabled(qoderTool)
    || TermFold.Data.RegionGuard.GetAllowedRegions(qoderTool).Count != 0)
    throw new Exception("Qoder preset default mismatch");

var overrideOff = new TermFold.Data.ToolProfile { Name = "Claude Code", Executable = "claude", RegionCheckEnabled = false, AllowedRegions = ["US", "JP"] };
if (TermFold.Data.RegionGuard.IsCheckEnabled(overrideOff)) throw new Exception("Override off failed");
var jpMatches = TermFold.Data.RegionGuard.Search("日本");
if (!jpMatches.Any(r => r.Code == "JP")) throw new Exception("Search by Chinese name failed");
var sgMatches = TermFold.Data.RegionGuard.Search("Singapore");
if (!sgMatches.Any(r => r.Code == "SG")) throw new Exception("Search by English name failed");

var proxyUrl = TermFold.Data.RegionGuard.ResolveEffectiveProxyUrl(new Dictionary<string, string> { ["HTTPS_PROXY"] = "http://127.0.0.1:7890" });
if (proxyUrl != "http://127.0.0.1:7890") throw new Exception($"Unexpected proxyUrl: {proxyUrl}");

var regionHandler = new RegionProbeHandler();
var disabledResult = await TermFold.Data.RegionGuard.VerifyLaunchAsync(qoderTool, null, default, regionHandler);
if (disabledResult.Checked || regionHandler.Count != 0) throw new Exception("Disabled tool should not probe");

var defaultClaude = await TermFold.Data.RegionGuard.VerifyLaunchAsync(claudeTool, null, default, regionHandler);
if (defaultClaude.Checked || !defaultClaude.Allowed || regionHandler.Count != 0)
{
    throw new Exception("A fresh Claude preset must launch without a region probe");
}

claudeTool.RegionCheckEnabled = true;
regionHandler.Mode = "tw";
var twResult = await TermFold.Data.RegionGuard.VerifyLaunchAsync(claudeTool, new Dictionary<string, string>(), default, regionHandler);
if (!twResult.Checked || !twResult.Allowed || twResult.DetectedRegion != "TW") throw new Exception("TW allow failed");

regionHandler.Mode = "hk";
var blocked = false;
try { await TermFold.Data.RegionGuard.VerifyLaunchAsync(claudeTool, new Dictionary<string, string>(), default, regionHandler); }
catch (TermFold.Data.RegionCheckException ex) when (ex.DetectedRegion == "HK") { blocked = true; }
if (!blocked) throw new Exception("HK should have been blocked");

regionHandler.Mode = "fallback-tw";
var fallbackResult = await TermFold.Data.RegionGuard.VerifyLaunchAsync(claudeTool, new Dictionary<string, string>(), default, regionHandler);
if (fallbackResult.DetectedRegion != "TW") throw new Exception("Fallback probe failed");

regionHandler.Mode = "fail";
var failBlocked = false;
try { await TermFold.Data.RegionGuard.VerifyLaunchAsync(claudeTool, new Dictionary<string, string>(), default, regionHandler); }
catch (TermFold.Data.RegionCheckException) { failBlocked = true; }
if (!failBlocked) throw new Exception("Probe failure should block launch");

Console.WriteLine("PASS RegionGuard checks");

sealed class LocalController : HttpMessageHandler
{
    public string Mode = "";
    public int Count;
    public int DelayMs;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Interlocked.Increment(ref Count);
        if (request.Method != HttpMethod.Get || request.RequestUri!.Authority != "127.0.0.1:9090") throw new Exception("unexpected request");
        if (DelayMs > 0) await Task.Delay(DelayMs, ct);
        if (Mode == "timeout") await Task.Delay(Timeout.Infinite, ct);
        var json = request.RequestUri.AbsolutePath switch
        {
            "/configs" when Mode == "malformed" => "{",
            "/configs" when Mode == "global" => """{"mode":"global","mixed-port":7890}""",
            "/configs" when Mode == "other-port" => """{"mode":"rule","mixed-port":8888}""",
            "/configs" => """{"mode":"rule","mixed-port":7890}""",
            "/rules" when Mode == "direct" => """{"rules":[{"type":"Domain","payload":"api.example.org","proxy":"DIRECT"}]}""",
            "/rules" when Mode == "opaque" => """{"rules":[{"type":"RuleSet","payload":"test","proxy":"A"}]}""",
            "/rules" => """{"rules":[{"type":"DomainSuffix","payload":"example.org","proxy":"A"},{"type":"Domain","payload":"api.other.org","proxy":"B"}]}""",
            "/proxies/A" when Mode != "wrong" => """{"type":"Selector","now":"alpha"}""",
            "/proxies/A" or "/proxies/B" => """{"type":"Selector","now":"beta"}""",
            "/proxies/alpha" when Mode == "offline" => """{"type":"Vless","name":"alpha","alive":false}""",
            "/proxies/alpha" => """{"type":"Vless","name":"alpha","alive":true}""",
            "/proxies/beta" => """{"type":"Trojan","name":"beta","alive":true}""",
            _ => throw new Exception("unexpected endpoint")
        };
        return new HttpResponseMessage { Content = new StringContent(json) };
    }
}

sealed class RegionProbeHandler : HttpMessageHandler
{
    public string Mode = "tw";
    public int Count;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Interlocked.Increment(ref Count);
        var host = request.RequestUri!.Host;
        if (Mode == "fail") throw new HttpRequestException("simulated network failure");
        if (Mode == "fallback-tw")
        {
            if (host == "cloudflare.com") throw new HttpRequestException("primary down");
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent("TW\n") });
        }
        var code = Mode == "hk" ? "HK" : "TW";
        return Task.FromResult(new HttpResponseMessage { Content = new StringContent($"fl=1\nloc={code}\n") });
    }
}
