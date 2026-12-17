using TermFold.Desktop;

namespace TermFold.Tests;

/// <summary>GitHub decides the version; Gitee only serves the download when it has that exact version.</summary>
public sealed class UpdateSourceTests
{
    private static AvailableUpdate Update(string version, string host) => new(
        new ChannelManifest { SchemaVersion = 1, Channel = "stable", Version = version },
        new UpdateAsset { FileName = $"TermFold-{version}-win-x64.zip", Url = $"https://{host}/x" });

    [Fact]
    public void Same_version_downloads_from_gitee()
        => Assert.Contains("gitee", UpdateService.Choose(Update("0.2.55", "github.com"), Update("0.2.55", "gitee.com"))!.Asset.Url);

    [Fact]
    public void Lagging_gitee_is_ignored()
    {
        var chosen = UpdateService.Choose(Update("0.2.55", "github.com"), Update("0.2.53", "gitee.com"))!;
        Assert.Equal("0.2.55", chosen.Manifest.Version);
        Assert.Contains("github", chosen.Asset.Url);
    }

    [Fact]
    public void Gitee_without_the_latest_or_missing_falls_back_to_github()
        => Assert.Contains("github", UpdateService.Choose(Update("0.2.55", "github.com"), null)!.Asset.Url);

    [Fact]
    public void No_update_on_github_means_no_update_even_if_gitee_claims_one()
        => Assert.Null(UpdateService.Choose(null, Update("0.2.99", "gitee.com")));
}
