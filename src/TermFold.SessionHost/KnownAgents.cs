using System.Text.RegularExpressions;
using TermFold.Protocol;

namespace TermFold.SessionHost;

/// <summary>Recognises the coding agents whose output the state heuristic may read.</summary>
internal static partial class KnownAgents
{
    private const string Names = "claude|codex|gemini|opencode|aider|copilot|antigravity|agy|cursor-agent|qwen|goose|amp|kimi|crush";
    private static readonly HashSet<string> Wrappers = new(StringComparer.OrdinalIgnoreCase)
        { "cmd", "powershell", "pwsh", "bash", "sh", "zsh", "wsl", "npx", "node", "bunx", "pnpm", "yarn", "uvx", "ssh" };

    public static bool Starts(LaunchSpec launch)
    {
        var name = BaseName(launch.Executable);
        return Exact().IsMatch(name)
            || Wrappers.Contains(name) && launch.Arguments.SelectMany(a => a.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .Any(word => Exact().IsMatch(BaseName(word)));
    }

    /// <summary>An agent started from a shell shows in the terminal title. A path is a folder, not a program.</summary>
    public static bool InTitle(string? title) => title is not null && title.IndexOfAny(['/', '\\']) < 0 && Word().IsMatch(title);

    private static string BaseName(string path)
    {
        var name = path.Trim().Trim('"', '\'');
        name = name[(name.LastIndexOfAny(['/', '\\']) + 1)..];
        var dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }

    [GeneratedRegex($"^(?:{Names})(?:-(?:code|cli))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Exact();

    [GeneratedRegex($@"(?<![\w-])(?:{Names})(?![\w-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Word();
}
