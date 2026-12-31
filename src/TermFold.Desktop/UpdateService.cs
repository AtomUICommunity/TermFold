using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace TermFold.Desktop;

internal static class UpdateErrorCodes
{
    public const string InvalidVersion = "invalid-version";
    public const string UnknownChannel = "unknown-channel";
    public const string EmptyManifest = "empty-manifest";
    public const string ManifestMismatch = "manifest-mismatch";
    public const string ManifestMissingSignature = "manifest-missing-signature";
    public const string ManifestInvalidSignature = "manifest-invalid-signature";
    public const string PackageVersionMismatch = "package-version-mismatch";
    public const string PackageSourceInvalid = "package-source-invalid";
    public const string PackageMetadataInvalid = "package-metadata-invalid";
    public const string PackageLengthMismatch = "package-length-mismatch";
    public const string PackageSizeExceeded = "package-size-exceeded";
    public const string PackageIncomplete = "package-incomplete";
    public const string PackageHashMismatch = "package-hash-mismatch";
}

internal sealed class UpdateException(string code, string message) : IOException(message)
{
    public string Code { get; } = code;
}

internal static class AppVersion
{
    public static string Current => typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
    public static bool IsPreview => IsPreviewVersion(Current);
    public static string BrandName => IsPreview ? "TermFold Preview" : "TermFold";
    public static bool IsPreviewVersion(string? version) => !string.IsNullOrWhiteSpace(version) && version.Split('+')[0].Contains('-');
    public static int Compare(string left, string right)
    {
        var a = Parse(left); var b = Parse(right);
        var core = a.Core.CompareTo(b.Core);
        if (core != 0) return core;
        if (a.Pre.Length == 0) return b.Pre.Length == 0 ? 0 : 1;
        if (b.Pre.Length == 0) return -1;
        for (var i = 0; i < Math.Min(a.Pre.Length, b.Pre.Length); i++)
        {
            var an = a.Pre[i].All(char.IsAsciiDigit); var bn = b.Pre[i].All(char.IsAsciiDigit);
            var av = a.Pre[i].TrimStart('0'); var bv = b.Pre[i].TrimStart('0');
            var c = an && bn ? (av.Length != bv.Length ? av.Length.CompareTo(bv.Length) : string.CompareOrdinal(av, bv)) : an != bn ? (an ? -1 : 1) : string.CompareOrdinal(a.Pre[i], b.Pre[i]);
            if (c != 0) return c;
        }
        return a.Pre.Length.CompareTo(b.Pre.Length);
    }
    private static (Version Core, string[] Pre) Parse(string value)
    {
        var parts = value.TrimStart('v').Split('+')[0].Split('-', 2);
        if (!Version.TryParse(parts[0], out var core) || core.Build < 0)
            throw new UpdateException(UpdateErrorCodes.InvalidVersion, "Invalid version format.");
        return (core, parts.Length > 1 ? parts[1].Split('.') : []);
    }
}

