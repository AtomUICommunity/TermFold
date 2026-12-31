using System.Text.Json;

namespace TermFold.Desktop;

/// <summary>
/// Last known update state. Downloaded packages and the "later" decision survive a restart, so an
/// update the user postponed is still installable next time without downloading it again.
/// </summary>
internal sealed class UpdateState
{
    public string Channel { get; set; } = "preview";
    public ChannelManifest? Manifest { get; set; }
    public string? Version { get; set; }
    public string? FileName { get; set; }
    public string? Url { get; set; }
    public string? Sha256 { get; set; }
    public long Size { get; set; }
    /// <summary>Verified package format.</summary>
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

    public bool HasVerifiedPayload(string? currentVersion)
    {
        if (string.IsNullOrWhiteSpace(Path) || Version is null || string.IsNullOrWhiteSpace(FileName) ||
            !string.Equals(System.IO.Path.GetFileName(Path), FileName, StringComparison.OrdinalIgnoreCase) ||
            Size <= 0 || string.IsNullOrWhiteSpace(Sha256))
        {
            return false;
        }
        try
        {
            return AppVersion.Compare(Version, currentVersion ?? "0.0.0") > 0 &&
                new FileInfo(Path).Length == Size && string.Equals(TermFold.Data.InstallFiles.Digest(Path), Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public void VerifyForInstall(string currentVersion, string channel)
    {
        if (Manifest == null || Manifest.Version != Version || Manifest.Channel != channel || Channel != channel)
        {
            throw new UpdateException(UpdateErrorCodes.ManifestMismatch, "Missing or stale update manifest.");
        }
        UpdateService.VerifyChannelSignature(Manifest, UpdateService.ConfiguredManifestPublicKeyPem);
        var asset = UpdateService.SelectAsset(Manifest, UpdateService.RuntimeName(), UpdateService.PortableLinux);
        if (asset is null || asset.FileName != FileName || asset.Size != Size || asset.Sha256 != Sha256 ||
            new AvailableUpdate(Manifest, asset).Kind != Kind || !HasVerifiedPayload(currentVersion))
        {
            throw new UpdateException(UpdateErrorCodes.PackageHashMismatch, "Invalid downloaded package.");
        }
        UpdateService.ValidateAsset(asset, Version!);
    }

    public void RemoveDownload()
    {
        if (Path == null || Version == null || string.IsNullOrWhiteSpace(FileName) || FileName != System.IO.Path.GetFileName(FileName))
        {
            return;
        }
        var folder = UpdateService.DownloadDirectory(Version, FileName);
        var expected = System.IO.Path.Combine(folder, FileName);
        try
        {
            TermFold.Data.InstallFiles.RequireUnlinked(expected);
            if (expected == Path && File.Exists(expected) && TermFold.Data.InstallFiles.Digest(expected).Equals(Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(expected);
                if (!System.IO.Directory.EnumerateFileSystemEntries(folder).Any())
                {
                    System.IO.Directory.Delete(folder);
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Serilog.Log.Warning(ex, "Could not remove update file");
        }
    }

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
        RemoveDownload();
        Manifest = null;
        Version = null; FileName = null; Url = null; Sha256 = null; Size = 0; Kind = null;
        Path = null; Directory = null; DownloadedAt = null; LastError = null;
        SkipIfStale(currentVersion);
        Save();
    }
}
