using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using TermFold.Data;

namespace TermFold.Tests;

public sealed class AiCommandServiceTests
{
    [Fact]
    public void ParseSuggestion_strips_markdown_fences_prompt_prefix_and_extra_lines()
    {
        var suggestion = AiCommandService.ParseSuggestion("```bash\n$ ls -la\nList all files in the directory\nExtra detail\n```");

        Assert.Equal("ls -la", suggestion.Command);
        Assert.Equal("List all files in the directory Extra detail", suggestion.Explanation);
        Assert.False(suggestion.IsDangerous);
    }

    [Fact]
    public void ParseSuggestion_handles_powershell_fence_and_greater_than_prompt()
    {
        var suggestion = AiCommandService.ParseSuggestion("\n~~~powershell\n> Get-ChildItem -Force\nList all files\n~~~\n");

        Assert.Equal("Get-ChildItem -Force", suggestion.Command);
        Assert.Equal("List all files", suggestion.Explanation);
    }

    [Fact]
    public void ParseSuggestion_cleans_inline_fence_and_labels_explanation()
    {
        var suggestion = AiCommandService.ParseSuggestion("```sh echo hello```\nExplanation: Print a greeting");

        Assert.Equal("echo hello", suggestion.Command);
        Assert.Equal("Print a greeting", suggestion.Explanation);
    }

    [Theory]
    [InlineData("rm -rf /")]
    [InlineData("sudo apt-get update")]
    [InlineData("Format-Volume -DriveLetter D")]
    [InlineData("dd if=/dev/zero of=/dev/sda")]
    [InlineData("DROP TABLE users;")]
    [InlineData("git push origin main --force")]
    [InlineData("git reset --hard HEAD~1")]
    [InlineData("Remove-Item -Recurse -Force C:\\temp")]
    public void Dangerous_commands_are_flagged(string command)
    {
        Assert.True(AiCommandService.IsDangerousCommand(command));
        Assert.True(AiCommandService.ParseSuggestion(command + "\nRun it").IsDangerous);
    }

    [Theory]
    [InlineData("ls -la")]
    [InlineData("Get-ChildItem -Force")]
    [InlineData("git status")]
    [InlineData("git push origin main")]
    [InlineData("echo hello")]
    [InlineData("rm temp.txt")]
    [InlineData("")]
    public void Routine_commands_are_not_flagged(string command)
    {
        Assert.False(AiCommandService.IsDangerousCommand(command));
    }

    [Fact]
    public void BuildPrompt_includes_os_shell_directory_and_request()
    {
        var prompt = AiCommandService.BuildPrompt("list files", "Windows", "PowerShell", @"C:\work\demo", "en-US");

        Assert.Contains("Windows", prompt);
        Assert.Contains("PowerShell", prompt);
        Assert.Contains(@"C:\work\demo", prompt);
        Assert.Contains("list files", prompt);
        Assert.Contains("English", prompt);
        Assert.Contains("exactly two lines", prompt);
    }

    [Fact]
    public void DescribeShell_recognizes_supported_shells()
    {
        Assert.Equal("PowerShell", AiCommandService.DescribeShell("pwsh.exe"));
        Assert.Equal("PowerShell", AiCommandService.DescribeShell("powershell.exe"));
        Assert.Equal("Git Bash", AiCommandService.DescribeShell(@"C:\Program Files\Git\bin\bash.exe"));
        Assert.Equal("Bash", AiCommandService.DescribeShell("/bin/bash"));
        Assert.Equal("Zsh", AiCommandService.DescribeShell("/bin/zsh"));
        Assert.Equal("SSH remote", AiCommandService.DescribeShell("ssh.exe", ["user@host"]));
        Assert.Equal("SSH remote", AiCommandService.DescribeShell("/bin/bash", isRemote: true));
    }

    [Fact]
    public void Settings_sync_bundle_never_exports_or_imports_ai_api_key()
    {
        var source = new AppSettings
        {
            AiApiEndpoint = "https://api.deepseek.com/v1/chat/completions",
            AiApiKey = "sk-source-secret",
            AiModel = "deepseek-chat"
        };
        var bundle = SettingsSyncService.BuildBundle(source);
        Assert.NotNull(bundle.Settings);
        Assert.Equal("", bundle.Settings!.AiApiKey);
        Assert.Equal("https://api.deepseek.com/v1/chat/completions", bundle.Settings.AiApiEndpoint);
        Assert.Equal("deepseek-chat", bundle.Settings.AiModel);
        var json = JsonSerializer.Serialize(bundle, DataJsonContext.Instance.SettingsSyncBundle);
        Assert.DoesNotContain("sk-source-secret", json);

        bundle.Settings.AiApiKey = "sk-injected";
        var local = new AppSettings
        {
            AiApiKey = "sk-local-secret",
            AiApiEndpoint = "http://localhost:11434/v1/chat/completions",
            AiModel = "old-model"
        };
        var imported = SettingsSyncService.MergeBundle(local, bundle, overwriteKeybindings: true);
        Assert.Equal("sk-local-secret", imported.AiApiKey);
        Assert.Equal("https://api.deepseek.com/v1/chat/completions", imported.AiApiEndpoint);
        Assert.Equal("deepseek-chat", imported.AiModel);
    }

