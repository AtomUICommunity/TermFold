using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TermFold.Data;

/// <summary>One message of an OpenAI-compatible Chat Completions request.</summary>
public sealed record AiChatMessage(
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("content")] string Content);

/// <summary>OpenAI-compatible Chat Completions request body; serialized only through DataJsonContext.</summary>
public sealed record AiChatRequest(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("messages")] List<AiChatMessage> Messages,
    [property: JsonPropertyName("temperature")] double Temperature,
    [property: JsonPropertyName("max_tokens")] int MaxTokens);

public sealed record AiChatChoiceMessage(
    [property: JsonPropertyName("content")] string? Content);

public sealed record AiChatChoice(
    [property: JsonPropertyName("message")] AiChatChoiceMessage? Message);

public sealed record AiChatResponse(
    [property: JsonPropertyName("choices")] List<AiChatChoice>? Choices);

/// <summary>A generated command with its short explanation and high-risk flag.</summary>
public sealed record AiCommandSuggestion(string Command, string Explanation, bool IsDangerous);

/// <summary>Lightweight context sent to the generator: OS, shell, directory and user request.</summary>
public sealed record AiCommandPromptContext(
    string UserRequest,
    string OperatingSystem,
    string Shell,
    string WorkingDirectory,
    string Language = "zh-CN");

public enum AiCommandStatus
{
    Success,
    NotConfigured,
    Failed
}

public sealed record AiCommandResult(AiCommandStatus Status, AiCommandSuggestion? Suggestion = null, string? Error = null)
{
    public bool IsSuccess => Status == AiCommandStatus.Success && Suggestion is not null;
}

/// <summary>
/// Turns a natural-language request into a single shell command. Uses an OpenAI-compatible HTTP API when an
/// endpoint and model are configured, otherwise falls back to the configured local CLI command.
/// </summary>
public sealed class AiCommandService
{
    public static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(30);

