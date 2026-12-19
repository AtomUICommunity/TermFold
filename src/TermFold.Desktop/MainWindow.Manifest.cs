using TermFold.Data;
using TermFold.Protocol;
using Serilog;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, ProjectManifest> _manifests = new(StringComparer.Ordinal);

    private ProjectManifest? ManifestFor(ProjectProfile? project) =>
        project is not null && _manifests.TryGetValue(project.Id, out var manifest) ? manifest : null;

    internal async Task LoadProjectManifestAsync(ProjectProfile project)
    {
        var manifest = ProjectManifest.TryLoad(project.Directory, out var error);
        if (manifest is null)
        {
            _manifests.Remove(project.Id);
            if (error is { Length: > 0 }) Log.Warning("Project manifest {Directory}: {Error}", project.Directory, error);
            return;
        }
        if (manifest.RequiresTrust)
        {
            var hash = ProjectManifest.ContentHash(project.Directory);
            if (!string.Equals(project.TrustedManifestHash, hash, StringComparison.OrdinalIgnoreCase))
            {
                var trusted = await ConfirmAsync(Localization.Strings.T("Manifest.TrustTitle"),
                    Localization.Strings.F("Manifest.TrustConfirm", project.Name, project.Directory), this);
                if (!trusted)
                {
                    _manifests.Remove(project.Id);
                    return;
                }
                _catalog.Edit(project.Id, p => p.TrustedManifestHash = hash);
            }
        }
        _manifests[project.Id] = manifest;
    }

    private string WorktreeSetupCommandFor(ProjectProfile project) =>
        !string.IsNullOrWhiteSpace(project.WorktreeSetupCommand)
            ? project.WorktreeSetupCommand
            : ManifestFor(project)?.WorktreeSetupCommand ?? "";
}
