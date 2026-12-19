using System.Text;
using TermFold.Data;
using TermFold.Protocol;
using TermFold.SessionHost;

namespace TermFold.Tests;

public sealed class ManifestAndTriggerTests
{
    [Fact]
    public void Project_manifest_loads_safe_environment_and_drops_secrets()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tf-manifest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, ProjectManifest.FileName), """
                {
                  "schemaVersion": 1,
                  "environment": {
                    "NODE_ENV": "development",
                    "API_TOKEN": "secret",
                    "DB_PASSWORD": "x",
                    "PORT": "3000"
                  },
                  "worktreeSetupCommand": "npm ci",
                  "triggers": [
                    { "id": "err", "name": "Build error", "pattern": "(?i)error TS\\d+", "action": "attention" },
                    { "id": "url", "name": "Local URL", "pattern": "Local:\\s+(https?://\\S+)", "action": "url" }
                  ]
                }
                """);
            var manifest = ProjectManifest.TryLoad(dir, out var error);
            Assert.NotNull(manifest);
            Assert.Null(error);
            Assert.Equal("development", manifest!.Environment["NODE_ENV"]);
            Assert.Equal("3000", manifest.Environment["PORT"]);
            Assert.False(manifest.Environment.ContainsKey("API_TOKEN"));
            Assert.False(manifest.Environment.ContainsKey("DB_PASSWORD"));
            Assert.Equal("npm ci", manifest.WorktreeSetupCommand);
            Assert.True(manifest.RequiresTrust);
            Assert.Equal(2, manifest.Triggers.Count);
            Assert.NotEmpty(ProjectManifest.ContentHash(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Trigger_matcher_extracts_url_and_attention_across_chunks_with_rate_limit()
    {
        var rules = new[]
        {
            new TriggerDefinition { Id = "url", Name = "Local URL", Pattern = @"Local:\s+(https?://\S+)", Action = "url" },
            new TriggerDefinition { Id = "att", Name = "Failure", Pattern = @"BUILD FAILED", Action = "attention" }
        };
        var matcher = new TriggerMatcher(rules, TimeSpan.FromSeconds(1));
        var start = DateTimeOffset.UnixEpoch;
        var e1 = matcher.Observe(Encoding.UTF8.GetBytes("Local: http://localhost:517") , start);
        Assert.Empty(e1);
        var e2 = matcher.Observe(Encoding.UTF8.GetBytes("3/app\n"), start);
        Assert.Single(e2);
        Assert.Equal("http://localhost:5173/app", e2[0].Url);
        Assert.False(e2[0].Attention);

        var firstAttention = matcher.Observe(Encoding.UTF8.GetBytes("BUILD FAILED\n"), start.AddMilliseconds(100));
        Assert.Single(firstAttention);
        Assert.True(firstAttention[0].Attention);
        Assert.Empty(matcher.Observe(Encoding.UTF8.GetBytes("BUILD FAILED\n"), start.AddMilliseconds(600)));
        var attention = matcher.Observe(Encoding.UTF8.GetBytes("BUILD FAILED\n"), start.AddSeconds(2));
        Assert.Single(attention);
        Assert.True(attention[0].Attention);
    }

    [Fact]
    public void Trigger_matcher_ignores_invalid_regex_and_overlong_lines()
    {
        var matcher = new TriggerMatcher(
        [
            new TriggerDefinition { Id = "bad", Pattern = "[", Action = "attention" },
            new TriggerDefinition { Id = "ok", Name = "ok", Pattern = "OK", Action = "attention" }
        ]);
        var now = DateTimeOffset.UnixEpoch;
        var overlong = new string('x', TriggerMatcher.MaxLineLength + 10) + "OK\n";
        Assert.Empty(matcher.Observe(Encoding.UTF8.GetBytes(overlong), now));
        var events = matcher.Observe(Encoding.UTF8.GetBytes("OK\n"), now.AddSeconds(1));
        Assert.Single(events);
        Assert.Equal("ok", events[0].RuleId);
    }
}
