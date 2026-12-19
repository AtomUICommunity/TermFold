using Iciclecreek.Terminal;
using TermFold.Data;
using TermFold.Protocol;
using Serilog;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, ProjectManifest> _manifests = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<TerminalHighlightRule>> _manifestHighlights = new(StringComparer.Ordinal);

    private ProjectManifest? ManifestFor(ProjectProfile? project) =>
        project is not null && _manifests.TryGetValue(project.Id, out var manifest) ? manifest : null;

    private IReadOnlyList<TerminalHighlightRule> HighlightRulesFor(string? projectId) =>
        projectId is not null && _manifestHighlights.TryGetValue(projectId, out var rules) ? rules : Array.Empty<TerminalHighlightRule>();

    private static IReadOnlyList<TerminalHighlightRule> BuildHighlightRules(ProjectManifest? manifest)
    {
        if (manifest is null) return Array.Empty<TerminalHighlightRule>();
        var rules = new List<TerminalHighlightRule>();
        foreach (var trigger in manifest.Triggers ?? [])
        {
            if (string.IsNullOrWhiteSpace(trigger.HighlightColor)) continue;
            if (TerminalHighlightRule.TryCreate(trigger.Pattern, trigger.HighlightColor, out var rule) && rule is not null)
                rules.Add(rule);
            if (rules.Count >= TriggerMatcherLimits.MaxHighlightRules) break;
        }
        return rules.Count == 0 ? Array.Empty<TerminalHighlightRule>() : rules;
    }

    private void ApplyManifestHighlights(string projectId)
    {
        var rules = BuildHighlightRules(_manifests.GetValueOrDefault(projectId));
        if (rules.Count == 0) _manifestHighlights.Remove(projectId);
        else _manifestHighlights[projectId] = rules;
        foreach (var (sessionId, terminal) in _terminals)
        {
            var session = _sessions.FirstOrDefault(s => s.Id == sessionId);
            if (session?.ProjectId == projectId)
                terminal.HighlightRules = rules.Count == 0 ? null : rules;
        }
    }

    internal async Task LoadProjectManifestAsync(ProjectProfile project)
    {
        var manifest = ProjectManifest.TryLoad(project.Directory, out var error);
        if (manifest is null)
        {
            _manifests.Remove(project.Id);
            ApplyManifestHighlights(project.Id);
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
                    ApplyManifestHighlights(project.Id);
                    return;
                }
                _catalog.Edit(project.Id, p => p.TrustedManifestHash = hash);
            }
        }
        _manifests[project.Id] = manifest;
        ApplyManifestHighlights(project.Id);
    }

    private string WorktreeSetupCommandFor(ProjectProfile project) =>
        !string.IsNullOrWhiteSpace(project.WorktreeSetupCommand)
            ? project.WorktreeSetupCommand
            : ManifestFor(project)?.WorktreeSetupCommand ?? "";
}

internal static class TriggerMatcherLimits
{
    public const int MaxHighlightRules = 64;
}
