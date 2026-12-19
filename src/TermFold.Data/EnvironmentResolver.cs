using System.Collections;

namespace TermFold.Data;

public sealed record ResolvedLaunch(string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory,
    IReadOnlyDictionary<string, string> Environment);

public static class EnvironmentResolver
{
    /// <summary>Lowest to highest: inherited process, proxy defaults, global, tool, project, launch plan.</summary>
    public static Dictionary<string, string> Resolve(AppSettings settings, ToolProfile? tool = null,
        ProjectProfile? project = null, ProjectLaunchPlan? launchPlan = null, bool includeProcessEnvironment = true)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var environment = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (includeProcessEnvironment)
            foreach (DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
                if (entry.Key is string key && entry.Value is string value) environment[key] = value;
        if (!string.IsNullOrWhiteSpace(settings.GlobalProxy))
        {
            environment["HTTP_PROXY"] = settings.GlobalProxy;
            environment["HTTPS_PROXY"] = settings.GlobalProxy;
            environment["ALL_PROXY"] = settings.GlobalProxy;
        }
        Apply(settings.GlobalEnvironment);
        Apply(tool?.Environment);
        Apply(project?.Environment);
        Apply(launchPlan?.Environment);
        return environment;

        void Apply(Dictionary<string, string>? layer)
        {
            if (layer is null) return;
            foreach (var (key, value) in layer) environment[key] = value;
        }
    }

    public static ResolvedLaunch ResolveLaunch(AppSettings settings, ToolProfile tool, ProjectProfile project,
        ProjectLaunchPlan? launchPlan = null, bool includeProcessEnvironment = true)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(project);
        if (launchPlan is not null && (launchPlan.ProjectId != project.Id || launchPlan.ToolId != tool.Id))
            throw new ArgumentException("Launch plan project/tool IDs do not match the supplied profiles.", nameof(launchPlan));
        var directory = string.IsNullOrWhiteSpace(launchPlan?.WorkingDirectory) ? project.Directory : launchPlan.WorkingDirectory;
        var (executable, initialArguments) = ShellDiscovery.InTerminalGitBash(tool.Executable, (launchPlan?.Arguments ?? tool.Arguments).ToArray());
        IReadOnlyList<string> arguments = initialArguments;
        arguments = AppendWslWorkingDirectory(executable, arguments, directory);
        return new(executable, arguments, directory,
            Resolve(settings, tool, project, launchPlan, includeProcessEnvironment));
    }

    /// <summary>Adds --cd &lt;WindowsFolder&gt; to wsl.exe launches unless the arguments already set it.</summary>
    public static IReadOnlyList<string> AppendWslWorkingDirectory(string executable, IReadOnlyList<string> arguments, string directory)
    {
        if (string.IsNullOrWhiteSpace(executable) || string.IsNullOrWhiteSpace(directory)) return arguments;
        var normalizedExe = executable.Trim().Trim('"').Replace('\\', '/');
        if (!string.Equals(Path.GetFileNameWithoutExtension(normalizedExe), "wsl", StringComparison.OrdinalIgnoreCase))
            return arguments;
        if (arguments.Any(a => a.Equals("--cd", StringComparison.OrdinalIgnoreCase)
                || a.StartsWith("--cd=", StringComparison.OrdinalIgnoreCase)))
            return arguments;
        return [.. arguments, "--cd", directory];
    }
}
