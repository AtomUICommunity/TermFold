using TermFold.Data;
using TermFold.Desktop;

namespace TermFold.Tests;

public sealed class ProjectCatalogTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "termfold-catalog-" + Guid.NewGuid().ToString("N"));
    private readonly MemoryStore _store = new();
    private readonly ProjectCatalog _catalog;

    public ProjectCatalogTests()
    {
        Directory.CreateDirectory(_root);
        _catalog = new ProjectCatalog(_store);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Folder(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void A_new_folder_becomes_a_project_named_after_it_and_is_saved()
    {
        var project = _catalog.OpenOrAdd(Folder("alpha"));
        Assert.Equal("alpha", project.Name);
        Assert.Same(project, Assert.Single(_catalog.Items));
        Assert.Equal(project.Id, Assert.Single(_store.Saved.Values).Id);
    }

    [Fact]
    public void Opening_a_folder_again_returns_the_same_project_whatever_its_spelling()
    {
        var first = _catalog.OpenOrAdd(Folder("alpha"));
        var again = _catalog.OpenOrAdd(Folder("alpha") + Path.DirectorySeparatorChar);
        Assert.Same(first, again);
        if (OperatingSystem.IsWindows()) Assert.Same(first, _catalog.OpenOrAdd(Folder("alpha").ToUpperInvariant()));
        Assert.Single(_catalog.Items);
    }

    [Fact]
    public void Rename_saves_the_alias_and_an_empty_name_restores_the_folder_name()
    {
        var project = _catalog.OpenOrAdd(Folder("alpha"));
        Assert.Equal("Client A", _catalog.Rename(project.Id, "  Client A  ").Name);
        Assert.Equal("Client A", _store.Saved[project.Id].Name);
        Assert.Equal("alpha", _catalog.Rename(project.Id, "   ").Name);
    }

    [Fact]
    public void A_name_over_the_limit_is_refused_and_nothing_changes()
    {
        var project = _catalog.OpenOrAdd(Folder("alpha"));
        var atLimit = new string('x', DisplayNames.MaxLength);
        Assert.Equal(atLimit, _catalog.Rename(project.Id, atLimit).Name);
        var before = _catalog.Find(project.Id)!;
        Assert.Throws<ArgumentException>(() => _catalog.Rename(project.Id, new string('x', DisplayNames.MaxLength + 1)));
        Assert.Same(before, _catalog.Find(project.Id));
    }

    [Fact]
    public void An_edit_replaces_the_object_and_keeps_every_field_it_does_not_touch()
    {
        var project = _catalog.Edit(_catalog.OpenOrAdd(Folder("alpha")).Id, p =>
        {
            p.IsFavorite = true;
            p.Environment["KEY"] = "value";
        });
        var renamed = _catalog.Rename(project.Id, "Client A");
        Assert.NotSame(project, renamed);
        Assert.True(renamed.IsFavorite);
        Assert.Equal("value", renamed.Environment["KEY"]);
        Assert.Equal(project.Directory, renamed.Directory);
        // The copy owns its environment: changing it leaves the previous version alone.
        renamed.Environment["KEY"] = "changed";
        Assert.Equal("value", project.Environment["KEY"]);
    }

    [Fact]
    public void Relocating_onto_a_folder_another_project_uses_is_refused()
    {
        var alpha = _catalog.OpenOrAdd(Folder("alpha"));
        var beta = _catalog.OpenOrAdd(Folder("beta"));
        Assert.Throws<InvalidOperationException>(() => _catalog.Relocate(beta.Id, alpha.Directory));
        Assert.Equal(Folder("beta"), _catalog.Find(beta.Id)!.Directory);
        // Its own folder, or a new one, is fine.
        _catalog.Relocate(beta.Id, beta.Directory);
        Assert.Equal(Folder("gamma"), _catalog.Relocate(beta.Id, Folder("gamma")).Directory);
    }

    [Fact]
    public void Ordered_lists_favourites_first_then_by_name_as_a_restart_loads_them()
    {
        var zeta = _catalog.OpenOrAdd(Folder("zeta"));
        _catalog.OpenOrAdd(Folder("Alpha"));
        _catalog.OpenOrAdd(Folder("beta"));
        _catalog.Edit(zeta.Id, p => p.IsFavorite = true);
        Assert.Equal(["zeta", "Alpha", "beta"], _catalog.Ordered().Select(p => p.Name));

        var restarted = new ProjectCatalog(_store);
        restarted.Reload();
        Assert.Equal(_catalog.Ordered().Select(p => p.Id), restarted.Ordered().Select(p => p.Id));
        Assert.Equal(_catalog.Ordered().Select(p => p.Id), restarted.Items.Select(p => p.Id));
    }

    [Fact]
    public void Remove_deletes_from_the_list_and_the_store()
    {
        var alpha = _catalog.OpenOrAdd(Folder("alpha"));
        _catalog.Remove(alpha.Id);
        Assert.Empty(_catalog.Items);
        Assert.Empty(_store.Saved);
    }

    [Theory]
    [InlineData("  name  ", "name")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Check_trims_names(string? typed, string expected) => Assert.Equal(expected, DisplayNames.Check(typed));

    /// <summary>Keeps projects in memory and loads them in the order <see cref="TermFoldStore"/> does.</summary>
    private sealed class MemoryStore : IProjectStore
    {
        public Dictionary<string, ProjectProfile> Saved { get; } = new();

        public IReadOnlyList<ProjectProfile> LoadProjects() => Saved.Values.Select(p => p.Clone())
            .OrderByDescending(p => p.IsFavorite).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();

        public void SaveProject(ProjectProfile project) => Saved[project.Id] = project.Clone();

        public void DeleteProject(string id) => Saved.Remove(id);
    }
}