internal sealed class ChannelManifest
{
    public int SchemaVersion { get; set; }
    public string Channel { get; set; } = "";
    public string Version { get; set; } = "";
    public string ReleaseUrl { get; set; } = "";
    public List<UpdateAsset> Assets { get; set; } = [];
    public string? Signature { get; set; }
}
internal sealed class UpdateAsset
{
    public string Runtime { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Url { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }
}
internal sealed record AvailableUpdate(ChannelManifest Manifest, UpdateAsset Asset)
{
    public bool ManualDownload => string.IsNullOrEmpty(Asset.FileName);
    public string ReleasePage => $"https://github.com/{UpdateService.Repository}/releases/tag/v{Uri.EscapeDataString(Manifest.Version)}";
    public string Kind => Asset.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? "zip" : "installer";
}

/// <summary>Download telemetry consumed by the progress window and the status bar entry.</summary>
internal sealed record UpdateProgress(long Received, long Total, double BytesPerSecond, TimeSpan? Remaining)
{
    public double Fraction => Total <= 0 ? 0 : Math.Clamp((double)Received / Total, 0, 1);
}

internal sealed class UpdateService
{
    /// <summary>Canonical owner/repository used to build channel and asset URLs.</summary>
    public const string Repository = "AtomUICommunity/TermFold";
    /// <summary>Mirror repository on Gitee checked before GitHub for faster domestic downloads.</summary>
    public const string GiteeRepository = "yuexiaobai/term-fold";
    /// <summary>
    /// Every owner/repository this app accepts in a manifest. GitHub is case-insensitive and the project
    /// moved from Barryyue/TermFold to AtomUICommunity/TermFold, so manifests published before the move
    /// still point at the old path; both have to keep working or an installed app would reject its own
    /// update. The manifest's own signature and SHA-256 are what actually guard the payload.
    /// </summary>
    private static readonly string[] AcceptedRepositories = ["AtomUICommunity/TermFold", "Barryyue/TermFold"];
    private static readonly HttpClient SharedClient = CreateClient();
    private readonly HttpClient Client;
    internal UpdateService(HttpClient? client = null) => Client = client ?? SharedClient;
    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10), MaxResponseContentBufferSize = 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("TermFold/" + AppVersion.Current);
        return client;
    }
    /// <summary>Runtime prefix the release channel publishes: win, linux or osx plus the process architecture.</summary>
    internal static string RuntimeName() => (OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "osx" : "unsupported")
        + "-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

    /// <summary>Selects the native Linux package format for the current distro (.pkg.tar.zst on Arch, .rpm on RPM distros, .deb otherwise).</summary>
    internal static string PreferredLinuxInstallerExtension()
    {
        if (File.Exists("/usr/bin/pacman") || File.Exists("/etc/arch-release")) return ".pkg.tar.zst";
        if (File.Exists("/usr/bin/rpm") && !File.Exists("/usr/bin/dpkg")) return ".rpm";
        return ".deb";
    }
    // A portable archive may be unpacked anywhere. Only the system packages own both paths.
    internal static bool IsPackageManagedLinux(string? executable, Func<string, bool> exists) =>
        executable == "/opt/termfold/TermFold" && exists("/usr/bin/termfold") &&
        exists("/usr/share/applications/termfold.desktop");

    internal static bool PortableLinux => OperatingSystem.IsLinux() && !IsPackageManagedLinux(Environment.ProcessPath, File.Exists);

    public async Task<AvailableUpdate?> CheckAsync(string channel, CancellationToken cancellationToken = default)
    {
        if (channel is not ("stable" or "preview"))
            throw new UpdateException(UpdateErrorCodes.UnknownChannel, "Unknown update channel.");

        // GitHub is the source of truth; Gitee is only a faster download for the same version. Both are
        // asked at once so the mirror adds no wait. Trusting a lagging mirror once made clients climb
        // one mirrored version at a time instead of jumping straight to the latest release.
        var giteeUri = $"https://gitee.com/{GiteeRepository}/releases/download/channel-{channel}/{channel}.json";
        var githubUri = $"https://github.com/{Repository}/releases/download/channel-{channel}/{channel}.json";
        var giteeTask = FetchWithTimeoutAsync(giteeUri, channel, preferGiteeAsset: true, TimeSpan.FromSeconds(5), cancellationToken);
        var githubTask = FetchWithTimeoutAsync(githubUri, channel, preferGiteeAsset: false, TimeSpan.FromSeconds(12), cancellationToken);
        try { await Task.WhenAll(giteeTask, githubTask); }
        catch { /* inspected per task below */ }
        cancellationToken.ThrowIfCancellationRequested();

        if (!githubTask.IsCompletedSuccessfully)
        {
            // GitHub unreachable (common on mainland networks): the mirror is the only answer there is.
            // Without it either, GitHub's error surfaces.
            if (giteeTask.IsCompletedSuccessfully) return giteeTask.Result;
            return await githubTask;
        }
        return Choose(githubTask.Result, giteeTask.IsCompletedSuccessfully ? giteeTask.Result : null);
    }

    /// <summary>
    /// GitHub decides whether there is an update and which version it is. The Gitee download is used
    /// only when the mirror carries exactly that version; a mirror that lags (or claims more) is ignored.
    /// </summary>
    internal static AvailableUpdate? Choose(AvailableUpdate? github, AvailableUpdate? gitee) =>
        github is not null && gitee is not null && AppVersion.Compare(github.Manifest.Version, gitee.Manifest.Version) == 0
            ? gitee
            : github;

    private async Task<AvailableUpdate?> FetchWithTimeoutAsync(
        string uri, string channel, bool preferGiteeAsset, TimeSpan limit, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit);
        return await FetchManifestAsync(uri, channel, preferGiteeAsset, timeout.Token);
    }

    private async Task<AvailableUpdate?> FetchManifestAsync(
        string uri, string channel, bool preferGiteeAsset, CancellationToken cancellationToken)
    {
        using var response = await Client.GetAsync(uri, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var manifest = JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(cancellationToken), UpdateJsonContext.Default.ChannelManifest)
            ?? throw new UpdateException(UpdateErrorCodes.EmptyManifest, "Update manifest is empty.");
        if (manifest.SchemaVersion != 1 || manifest.Channel != channel || (channel == "stable" && manifest.Version.Contains('-')))
            throw new UpdateException(UpdateErrorCodes.ManifestMismatch, "Update manifest channel or version mismatch.");
        if (AppVersion.Compare(manifest.Version, AppVersion.Current) <= 0) return null;
        VerifyChannelSignature(manifest, ConfiguredManifestPublicKeyPem);
        var asset = SelectAsset(manifest, RuntimeName(), PortableLinux);
        if (asset is null)
        {
            // Use a trusted generated release URL. ReleaseUrl is outside the signed fields.
            return new AvailableUpdate(manifest, new UpdateAsset { Runtime = RuntimeName() });
        }
        // Gitee mirrors only the Windows self-update zip (scripts/mirror-gitee.ps1); every other
        // package -- the setup exe, macOS and Linux -- downloads from GitHub.
        if (preferGiteeAsset && OperatingSystem.IsWindows() && asset.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            asset = new UpdateAsset
            {
                Runtime = asset.Runtime,
                FileName = asset.FileName,
                Url = $"https://gitee.com/{GiteeRepository}/releases/download/v{manifest.Version}/{asset.FileName}",
                Sha256 = asset.Sha256,
                Size = asset.Size
            };
        }
        ValidateAsset(asset, manifest.Version);
        return new(manifest, asset);
    }
    internal static UpdateAsset? SelectAsset(ChannelManifest manifest, string runtime, bool portableLinux)
    {
        string[] extensions = runtime.StartsWith("win-", StringComparison.Ordinal) ? [".zip", ".exe"]
            : runtime.StartsWith("linux-", StringComparison.Ordinal) && !portableLinux ? [PreferredLinuxInstallerExtension()]
            : [];
        foreach (var extension in extensions)
        {
            var asset = manifest.Assets.FirstOrDefault(a => a.Runtime == runtime &&
                a.FileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
            if (asset != null)
            {
                return asset;
            }
        }
        return null;
    }

    internal const string EmbeddedManifestPublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE3Ng1CfNKg3YZDKZUwZNOjTOyWzJw
        a0DIK4I2ygIww7Ngmu1nudh/6ScLKXUaZFlqgImT97HYW/2PeQ1FA7CZKA==
        -----END PUBLIC KEY-----
        """;

    internal static string ConfiguredManifestPublicKeyPem => EmbeddedManifestPublicKeyPem;

    internal static byte[] CanonicalManifestPayload(ChannelManifest manifest)
    {
        var assets = string.Join("|", manifest.Assets
            .OrderBy(a => a.Runtime, StringComparer.Ordinal)
            .ThenBy(a => a.FileName, StringComparer.Ordinal)
            .Select(a => $"{a.Runtime}:{a.FileName}:{a.Sha256}:{a.Size}"));
        return System.Text.Encoding.UTF8.GetBytes($"{manifest.SchemaVersion}|{manifest.Channel}|{manifest.Version}|{assets}");
    }

    internal static void VerifyChannelSignature(ChannelManifest manifest, string? publicKeyPem)
    {
        if (string.IsNullOrWhiteSpace(publicKeyPem))
        {
            throw new UpdateException(UpdateErrorCodes.ManifestInvalidSignature, "Missing update verification key.");
        }
        if (string.IsNullOrWhiteSpace(manifest.Signature))
            throw new UpdateException(UpdateErrorCodes.ManifestMissingSignature, "Update manifest signature is missing.");
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(publicKeyPem);
        var signature = Convert.FromBase64String(manifest.Signature);
        if (!ecdsa.VerifyData(CanonicalManifestPayload(manifest), signature, HashAlgorithmName.SHA256))
            throw new UpdateException(UpdateErrorCodes.ManifestInvalidSignature, "Update manifest signature is invalid.");
    }

    internal static void ValidateAsset(UpdateAsset asset, string version)
    {
        const StringComparison pathComparison = StringComparison.OrdinalIgnoreCase;
        if (!Uri.TryCreate(asset.Url, UriKind.Absolute, out var uri))
            throw new UpdateException(UpdateErrorCodes.PackageVersionMismatch, "Update package does not match manifest version.");
        var isGitHub = uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            && AcceptedRepositories.Any(repository => uri.AbsolutePath.Equals($"/{repository}/releases/download/v{version}/{asset.FileName}", pathComparison));
        var isGitee = uri.Host.Equals("gitee.com", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.Equals($"/{GiteeRepository}/releases/download/v{version}/{asset.FileName}", pathComparison);
        if ((!isGitHub && !isGitee) || !asset.FileName.StartsWith($"TermFold-{version}-{asset.Runtime}", StringComparison.Ordinal))
            throw new UpdateException(UpdateErrorCodes.PackageVersionMismatch, "Update package does not match manifest version.");
        if (uri.Scheme != "https" || (!isGitHub && !isGitee) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new UpdateException(UpdateErrorCodes.PackageSourceInvalid, "Update package source URL is invalid.");
        if (asset.FileName != Path.GetFileName(asset.FileName) || asset.FileName.IndexOfAny(['/', '\\', ':']) >= 0 || string.IsNullOrWhiteSpace(asset.FileName) || asset.Size <= 0 || asset.Size > 2L * 1024 * 1024 * 1024 || asset.Sha256.Length != 64 || !asset.Sha256.All(Uri.IsHexDigit))
            throw new UpdateException(UpdateErrorCodes.PackageMetadataInvalid, "Update package metadata is invalid.");
    }
    /// <summary>
    /// A stable directory per payload, so an interrupted download is resumed from the same ".part"
    /// file after a restart instead of starting over in a new folder.
    /// </summary>
    public static string DownloadDirectory(string version, string fileName)
    {
        var key = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{version}|{fileName}")))[..12].ToLowerInvariant();
        return Path.Combine(Program.DataDirectory, "Updates", "download-" + key);
    }

    /// <summary>
    /// Streams the payload with byte-level progress and resumes a partial download with an HTTP range
    /// request. The verified file keeps the manifest name; an interrupted download stays as ".part".
    /// </summary>
    public async Task<string> DownloadAsync(AvailableUpdate update, IProgress<UpdateProgress>? progress = null,
        CancellationToken cancellationToken = default, string? directory = null)
    {
        try
        {
            return await DownloadCoreAsync(update, progress, cancellationToken, directory);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested
            && ex is HttpRequestException or IOException
            && Uri.TryCreate(update.Asset.Url, UriKind.Absolute, out var uri)
            && uri.Host.Equals("gitee.com", StringComparison.OrdinalIgnoreCase))
        {
            var githubAsset = new UpdateAsset
            {
                Runtime = update.Asset.Runtime,
                FileName = update.Asset.FileName,
                Url = $"https://github.com/{Repository}/releases/download/v{update.Manifest.Version}/{update.Asset.FileName}",
                Sha256 = update.Asset.Sha256,
                Size = update.Asset.Size
            };
            return await DownloadCoreAsync(new AvailableUpdate(update.Manifest, githubAsset), progress, cancellationToken, directory);
        }
    }

    private async Task<string> DownloadCoreAsync(AvailableUpdate update, IProgress<UpdateProgress>? progress = null,
        CancellationToken cancellationToken = default, string? directory = null)
    {
        var asset = update.Asset; ValidateAsset(asset, update.Manifest.Version);
        directory ??= DownloadDirectory(update.Manifest.Version, asset.FileName);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, asset.FileName);
        var partial = path + ".part";
        try
        {
            var existing = File.Exists(partial) ? new FileInfo(partial).Length : 0;
            if (existing >= asset.Size) { File.Delete(partial); existing = 0; }
            using var request = new HttpRequestMessage(HttpMethod.Get, asset.Url);
            if (existing > 0) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existing, null);
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                File.Delete(partial); existing = 0;
                return await DownloadCoreAsync(update, progress, cancellationToken, directory);
            }
            response.EnsureSuccessStatusCode();
            var resumed = response.StatusCode == System.Net.HttpStatusCode.PartialContent && existing > 0;
            if (!resumed) existing = 0;
            if (resumed && response.Content.Headers.ContentRange?.Length is long declared && declared != asset.Size)
                throw new UpdateException(UpdateErrorCodes.PackageLengthMismatch, "Update package length mismatch.");
            if (!resumed && response.Content.Headers.ContentLength is long size && size != asset.Size)
                throw new UpdateException(UpdateErrorCodes.PackageLengthMismatch, "Update package length mismatch.");
            var watch = Stopwatch.StartNew();
            var received = existing;
            var reported = TimeSpan.Zero;
            void Report()
            {
                if (progress is null) return;
                var seconds = watch.Elapsed.TotalSeconds;
                var speed = seconds > 0.2 ? (received - existing) / seconds : 0;
                var remaining = speed > 1 ? TimeSpan.FromSeconds((asset.Size - received) / speed) : (TimeSpan?)null;
                progress.Report(new UpdateProgress(received, asset.Size, speed, remaining));
            }
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var output = new FileStream(partial, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920]; int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    received += read;
                    if (received > asset.Size)
                        throw new UpdateException(UpdateErrorCodes.PackageSizeExceeded, "Update package exceeded declared size.");
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    // 10 Hz is enough for a progress bar and keeps the UI thread free.
                    if (progress is not null && watch.Elapsed - reported > TimeSpan.FromMilliseconds(100))
                    {
                        reported = watch.Elapsed; Report();
                    }
                }
            }
            if (received != asset.Size)
                throw new UpdateException(UpdateErrorCodes.PackageIncomplete, "Update package download incomplete.");
            Report();
            if (File.Exists(path)) File.Delete(path);
            File.Move(partial, path);
            await using var file = File.OpenRead(path);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken));
            if (!hash.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException(UpdateErrorCodes.PackageHashMismatch, "Update package SHA256 verification failed.");
            return path;
        }
        catch
        {
            // Keep ".part" so the next attempt can resume; only a verified file is ever trusted.
            if (File.Exists(path)) File.Delete(path);
            throw;
        }
    }
    // Call only from an explicit user action after DownloadAsync succeeds.
    public static void OpenInstaller(string verifiedPath) => Process.Start(new ProcessStartInfo(verifiedPath) { UseShellExecute = true });
}