    private static readonly HashSet<string> FenceLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "bash", "sh", "zsh", "shell", "powershell", "pwsh", "cmd", "bat", "console", "text"
    };

    private static readonly HttpClient SharedHttpClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private readonly HttpClient _http;
    private readonly Func<string, string?> _getEnvironmentVariable;

    public AiCommandService(HttpClient? httpClient = null, Func<string, string?>? getEnvironmentVariable = null)
    {
        _http = httpClient ?? SharedHttpClient;
        _getEnvironmentVariable = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
    }

    public static string CurrentOperatingSystemName() =>
        OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux";

    /// <summary>Human-readable shell name for the active terminal, from its executable, arguments and title.</summary>
    public static string DescribeShell(string? executable, IReadOnlyList<string>? arguments = null, string? title = null, bool isRemote = false)
    {
        var raw = (executable ?? "").Trim();
        var normalizedPath = raw.Replace('\\', '/');
        var name = Path.GetFileNameWithoutExtension(normalizedPath).ToLowerInvariant();
        var text = $"{raw} {string.Join(' ', arguments ?? [])} {title ?? ""}";
        var remote = isRemote || name == "ssh"
            || text.Contains("ssh.exe", StringComparison.OrdinalIgnoreCase)
            || (title?.Contains("ssh", StringComparison.OrdinalIgnoreCase) == true);
        if (remote) return "SSH remote";
        return name switch
        {
            "pwsh" or "powershell" => "PowerShell",
            "cmd" => "CMD",
            "wsl" => "WSL",
            "zsh" => "Zsh",
            "fish" => "Fish",
            "bash" or "sh" => IsGitBash(raw, text) ? "Git Bash" : "Bash",
            "" => "Shell",
            _ => name
        };
    }

    private static bool IsGitBash(string rawPath, string text) =>
        rawPath.Contains("Git", StringComparison.OrdinalIgnoreCase)
        || text.Contains("git-bash", StringComparison.OrdinalIgnoreCase)
        || text.Contains("Git Bash", StringComparison.OrdinalIgnoreCase)
        || text.Contains("MINGW", StringComparison.OrdinalIgnoreCase);

    public static string BuildSystemPrompt(string language = "zh-CN")
    {
        var languageName = LanguageName(language);
        return $"You are TermFold's inline terminal command generator. Reply in {languageName}. "
            + "Return exactly two lines: line 1 is one executable shell command with no markdown code fences "
            + "and no prompt prefix; line 2 is one short explanation. Output nothing else.";
    }

    /// <summary>
    /// Builds the generator prompt with the OS, shell, working directory and output-format requirements.
    /// Kept standalone so the CLI fallback can pass it unchanged on stdin.
    /// </summary>
    public static string BuildPrompt(AiCommandPromptContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return BuildPrompt(context.UserRequest, context.OperatingSystem, context.Shell, context.WorkingDirectory, context.Language);
    }

    public static string BuildPrompt(string userRequest, string operatingSystem, string shell, string workingDirectory, string language = "zh-CN")
    {
        var languageName = LanguageName(language);
        var directory = string.IsNullOrWhiteSpace(workingDirectory) ? "(unknown)" : workingDirectory.Trim();
        return string.Join('\n',
            "You are TermFold's inline terminal command generator.",
            $"Operating system: {operatingSystem}",
            $"Shell: {shell}",
            $"Working directory: {directory}",
            $"Reply in {languageName}.",
            "Return exactly two lines:",
            "Line 1: one executable shell command for the current shell, with no markdown code fences and no \"$ \" or \"> \" prompt prefix.",
            $"Line 2: one short explanation in {languageName}.",
            "Do not output any other text.",
            "",
            "User request:",
            userRequest?.Trim() ?? "");
    }

    private static string LanguageName(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return "Simplified Chinese";
        if (language.StartsWith("en", StringComparison.OrdinalIgnoreCase)) return "English";
        if (language.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase)
            || language.StartsWith("zh-HK", StringComparison.OrdinalIgnoreCase)
            || language.Contains("Hant", StringComparison.OrdinalIgnoreCase))
            return "Traditional Chinese";
        return "Simplified Chinese";
    }

    /// <summary>Cleans a model response into a command plus explanation and flags dangerous commands.</summary>
    public static AiCommandSuggestion ParseSuggestion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new AiCommandSuggestion("", "", false);
        var normalized = raw.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = new List<string>();
        foreach (var rawLine in normalized.Split('\n'))
        {
            var line = StripFenceLine(rawLine);
            if (line is null) continue;
            line = line.Trim();
            if (line.Length > 0) lines.Add(line);
        }
        if (lines.Count == 0) return new AiCommandSuggestion("", "", false);
        var command = StripPromptPrefix(lines[0]);
        var explanationParts = lines.Skip(1).Select(StripExplanationPrefix).Where(text => text.Length > 0);
        var explanation = string.Join(' ', explanationParts).Trim();
        return new AiCommandSuggestion(command, explanation, IsDangerousCommand(command));
    }

    private static string? StripFenceLine(string rawLine)
    {
        var line = rawLine.Trim();
        string fence;
        if (line.StartsWith("```", StringComparison.Ordinal)) fence = "```";
        else if (line.StartsWith("~~~", StringComparison.Ordinal)) fence = "~~~";
        else return line;
        var rest = line[fence.Length..].Trim();
        if (rest.EndsWith(fence, StringComparison.Ordinal)) rest = rest[..^fence.Length].Trim();
        if (rest.Length == 0) return null;
        var space = rest.IndexOf(' ');
        if (space < 0) return FenceLanguages.Contains(rest) ? null : rest;
        var head = rest[..space];
        if (FenceLanguages.Contains(head)) return rest[(space + 1)..].TrimStart();
        return rest;
    }

    private static string StripPromptPrefix(string command)
    {
        var text = command.Trim();
        if (text.Length >= 2 && text.StartsWith('`') && text.EndsWith('`') && text.IndexOf('`', 1) == text.Length - 1)
            text = text[1..^1].Trim();
        while (text.Length >= 2 && (text.StartsWith("$ ", StringComparison.Ordinal) || text.StartsWith("> ", StringComparison.Ordinal)))
            text = text[2..].TrimStart();
        if (text is "$" or ">") return "";
        return text;
    }

    private static string StripExplanationPrefix(string line)
    {
        var text = line.Trim();
        foreach (var prefix in new[] { "Explanation:", "Explanation：", "说明：", "說明：", "解释：", "解釋：" })
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return text[prefix.Length..].Trim();
        }
        return text;
    }

    public static bool IsDangerousCommand(string? command) => TerminalPasteGuard.IsDangerous(command);

    public async Task<AiCommandResult> GenerateAsync(AppSettings settings, AiCommandPromptContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(context.UserRequest))
            return new AiCommandResult(AiCommandStatus.Failed, Error: "The command request is empty.");

        var prompt = BuildPrompt(context);
        var endpoint = settings.AiApiEndpoint?.Trim() ?? "";
        if (endpoint.Length > 0)
        {
            var model = settings.AiModel?.Trim() ?? "";
            if (model.Length == 0)
                return new AiCommandResult(AiCommandStatus.NotConfigured, Error: "AI model is not configured.");
            var apiKey = ResolveApiKey(settings.AiApiKey, endpoint);
            return await GenerateWithOpenAiAsync(endpoint, apiKey, model, prompt, context.Language, cancellationToken).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(settings.ErrorExplainCommand))
        {
            string raw;
            try
            {
                raw = await ErrorExplainService.RunAsync(settings.ErrorExplainCommand, prompt, context.WorkingDirectory,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { return new AiCommandResult(AiCommandStatus.Failed, Error: ex.Message); }
            if (string.IsNullOrWhiteSpace(raw))
                return new AiCommandResult(AiCommandStatus.Failed, Error: "The CLI returned an empty response.");
            var suggestion = ParseSuggestion(raw);
            if (string.IsNullOrWhiteSpace(suggestion.Command))
                return new AiCommandResult(AiCommandStatus.Failed, Error: "The CLI did not return a command.");
            return new AiCommandResult(AiCommandStatus.Success, suggestion);
        }

        return new AiCommandResult(AiCommandStatus.NotConfigured);
    }

    public async Task<AiCommandResult> GenerateWithOpenAiAsync(string endpoint, string apiKey, string model, string prompt,
        string language = "zh-CN", CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return new AiCommandResult(AiCommandStatus.NotConfigured, Error: "The AI endpoint is not a valid http(s) URL.");

        var requestBody = new AiChatRequest(
            model?.Trim() ?? "",
            [
                new AiChatMessage("system", BuildSystemPrompt(language)),
                new AiChatMessage("user", prompt ?? "")
            ],
            0.2,
            512);
        var json = JsonSerializer.Serialize(requestBody, DataJsonContext.Instance.AiChatRequest);

        using var request = new HttpRequestMessage(HttpMethod.Post, uri);
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        if (!string.IsNullOrWhiteSpace(apiKey) && (uri.Scheme == Uri.UriSchemeHttps || uri.IsLoopback))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ApiTimeout);
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new AiCommandResult(AiCommandStatus.Failed, Error: $"HTTP {(int)response.StatusCode}");

            AiChatResponse? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize(body, DataJsonContext.Instance.AiChatResponse);
            }
            catch (JsonException)
            {
                return new AiCommandResult(AiCommandStatus.Failed, Error: "The AI response was not valid JSON.");
            }
            var content = parsed?.Choices?.FirstOrDefault()?.Message?.Content;
            if (string.IsNullOrWhiteSpace(content))
                return new AiCommandResult(AiCommandStatus.Failed, Error: "The AI returned an empty response.");
            var suggestion = ParseSuggestion(content);
            if (string.IsNullOrWhiteSpace(suggestion.Command))
                return new AiCommandResult(AiCommandStatus.Failed, Error: "The AI did not return a command.");
            return new AiCommandResult(AiCommandStatus.Success, suggestion);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return new AiCommandResult(AiCommandStatus.Failed, Error: "The AI request timed out."); }
        catch (HttpRequestException ex) { return new AiCommandResult(AiCommandStatus.Failed, Error: ex.Message); }
        catch (IOException ex) { return new AiCommandResult(AiCommandStatus.Failed, Error: ex.Message); }
    }

    // Imported files never supply a key. Only a path change within the same origin can reuse one.
    internal static string KeyForImport(AppSettings? local, string? endpoint)
    {
        if (local is null || string.IsNullOrWhiteSpace(local.AiApiKey))
        {
            return "";
        }
        if (string.IsNullOrWhiteSpace(local.AiApiEndpoint) && string.IsNullOrWhiteSpace(endpoint))
        {
            return local.AiApiKey;
        }
        return Uri.TryCreate(local.AiApiEndpoint?.Trim(), UriKind.Absolute, out var previous)
            && Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var next)
            && next.Scheme is "https" or "http"
            && previous.Scheme == next.Scheme && previous.Port == next.Port
            && string.Equals(previous.IdnHost, next.IdnHost, StringComparison.OrdinalIgnoreCase)
            ? local.AiApiKey : "";
    }

    private string ResolveApiKey(string? configured, string endpoint)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return configured.Trim();
        if (!Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort)
        {
            return "";
        }
        string? envName = uri.Host.ToLowerInvariant() switch
        {
            "api.openai.com" => "OPENAI_API_KEY",
            "api.deepseek.com" => "DEEPSEEK_API_KEY",
            _ => null
        };
        if (envName is null) return "";
        var value = _getEnvironmentVariable(envName);
        return string.IsNullOrWhiteSpace(value) ? "" : value.Trim();
    }
}
