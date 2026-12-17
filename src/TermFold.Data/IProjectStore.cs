namespace TermFold.Data;

/// <summary>Where projects are kept. <see cref="TermFoldStore"/> keeps them in SQLite; tests keep them in memory.</summary>
public interface IProjectStore
{
    /// <summary>Every saved project, favourites first and then by name.</summary>
    IReadOnlyList<ProjectProfile> LoadProjects();

    /// <summary>Adds the project or replaces the saved one with the same id.</summary>
    void SaveProject(ProjectProfile project);

    /// <summary>Deletes the project and everything saved for it.</summary>
    void DeleteProject(string id);
}
