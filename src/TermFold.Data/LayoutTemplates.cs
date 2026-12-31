using System.Text.Json;

namespace TermFold.Data;

/// <summary>What one pane of a workspace runs, as a layout template records it.</summary>
public sealed record LayoutPaneLaunch(string? ToolId, string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory, string? Name);

/// <summary>
/// Layout templates that keep a workspace's whole pane tree: split directions and sizes, and what each pane runs
/// in which folder. Folders are stored relative to the project, so one template serves every project.
/// </summary>
public static class LayoutTemplates
{
    public const int MaxPanes = 16;

    /// <summary>Records <paramref name="root"/>; <paramref name="describe"/> says what a session runs (null skips it).</summary>
    public static LayoutTemplateNode? Capture(PaneNode? root, string projectDirectory, Func<string, LayoutPaneLaunch?> describe)
    {
        if (root is null) return null;
        if (root.SessionId is { } id)
        {
            if (describe(id) is not { } launch) return null;
            return new LayoutTemplateNode
            {
                ToolId = launch.ToolId,
                Executable = launch.Executable,
                Arguments = launch.Arguments.ToList(),
                RelativeDirectory = Relative(projectDirectory, launch.WorkingDirectory),
                Name = launch.Name
            };
        }
        var first = Capture(root.First, projectDirectory, describe);
        var second = Capture(root.Second, projectDirectory, describe);
        if (first is null || second is null) return first ?? second;
        return new LayoutTemplateNode
        {
            Orientation = root.Orientation is "horizontal" ? "horizontal" : "vertical",
            Ratio = Math.Clamp(root.Ratio, 0.1, 0.9),
            First = first,
            Second = second
        };
    }

    /// <summary>The panes of a template in order, left to right and top to bottom.</summary>
    public static IEnumerable<LayoutTemplateNode> Panes(LayoutTemplateNode? node)
    {
        if (node is null) yield break;
        if (!node.IsSplit) { yield return node; yield break; }
        foreach (var pane in Panes(node.First)) yield return pane;
        foreach (var pane in Panes(node.Second)) yield return pane;
    }

    /// <summary>
    /// The folder a pane starts in. A template comes from a file anyone can write, so the folder must stay
    /// inside the project: "..", rooted paths and other drives fall back to the project folder.
    /// </summary>
    public static string ResolveDirectory(string projectDirectory, string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)) return projectDirectory;
        var root = Path.GetFullPath(projectDirectory);
        var full = Path.GetFullPath(Path.Combine(root, relative));
        var rootWithSeparator = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return full.Equals(root, comparison) || full.StartsWith(rootWithSeparator, comparison) ? full : projectDirectory;
    }

    /// <summary>Checks a template read from a file; throws <see cref="InvalidDataException"/> when it is unusable.</summary>
    public static void Validate(LayoutTemplate template)
    {
        if (string.IsNullOrWhiteSpace(template.Name)) throw new InvalidDataException("A layout template has no name.");
        if (template.Tree is null)
        {
            // Older templates start this many shells one by one, so the count needs the same limit as a tree.
            if (template.PaneCount is < 1 or > MaxPanes)
            {
                throw new InvalidDataException($"Layout template '{template.Name}' must have 1 to {MaxPanes} panes.");
            }
            return;
        }
        var count = 0;
        Check(template.Tree, 0);
        void Check(LayoutTemplateNode node, int depth)
        {
            if (depth > MaxPanes) throw new InvalidDataException($"Layout template '{template.Name}' nests too deep.");
            if (node.IsSplit)
            {
                if (node.Orientation is not ("vertical" or "horizontal"))
                    throw new InvalidDataException($"Layout template '{template.Name}' has an unknown split direction.");
                node.Ratio = double.IsFinite(node.Ratio) ? Math.Clamp(node.Ratio, 0.1, 0.9) : 0.5;
                Check(node.First!, depth + 1);
                Check(node.Second!, depth + 1);
                return;
            }
            if (node.First is not null || node.Second is not null)
                throw new InvalidDataException($"Layout template '{template.Name}' has a split with one side.");
            if (++count > MaxPanes) throw new InvalidDataException($"Layout template '{template.Name}' has more than {MaxPanes} panes.");
            if (string.IsNullOrWhiteSpace(node.ToolId) && string.IsNullOrWhiteSpace(node.Executable))
                throw new InvalidDataException($"A pane of layout template '{template.Name}' runs nothing.");
            node.Arguments ??= new();
            if (node.Arguments.Any(a => a is null || a.Contains('\0')))
                throw new InvalidDataException($"A pane of layout template '{template.Name}' has an invalid argument.");
        }
        template.PaneCount = count;
    }

    /// <summary>
    /// Starts <paramref name="count"/> panes in order. When one fails, the ones already started are removed again, so
    /// a template never leaves half a workspace or orphan terminals.
    /// </summary>
    public static async Task<IReadOnlyList<string>> StartAllAsync(int count, Func<int, Task<string>> start, Func<string, Task> remove)
    {
        if (count is < 1 or > MaxPanes)
        {
            throw new InvalidDataException($"A layout template must have 1 to {MaxPanes} panes.");
        }
        var started = new List<string>();
        try
        {
            for (var i = 0; i < count; i++)
            {
                started.Add(await start(i));
            }
            return started;
        }
        catch
        {
            foreach (var id in started)
            {
                await remove(id);
            }
            throw;
        }
    }

    public static async Task ExportAsync(string path, IEnumerable<LayoutTemplate> templates)
    {
        var file = new LayoutTemplateFile { Templates = templates.ToList() };
        var temp = path + ".tmp";
        await using (var stream = File.Create(temp))
            await JsonSerializer.SerializeAsync(stream, file, DataJsonContext.Instance.LayoutTemplateFile);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Reads templates from a file and gives them new ids, so importing twice never overwrites.</summary>
    public static async Task<IReadOnlyList<LayoutTemplate>> ImportAsync(string path)
    {
        if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException("The layout template file is larger than 1 MB.");
        await using var stream = File.OpenRead(path);
        var file = await JsonSerializer.DeserializeAsync(stream, DataJsonContext.Instance.LayoutTemplateFile)
            ?? throw new InvalidDataException("The file holds no layout templates.");
        if (file.SchemaVersion != 1) throw new InvalidDataException($"Unsupported layout template file version {file.SchemaVersion}.");
        foreach (var template in file.Templates)
        {
            Validate(template);
            template.Id = Guid.NewGuid().ToString("N");
        }
        return file.Templates;
    }

    private static string Relative(string projectDirectory, string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return "";
        try
        {
            var relative = Path.GetRelativePath(projectDirectory, directory);
            // Outside the project the template cannot carry it: the pane starts in the project folder.
            return relative == "." || relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? "" : relative.Replace('\\', '/');
        }
        catch (ArgumentException) { return ""; }
    }
}
