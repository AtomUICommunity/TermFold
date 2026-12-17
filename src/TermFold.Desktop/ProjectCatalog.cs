using TermFold.Data;

namespace TermFold.Desktop;

/// <summary>The rules every name typed into TermFold follows: projects, workspaces and terminals alike.</summary>
internal static class DisplayNames
{
    /// <summary>The longest project, workspace or terminal name accepted anywhere.</summary>
    public const int MaxLength = 80;

    /// <summary>Trims a typed name and rejects one that is too long. An empty result is the caller's to handle.</summary>
    public static string Check(string? typed)
    {
        var name = (typed ?? "").Trim();
        if (name.Length > MaxLength)
            throw new ArgumentException(Localization.Strings.F("Name.TooLongErr", MaxLength));
        return name;
    }

    /// <summary>A project's name from what was typed: empty means the folder's own name.</summary>
    public static string ForProject(string? typed, string directory)
    {
        var name = Check(typed);
        if (name.Length > 0) return name;
        var folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(directory));
        return string.IsNullOrWhiteSpace(folder) ? directory : folder;
    }
}

/// <summary>
/// The list of projects and the rules for changing it, kept apart from the window so every way of adding,
/// renaming, relocating or removing a project goes through the same checks: one name rule, one order (the
/// one a restart loads), and one folder per project.
/// </summary>
/// <remarks>
/// An edit saves a new <see cref="ProjectProfile"/> in place of the old one instead of changing it: the
/// sidebar keys its rows on the object, so a new object is how it learns that a row must be rebuilt.
/// </remarks>
internal sealed class ProjectCatalog
{
    private readonly IProjectStore _store;
    private readonly List<ProjectProfile> _items = [];

    public ProjectCatalog(IProjectStore store) => _store = store;

    /// <summary>The projects in the order they were loaded or added. Use <see cref="Ordered"/> to show them.</summary>
    public IReadOnlyList<ProjectProfile> Items => _items;

    /// <summary>Replaces the list with what the store holds, as at startup or after an import.</summary>
    public void Reload()
    {
        _items.Clear();
        _items.AddRange(_store.LoadProjects());
    }

    /// <summary>Projects in sidebar order: favourites first, then by name, the same order a restart loads.</summary>
    public IEnumerable<ProjectProfile> Ordered() => _items
        .OrderByDescending(p => p.IsFavorite)
        .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase); // as TermFoldStore.LoadProjects

    public ProjectProfile? Find(string? id) => id is null ? null : _items.FirstOrDefault(p => p.Id == id);

    /// <summary>The project that already uses <paramref name="directory"/>, other than <paramref name="exceptId"/>.</summary>
    public ProjectProfile? UsingDirectory(string directory, string? exceptId = null)
    {
        var wanted = Normalize(directory);
        return _items.FirstOrDefault(p => p.Id != exceptId && string.Equals(Normalize(p.Directory), wanted, DirectoryComparison));
    }

    /// <summary>The project for <paramref name="directory"/>: the one that has it already, or a new one named after the folder.</summary>
    public ProjectProfile OpenOrAdd(string directory)
    {
        var full = Normalize(directory);
        if (UsingDirectory(full) is { } existing) return existing;
        var project = new ProjectProfile { Directory = full, Name = DisplayNames.ForProject(null, full) };
        _store.SaveProject(project);
        _items.Add(project);
        return project;
    }

    /// <summary>
    /// Applies <paramref name="change"/> to a copy of the project, checks the result and saves it in place of
    /// the old one. An empty name becomes the folder's name; a folder another project uses is refused.
    /// </summary>
    public ProjectProfile Edit(string id, Action<ProjectProfile> change)
    {
        var current = Find(id) ?? throw new InvalidOperationException($"No project {id}.");
        var updated = current.Clone();
        change(updated);
        updated.Id = current.Id;
        updated.Directory = Normalize(updated.Directory);
        if (UsingDirectory(updated.Directory, id) is { } owner)
            throw new InvalidOperationException(Localization.Strings.F("Project.DirInUseErr", owner.Name));
        updated.Name = DisplayNames.ForProject(updated.Name, updated.Directory);
        _store.SaveProject(updated);
        _items[_items.IndexOf(current)] = updated;
        return updated;
    }

    public ProjectProfile Rename(string id, string? typed) => Edit(id, p => p.Name = typed ?? "");

    public ProjectProfile Relocate(string id, string directory) => Edit(id, p => p.Directory = directory);

    /// <summary>Deletes the project and what is saved for it. Closing its terminals is the caller's job.</summary>
    public void Remove(string id)
    {
        _store.DeleteProject(id);
        _items.RemoveAll(p => p.Id == id);
    }

    private static StringComparison DirectoryComparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static string Normalize(string directory) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
}
