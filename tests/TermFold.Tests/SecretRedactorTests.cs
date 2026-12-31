using System.Diagnostics;
using TermFold.Data;
using Xunit;

namespace TermFold.Tests;

public sealed class SecretRedactorTests
{
    [Theory]
    [InlineData("export DB_PASSWORD=hunter2", "export DB_PASSWORD=[REDACTED]")]
    [InlineData("$env:API_KEY = \"hunter2 x\"", "$env:API_KEY = [REDACTED]")]
    [InlineData("{\"password\": \"hun\\\"ter2\", \"user\": \"bob\"}", "{\"password\": [REDACTED], \"user\": \"bob\"}")]
    [InlineData("{\\\"token\\\":\\\"hunter2\\\"}", "{\\\"token\\\":[REDACTED]}")]
    [InlineData("AWS_SECRET_ACCESS_KEY='hunter2'", "AWS_SECRET_ACCESS_KEY=[REDACTED]")]
    [InlineData("spring.datasource.password=hunter2", "spring.datasource.password=[REDACTED]")]
    [InlineData("Server=db;Pwd=hunter2;Database=app", "Server=db;Pwd=[REDACTED];Database=app")]
    [InlineData("GET /cb?access_token=hunter2&state=1", "GET /cb?access_token=[REDACTED]&state=1")]
    [InlineData("curl -H 'Authorization: Bearer hunter2' https://x.test", "curl -H 'Authorization: Bearer [REDACTED]' https://x.test")]
    [InlineData("Authorization: Basic aHVudGVyMg==", "Authorization: Basic [REDACTED]")]
    [InlineData("curl -u bob:hunter2 https://x.test", "curl -u bob:[REDACTED] https://x.test")]
    [InlineData("postgres://bob:hunter2@db.test:5432/app", "postgres://bob:[REDACTED]@db.test:5432/app")]
    [InlineData("tool --api-key hunter2 --verbose", "tool --api-key [REDACTED] --verbose")]
    [InlineData("tool --password=hunter2 run", "tool --password=[REDACTED] run")]
    [InlineData("mysql -u root -phunter2 app", "mysql -u root -p[REDACTED] app")]
    [InlineData("docker login -u bob -p hunter2 r.test", "docker login -u bob -p [REDACTED] r.test")]
    [InlineData("remote: ghp_abcdefghijklmnopqrstuvwxyz0123456789 rejected", "remote: [REDACTED] rejected")]
    [InlineData("key AKIAIOSFODNN7EXAMPLE is inactive", "key [REDACTED] is inactive")]
    [InlineData("invalid key sk-proj-abcdefghijklmnop1234", "invalid key [REDACTED]")]
    public void Credentials_are_masked(string text, string expected) => Assert.Equal(expected, SecretRedactor.Redact(text));

    [Theory]
    [InlineData("npm ERR! code ENOENT")]
    [InlineData("SyntaxError: Unexpected token '}' at app.js:12:5")]
    [InlineData("max_tokens: 512, tokens=1000")]
    [InlineData("if (token == null) return;")]
    [InlineData("error[E0425]: cannot find value `token::kind` in this scope")]
    [InlineData("fatal: Authentication failed for 'https://github.com/org/repo.git/'")]
    [InlineData("ssh://git@github.com:22/org/repo.git")]
    [InlineData("http://localhost:3000/@vite/client")]
    [InlineData("bob@host's password:\nPermission denied, please try again.")]
    [InlineData("mysql -u root -p\nmkdir -p src/app")]
    [InlineData("expected -----BEGIN PRIVATE KEY----- but found a certificate")]
    [InlineData("-----BEGIN CERTIFICATE-----\nMIIBszCCAVmgAwIBAgIU\n-----END CERTIFICATE-----")]
    public void Ordinary_output_is_left_alone(string text) => Assert.Equal(text, SecretRedactor.Redact(text));

    [Theory]
    [InlineData("before\n-----BEGIN RSA PRIVATE KEY-----\nMIIEsecret\nabcd==\n-----END RSA PRIVATE KEY-----\nafter", "before\n[REDACTED]\nafter")]
    [InlineData("before\n-----BEGIN OPENSSH PRIVATE KEY-----\nMIIEsecret\nabcd", "before\n[REDACTED]")]
    [InlineData("MIIEsecret\nabcd==\n-----END PRIVATE KEY-----\nafter", "[REDACTED]\nafter")]
    public void Private_keys_are_masked_even_when_cut_off(string text, string expected) =>
        Assert.Equal(expected, SecretRedactor.Redact(text));

    [Fact]
    public void Masking_twice_changes_nothing_more()
    {
        var once = SecretRedactor.Redact("PASSWORD=hunter2 curl -H 'Authorization: Bearer hunter2hunter2' postgres://a:b@c/d");
        Assert.DoesNotContain("hunter2", once);
        Assert.Equal(once, SecretRedactor.Redact(once));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("password")]
    [InlineData("a:")]
    [InlineData("curl ")]
    [InlineData("mysql -u ")]
    [InlineData("--a-")]
    public void Very_long_lines_do_not_stall_the_window(string unit)
    {
        var text = string.Concat(Enumerable.Repeat(unit, 100_000 / unit.Length));
        var watch = Stopwatch.StartNew();
        SecretRedactor.Redact(text);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{unit}: {watch.Elapsed}");
    }

    [Theory]
    [InlineData("npm install\r\nrm -rf /", "npm install rm -rf /")]
    [InlineData("echo a\u000f\u001b[201~\u0003", "echo a  [201~")]
    [InlineData("\n", "")]
    [InlineData(null, "")]
    public void Suggested_command_becomes_one_line_that_cannot_run_itself(string? text, string expected) =>
        Assert.Equal(expected, TerminalPasteGuard.ToSingleLine(text));
}
