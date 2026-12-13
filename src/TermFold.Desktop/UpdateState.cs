using System.Text.Json;

namespace TermFold.Desktop;

/// <summary>
/// Last known update state. Downloaded packages and the "later" decision survive a restart, so an
/// update the user postponed is still installable next time without downloading it again.
/// </summary>
internal sealed class UpdateState
{
    public string Channel { get; set; } = "preview";
    public string? Version { get; set; }
    public string? FileName { get; set; }
    public string? Url { get; set; }
    public string? Sha256 { get; set; }
    public long Size { get; set; }
    /// <summary>"zip" (built-in updater) or "installer" (silent setup.exe fallback).</summary>
    public string? Kind { get; set; }
    /// <summary>Verified payload path; only set once the SHA256 check passed.</summary>
    public string? Path { get; set; }
    public string? Directory { get; set; }
    public DateTimeOffset? DownloadedAt { get; set; }
    public string? SkippedVersion { get; set; }
    public string? LastError { get; set; }

    private static string FilePath => System.IO.Path.Combine(Program.DataDirectory, "update-state.json");

    public static UpdateState Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new();
            return JsonSerializer.Deserialize(File.ReadAllText(FilePath), DesktopJsonContext.Instance.UpdateState) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public void Save()
    {
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, DesktopJsonContext.Instance.UpdateState));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Serilog.Log.Warning(ex, "Saving the update state failed");
        }
    }

    /// <summary>True when the recorded payload is still on disk and belongs to the expected newer version.</summary>
    public bool HasVerifiedPayload(string? currentVersion) =>
        !string.IsNullOrWhiteSpace(Path) && File.Exists(Path) && Version is not null
        && !string.IsNullOrWhiteSpace(FileName)
        && string.Equals(System.IO.Path.GetFileName(Path), FileName, StringComparison.OrdinalIgnoreCase)
        && AppVersion.Compare(Version, currentVersion ?? "0.0.0") > 0;

    /// <summary>A skip only applies until that version ships; once installed it can be forgotten.</summary>
    public void SkipIfStale(string? currentVersion)
    {
        if (SkippedVersion is not null && currentVersion is not null
            && AppVersion.Compare(SkippedVersion, currentVersion) <= 0)
            SkippedVersion = null;
    }

    /// <summary>
    /// Drops the downloaded payload once its version is the one that is running, so a finished update
    /// does not keep an extra copy of the app on disk.
    /// </summary>
    public void ClearInstalled(string? currentVersion)
    {
        if (Version is null || currentVersion is null || AppVersion.Compare(Version, currentVersion) > 0) return;
        var directory = Directory;
        Version = null; FileName = null; Url = null; Sha256 = null; Size = 0; Kind = null;
        Path = null; Directory = null; DownloadedAt = null; LastError = null;
        SkipIfStale(currentVersion);
        Save();
        if (directory is not null)
        {
            try { if (System.IO.Directory.Exists(directory)) System.IO.Directory.Delete(directory, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Serilog.Log.Warning(ex, "Deleting the installed update payload failed"); }
        }
    }
}
