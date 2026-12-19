using System.Text.Json;
using System.Text.RegularExpressions;
using TermFold.Protocol;

namespace TermFold.Data;

/// <summary>Optional repository-level configuration read from .termfold.json.</summary>
public sealed class ProjectManifest
{
    public int SchemaVersion { get; set; } = 1;
    public LayoutTemplate? LayoutTemplate { get; set; }
    public Dictionary<string, string> Environment { get; set; } = new();
    public string WorktreeSetupCommand { get; set; } = "";
    public List<TriggerDefinition> Triggers { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Skip,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly Regex SensitiveName = new(
        @"(?i)(secret|token|password|passwd|api[_-]?key|access[_-]?key|private[_-]?key|credential|auth)",
        RegexOptions.CultureInvariant);

    public const string FileName = ".termfold.json";
    public const int MaxFileBytes = 256 * 1024;

    public static string PathFor(string directory) => Path.Combine(directory, FileName);

    public static bool IsSensitiveEnvironmentName(string name) => SensitiveName.IsMatch(name);

    public static ProjectManifest? TryLoad(string directory, out string? error)
    {
        error = null;
        var path = PathFor(directory);
        if (!File.Exists(path)) return null;
        try
        {
            var info = new FileInfo(path);
            if (info.Length > MaxFileBytes) { error = "Project manifest is too large."; return null; }
            var manifest = JsonSerializer.Deserialize(File.ReadAllText(path), DataJsonContext.Instance.ProjectManifest);
            if (manifest is null) { error = "Project manifest is empty."; return null; }
            if (manifest.SchemaVersion != 1) { error = $"Unsupported manifest schema {manifest.SchemaVersion}."; return null; }
            if (manifest.Environment is null) manifest.Environment = new();
            manifest.Environment = manifest.Environment
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && !IsSensitiveEnvironmentName(pair.Key)
                    && pair.Key.IndexOf('=') < 0 && !pair.Key.Contains('\0') && pair.Value is not null && !pair.Value.Contains('\0'))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
            manifest.Triggers ??= new();
            manifest.Triggers = manifest.Triggers
                .Where(t => !string.IsNullOrWhiteSpace(t.Pattern) && t.Pattern.Length <= 512)
                .Take(64).ToList();
            return manifest;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            error = ex.Message;
            return null;
        }
    }

    public static string ContentHash(string directory)
    {
        var path = PathFor(directory);
        if (!File.Exists(path)) return "";
        try
        {
            var bytes = File.ReadAllBytes(path);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..32].ToLowerInvariant();
        }
        catch { return ""; }
    }

    /// <summary>True when applying the manifest would run a program or command, so the user must trust it first.</summary>
    public bool RequiresTrust
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(WorktreeSetupCommand)) return true;
            if (LayoutTemplate?.Tree is { } tree && LayoutTemplates.Panes(tree).Any(p =>
                !string.IsNullOrWhiteSpace(p.Executable) || p.ToolId is not null || p.Arguments.Count > 0))
                return true;
            return false;
        }
    }

    /// <summary>Environment overrides safe to apply; secrets are never loaded.</summary>
    public IReadOnlyDictionary<string, string> SafeEnvironment => Environment;
}
