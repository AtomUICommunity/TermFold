using TermFold.Data;

namespace TermFold.Tests;

public sealed class RegionGuardTests
{
    private static readonly Dictionary<string, string> Proxy = new()
    {
        ["HTTPS_PROXY"] = "http://fake-user:fake-password@proxy.invalid:8080"
    };

    private static ToolProfile Claude() =>
        TermFoldStore.CreateDefaultTools(pathOverride: "").Single(t => t.Id == "claude");

    [Theory]
    [InlineData("US")]
    [InlineData("HK")]
    [InlineData("TW")]
    public async Task New_Claude_presets_launch_without_contacting_any_provider(string country)
    {
        using var handler = new Probe("loc=" + country);
        var result = await RegionGuard.VerifyLaunchAsync(Claude(), Proxy, testHandler: handler);

        Assert.Empty(handler.Hosts);
        Assert.True(result.Allowed);
        Assert.False(result.Checked);
        Assert.Null(result.DetectedRegion);
    }

    [Fact]
    public async Task Explicit_settings_and_other_presets_still_take_precedence()
    {
        Assert.True(RegionGuard.IsCheckEnabled(new ToolProfile { Executable = "agy" }));
        var tool = Claude();
        tool.RegionCheckEnabled = false;
        tool.AllowedRegions = ["US"];
        using var handler = new Probe("loc=US");
        await RegionGuard.VerifyLaunchAsync(tool, Proxy, testHandler: handler);
        Assert.Empty(handler.Hosts);

        tool.RegionCheckEnabled = true;
        var result = await RegionGuard.VerifyLaunchAsync(tool, Proxy, testHandler: handler);
        Assert.True(result.Checked && result.Allowed);
        Assert.Equal("US", result.DetectedRegion);
        Assert.Equal(["cloudflare.com"], handler.Hosts);
        AssertNoCredentials(result.ProxyUrl);
    }

    [Theory]
    [InlineData("US")]
    [InlineData("HK")]
    public async Task Opt_in_still_blocks_disallowed_regions_without_disclosing_proxy_credentials(string country)
    {
        var tool = Claude();
        tool.RegionCheckEnabled = true;
        using var handler = new Probe("loc=" + country);
        var error = await Assert.ThrowsAsync<RegionCheckException>(() =>
            RegionGuard.VerifyLaunchAsync(tool, Proxy, testHandler: handler));
        Assert.Equal(country, error.DetectedRegion);
        Assert.Equal(["TW"], error.AllowedRegions);
        AssertNoCredentials(error.ToString());
        AssertNoCredentials(error.ProxyUrl);
    }

    [Fact]
    public async Task Opt_in_keeps_the_TW_fallback_and_respects_cancellation()
    {
        var tool = Claude();
        tool.RegionCheckEnabled = true;
        using var handler = new Probe("unparseable", "TW");
        var result = await RegionGuard.VerifyLaunchAsync(tool, Proxy, testHandler: handler);
        Assert.True(result.Checked && result.Allowed);
        Assert.Equal("TW", result.DetectedRegion);
        Assert.Equal(["cloudflare.com", "ipinfo.io"], handler.Hosts);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            RegionGuard.VerifyLaunchAsync(tool, Proxy, new CancellationToken(true), handler));
    }

    [Fact]
    public async Task Failed_probes_do_not_leak_proxy_credentials_via_inner_errors()
    {
        var tool = Claude();
        tool.RegionCheckEnabled = true;
        using var handler = new Probe();
        var error = await Assert.ThrowsAsync<RegionCheckException>(() =>
            RegionGuard.VerifyLaunchAsync(tool, Proxy, testHandler: handler));
        Assert.Equal(["cloudflare.com", "ipinfo.io"], handler.Hosts);
        AssertNoCredentials(error.ToString());
        AssertNoCredentials(error.ProxyUrl);
    }

    [Theory]
    [InlineData(true, RegionCheckFailure.EmptyAllowlist)]
    [InlineData(false, RegionCheckFailure.InvalidProxy)]
    public async Task Configuration_errors_are_safe_and_do_not_probe(bool empty, RegionCheckFailure failure)
    {
        var tool = Claude();
        tool.RegionCheckEnabled = true;
        tool.AllowedRegions = empty ? [] : ["US"];
        using var handler = new Probe();
        var invalid = new Dictionary<string, string> { ["HTTPS_PROXY"] = "http://fake-user:fake-password@" };
        var error = await Assert.ThrowsAsync<RegionCheckException>(() =>
            RegionGuard.VerifyLaunchAsync(tool, invalid, testHandler: handler));
        Assert.Equal(failure, error.Failure);
        Assert.Empty(handler.Hosts);
        AssertNoCredentials(error.ToString());
        AssertNoCredentials(error.ProxyUrl);
    }

    private static void AssertNoCredentials(string? text)
    {
        Assert.DoesNotContain("fake-user", text ?? "");
        Assert.DoesNotContain("fake-password", text ?? "");
    }

    private sealed class Probe(params string[] responses) : HttpMessageHandler
    {
        public List<string> Hosts { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Hosts.Add(request.RequestUri!.Host);
            if (Hosts.Count > responses.Length)
            {
                throw new HttpRequestException("Connection failed via " + Proxy["HTTPS_PROXY"]);
            }
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(responses[Hosts.Count - 1]) });
        }
    }
}
