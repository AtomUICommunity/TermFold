using System.Text.Json;
using System.Text.Json.Serialization;

namespace TermFold.Desktop;

internal sealed class UpdateSettings
{
    public string Channel { get; set; } = "stable";
    public bool CheckOnStartup { get; set; } = true;
    /// <summary>Downloads in the background as soon as an update is found; the status bar shows progress.</summary>
    public bool AutoDownload { get; set; } = true;
    private static string SettingsPath => Path.Combine(Program.DataDirectory, "updates.json");
    public static UpdateSettings Load()
    {
        try { return File.Exists(SettingsPath) ? JsonSerializer.Deserialize(File.ReadAllText(SettingsPath), UpdateJsonContext.Default.UpdateSettings) ?? new() : new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }
    public void Save()
    {
        if (Channel is not ("stable" or "preview")) throw new UpdateException(UpdateErrorCodes.UnknownChannel, "Unknown update channel.");
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        var temp = SettingsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, UpdateJsonContext.Default.UpdateSettings));
        File.Move(temp, SettingsPath, true);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(UpdateSettings))]
[JsonSerializable(typeof(ChannelManifest))]
internal partial class UpdateJsonContext : JsonSerializerContext;
