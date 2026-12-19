using System.Text.Json;
using System.Text.Json.Serialization;

namespace TermFold.Data;

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata, PropertyNameCaseInsensitive = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip)]
[JsonSerializable(typeof(ProjectProfile))]
[JsonSerializable(typeof(ToolProfile))]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(PaneNode))]
[JsonSerializable(typeof(SavedLayout))]
[JsonSerializable(typeof(WorkspacePaneState))]
[JsonSerializable(typeof(List<WorkspacePaneState>))]
[JsonSerializable(typeof(Dictionary<string, WorkspacePaneState>))]
[JsonSerializable(typeof(ProjectLaunchPlan))]
[JsonSerializable(typeof(SessionMetadata))]
[JsonSerializable(typeof(TermFoldSnapshot))]
[JsonSerializable(typeof(ProjectManifest))]
[JsonSerializable(typeof(CommandHistoryEntry))]
[JsonSerializable(typeof(LayoutTemplateFile))]
[JsonSerializable(typeof(UpdateInstallPlan))]
[JsonSerializable(typeof(SshHostMetadata))]
[JsonSerializable(typeof(List<SshHostMetadata>))]
[JsonSerializable(typeof(SettingsSyncBundle))]
[JsonSerializable(typeof(List<CommandTemplate>))]
[JsonSerializable(typeof(List<LayoutTemplate>))]
[JsonSerializable(typeof(Dictionary<string, List<string>>))]
[JsonSerializable(typeof(AiChatMessage))]
[JsonSerializable(typeof(AiChatRequest))]
[JsonSerializable(typeof(AiChatChoiceMessage))]
[JsonSerializable(typeof(AiChatChoice))]
[JsonSerializable(typeof(AiChatResponse))]
[JsonSerializable(typeof(List<AiChatMessage>))]
[JsonSerializable(typeof(List<AiChatChoice>))]
[JsonSerializable(typeof(AiCommandSuggestion))]
internal partial class DataJsonContext : JsonSerializerContext
{
    public static DataJsonContext Instance { get; } = new(new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip
    });
}