    [Fact]
    public async Task Full_configuration_export_omits_ai_api_key_and_import_keeps_the_local_one()
    {
        var root = Path.Combine(Path.GetTempPath(), "termfold-export-key-" + Guid.NewGuid().ToString("N"));
        try
        {
            var source = new TermFoldStore(Path.Combine(root, "source"));
            source.SaveSettings(new AppSettings { AiApiKey = "sk-source-secret", AiModel = "deepseek-chat" });
            var path = Path.Combine(root, "termfold.json");
            await source.ExportAsync(path);
            var json = await File.ReadAllTextAsync(path);
            Assert.DoesNotContain("sk-source-secret", json);
            Assert.Contains("deepseek-chat", json);
            Assert.Equal("sk-source-secret", source.LoadSettings().AiApiKey);

            var target = new TermFoldStore(Path.Combine(root, "target"));
            target.SaveSettings(new AppSettings { AiApiKey = "sk-local-secret" });
            await target.ImportAsync(path, replace: true);
            Assert.Equal("sk-local-secret", target.LoadSettings().AiApiKey);
            Assert.Equal("deepseek-chat", target.LoadSettings().AiModel);

            // Files written by earlier versions still contain a key.
            var snapshot = source.LoadSnapshot();
            Assert.Equal("sk-source-secret", snapshot.Settings.AiApiKey);
            var oldPath = Path.Combine(root, "old.json");
            await File.WriteAllTextAsync(oldPath, JsonSerializer.Serialize(snapshot, DataJsonContext.Instance.TermFoldSnapshot));
            await target.ImportAsync(oldPath, replace: true);
            Assert.Equal("sk-local-secret", target.LoadSettings().AiApiKey);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Ai_chat_dtos_round_trip_through_source_generated_context()
    {
        Assert.NotNull(DataJsonContext.Instance.GetTypeInfo(typeof(AiChatRequest)));
        Assert.NotNull(DataJsonContext.Instance.GetTypeInfo(typeof(AiChatResponse)));

        var request = new AiChatRequest(
            "deepseek-chat",
            [new AiChatMessage("system", "sys"), new AiChatMessage("user", "list files")],
            0.2,
            512);
        var requestJson = JsonSerializer.Serialize(request, DataJsonContext.Instance.AiChatRequest);
        Assert.Contains("\"max_tokens\": 512", requestJson);
        Assert.Contains("\"temperature\": 0.2", requestJson);
        var requestBack = JsonSerializer.Deserialize(requestJson, DataJsonContext.Instance.AiChatRequest);
        Assert.NotNull(requestBack);
        Assert.Equal("deepseek-chat", requestBack!.Model);
        Assert.Equal(2, requestBack.Messages.Count);
        Assert.Equal("system", requestBack.Messages[0].Role);
        Assert.Equal("list files", requestBack.Messages[1].Content);
        Assert.Equal(512, requestBack.MaxTokens);

        var response = new AiChatResponse([new AiChatChoice(new AiChatChoiceMessage("```bash\nls -la\nList files\n```"))]);
        var responseJson = JsonSerializer.Serialize(response, DataJsonContext.Instance.AiChatResponse);
        Assert.Contains("\"choices\"", responseJson);
        Assert.Contains("\"content\"", responseJson);
        var responseBack = JsonSerializer.Deserialize(responseJson, DataJsonContext.Instance.AiChatResponse);
        Assert.NotNull(responseBack);
        Assert.Equal("```bash\nls -la\nList files\n```", responseBack!.Choices![0].Message!.Content);
    }

    [Fact]
    public async Task Openai_compatible_request_uses_source_generated_json_and_parses_response()
    {
        var handler = new StubHandler("{\"choices\":[{\"message\":{\"content\":\"```bash\\n$ ls -la\\nList files\\n```\"}}]}");
        using var http = new HttpClient(handler);
        var service = new AiCommandService(http, _ => "");

        var result = await service.GenerateAsync(
            new AppSettings
            {
                AiApiEndpoint = "https://api.example.test/v1/chat/completions",
                AiApiKey = "sk-test",
                AiModel = "test-model",
                ErrorExplainCommand = "should-not-run"
            },
            new AiCommandPromptContext("list files", "Linux", "Bash", "/work/demo", "en-US"));

        Assert.Equal(AiCommandStatus.Success, result.Status);
        Assert.NotNull(result.Suggestion);
        Assert.Equal("ls -la", result.Suggestion!.Command);
        Assert.Equal("List files", result.Suggestion.Explanation);
        Assert.Equal("Bearer sk-test", handler.Authorization);
        Assert.NotNull(handler.RequestBody);
        Assert.Contains("\"model\": \"test-model\"", handler.RequestBody);
        Assert.Contains("\"max_tokens\": 512", handler.RequestBody);
        Assert.Contains("list files", handler.RequestBody);
    }

    [Fact]
    public async Task Missing_configuration_returns_not_configured()
    {
        var service = new AiCommandService(getEnvironmentVariable: _ => "");
        var result = await service.GenerateAsync(new AppSettings(), new AiCommandPromptContext("list files", "Linux", "Bash", "/work"));

        Assert.Equal(AiCommandStatus.NotConfigured, result.Status);
        Assert.Null(result.Suggestion);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly string _responseJson;
        public string? RequestBody { get; private set; }
        public string? Authorization { get; private set; }

        public StubHandler(string responseJson) => _responseJson = responseJson;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content is not null)
                RequestBody = await request.Content.ReadAsStringAsync(cancellationToken);
            Authorization = request.Headers.Authorization?.ToString();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_responseJson, Encoding.UTF8, "application/json")
            };
        }
    }
}
