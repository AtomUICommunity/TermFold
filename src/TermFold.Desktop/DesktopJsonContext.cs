using System.Text.Json;
using System.Text.Json.Serialization;
using TermFold.Data;

namespace TermFold.Desktop;

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata, WriteIndented = true, PropertyNameCaseInsensitive = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip)]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(PaneNode))]
[JsonSerializable(typeof(List<TermFold.Data.PaneNode>))]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(UiVerificationResult))]
#if TERMFOLD_VERIFY
[JsonSerializable(typeof(ToolProfile))]
#endif
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(UpdateState))]
[JsonSerializable(typeof(UpdateInstallPlan))]
internal partial class DesktopJsonContext : JsonSerializerContext
{
    public static DesktopJsonContext Instance { get; } = new(new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip
    });
}

internal sealed record UiVerificationResult(bool Passed, IReadOnlyList<string> Checks, string? Error = null);
