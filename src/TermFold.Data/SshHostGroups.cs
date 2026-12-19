namespace TermFold.Data;

/// <summary>Ordering and display helpers for SSH hosts with user metadata.</summary>
public static class SshHostMetadataOrdering
{
    /// <summary>Favorites first, then group name, then host alias.</summary>
    public static IReadOnlyList<SshHostConfig> Sort(IEnumerable<SshHostConfig> hosts, IEnumerable<SshHostMetadata>? metadata)
    {
        var byAlias = (metadata ?? []).Where(m => !string.IsNullOrWhiteSpace(m.HostAlias))
            .GroupBy(m => m.HostAlias, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        return hosts
            .OrderByDescending(h => byAlias.TryGetValue(h.Alias, out var m) && m.IsFavorite)
            .ThenBy(h => byAlias.TryGetValue(h.Alias, out var m) && !string.IsNullOrWhiteSpace(m.Group) ? m.Group : "\uFFFF", StringComparer.OrdinalIgnoreCase)
            .ThenBy(h => h.Alias, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static IReadOnlyList<string> SortAliases(IEnumerable<string> aliases, IEnumerable<SshHostMetadata>? metadata)
    {
        var list = metadata?.ToList() ?? [];
        return aliases
            .OrderByDescending(alias => FindMetadata(list, alias)?.IsFavorite == true)
            .ThenBy(alias => FindMetadata(list, alias) is { Group: var g } && !string.IsNullOrWhiteSpace(g) ? g : "\uFFFF", StringComparer.OrdinalIgnoreCase)
            .ThenBy(alias => alias, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static SshHostMetadata? FindMetadata(IEnumerable<SshHostMetadata>? metadata, string alias) =>
        (metadata ?? []).FirstOrDefault(m => string.Equals(m.HostAlias, alias, StringComparison.OrdinalIgnoreCase));

    /// <summary>Gets or adds the metadata entry for <paramref name="alias"/>.</summary>
    public static SshHostMetadata GetOrAdd(List<SshHostMetadata> metadata, string alias)
    {
        var found = FindMetadata(metadata, alias);
        if (found is not null) return found;
        found = new SshHostMetadata { HostAlias = alias };
        metadata.Add(found);
        return found;
    }

    /// <summary>Menu label: "[Group] alias" or "alias", with a star for favorites.</summary>
    public static string DisplayLabel(string alias, SshHostMetadata? metadata)
    {
        var group = metadata?.Group?.Trim() ?? "";
        var text = group.Length > 0 ? $"[{group}] {alias}" : alias;
        return metadata?.IsFavorite == true ? "★ " + text : text;
    }
}
