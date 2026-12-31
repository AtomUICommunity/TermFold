using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TermFold.Tests;

/// <summary>
/// Guards the project layering described in AGENTS.md. A failure here means a dependency or call crossed a layer:
/// move the code, or change the rule below and AGENTS.md together when the new dependency is intended.
/// </summary>
public sealed class ArchitectureTests
{
    // "(build only)": ReferenceOutputAssembly=false, so the project is built and shipped alongside but its types are
    // not visible. The desktop app must reach the host through TermFold.Sessions, never by calling into it.
    private static readonly Dictionary<string, string[]> ProjectReferences = new()
    {
        ["TermFold.Protocol"] = [],
        ["TermFold.Data"] = ["TermFold.Protocol"],
        ["TermFold.Sessions"] = ["TermFold.Protocol"],
        ["TermFold.SessionHost"] = ["TermFold.Protocol"],
        ["TermFold.Cli"] = ["TermFold.Data", "TermFold.Protocol", "TermFold.Sessions"],
        ["TermFold.Desktop"] =
        [
            "Iciclecreek.Avalonia.Terminal", "TermFold.Cli (build only)", "TermFold.Data",
            "TermFold.SessionHost (build only)", "TermFold.Sessions"
        ],
        ["TermFold.Setup"] = []
    };

    // UI packages belong to the desktop app alone, so the host, CLI and data layer stay small and run headless.
    private static readonly Dictionary<string, string[]> Packages = new()
    {
        ["TermFold.Protocol"] = [],
        ["TermFold.Data"] = ["Microsoft.Data.Sqlite", "SQLitePCLRaw.bundle_e_sqlite3"],
        ["TermFold.Sessions"] = ["Porta.Pty"],
        ["TermFold.SessionHost"] = ["Porta.Pty"],
        ["TermFold.Cli"] = [],
        ["TermFold.Desktop"] =
        [
            "AtomUI.Desktop.Controls", "AtomUI.Desktop.Controls.Themes.AntDesign", "Avalonia.Desktop",
            "CommunityToolkit.Mvvm", "Serilog.Sinks.File"
        ],
        ["TermFold.Setup"] = []
    };

    private static readonly Regex JsonCall = new(@"\bJsonSerializer\s*\.\s*(?:Serialize|Deserialize)\w*\s*(?:<[^()]*>)?\s*\(");
    private static readonly Regex JsonMetadata = new(@"JsonContext\s*\.|\bTypeInfo\s*<");

    public static TheoryData<string> ProjectNames() => new(ProjectReferences.Keys);

    [Fact]
    public void Every_source_project_has_layering_rules()
    {
        var projects = Directory.GetDirectories(Path.Combine(Root, "src"))
            .Where(d => Directory.GetFiles(d, "*.csproj").Length > 0).Select(d => Path.GetFileName(d)!).Order();
        Assert.Equal(ProjectReferences.Keys.Order(), projects);
        Assert.Equal(ProjectReferences.Keys.Order(), Packages.Keys.Order());
    }

    [Theory]
    [MemberData(nameof(ProjectNames))]
    public void Project_references_follow_the_layering(string project)
    {
        var actual = Items(project, "ProjectReference").Select(e =>
            Path.GetFileNameWithoutExtension(e.Attribute("Include")!.Value.Replace('\\', '/'))
            + (string.Equals(e.Attribute("ReferenceOutputAssembly")?.Value, "false", StringComparison.OrdinalIgnoreCase) ? " (build only)" : ""));
        Assert.Equal(ProjectReferences[project], actual.Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(ProjectNames))]
    public void Packages_stay_in_their_layer(string project)
        => Assert.Equal(Packages[project],
            Items(project, "PackageReference").Select(e => e.Attribute("Include")!.Value).Order(StringComparer.Ordinal));

    [Theory]
    [InlineData("AtomUI.Desktop.Controls", "AtomUI")]
    [InlineData("AtomUI.Desktop.Controls.Themes.AntDesign", "AtomUI")]
    [InlineData("Avalonia.Desktop", "Avalonia")]
    public void Third_party_notices_match_desktop_packages_and_sources(string package, string component)
    {
        const string desktop = "TermFold.Desktop";
        var reference = Items(desktop, "PackageReference").Single(e => (string?)e.Attribute("Include") == package);
        var version = reference.Attribute("Version")!.Value;
        var notices = ReadText(Path.Combine(Root, "THIRD-PARTY-NOTICES.md"));
        var row = notices.Split('\n').Single(line => line.StartsWith($"| {component} | ", StringComparison.Ordinal));
        Assert.Contains($" {version},", row);
        if (component == "AtomUI")
        {
            Assert.Contains($"official AtomUI {version} NuGet packages", notices);
            Assert.Contains($"https://www.nuget.org/packages/{package}/{version}", row);
        }

        // Use the restored package's repository commit, independent of the reference submodule.
        using var assets = System.Text.Json.JsonDocument.Parse(ReadText(Path.Combine(Root, "src", desktop, "obj", "project.assets.json")));
        var library = assets.RootElement.GetProperty("libraries").GetProperty($"{package}/{version}");
        var nuspec = assets.RootElement.GetProperty("packageFolders").EnumerateObject()
            .Select(folder => Path.Combine(folder.Name, library.GetProperty("path").GetString()!, package.ToLowerInvariant() + ".nuspec"))
            .First(File.Exists);
        var repository = XDocument.Load(nuspec).Descendants().Single(e => e.Name.LocalName == "repository");
        var url = repository.Attribute("url")!.Value.TrimEnd('/');
        var commit = repository.Attribute("commit")!.Value;
        Assert.Contains($"{url}/tree/{commit}", row);
    }

    [Fact]
    public void Only_the_session_host_starts_a_pty()
    {
        // Sessions outlive the window because the host owns every PTY; one started elsewhere would die with its process.
        var files = SourceFiles().Where(f => Regex.IsMatch(ReadCode(f), @"\bPtyProvider\b")).ToArray();
        Assert.NotEmpty(files);
        Assert.All(files, f => Assert.StartsWith("src/TermFold.SessionHost/", Relative(f)));
    }

    [Fact]
    public void Json_calls_use_source_generated_metadata()
    {
        // Reflection-based JSON works in a normal build and fails only in the published Native AOT one.
        var calls = 0;
        var offenders = new List<string>();
        foreach (var file in SourceFiles())
        {
            var code = ReadCode(file);
            foreach (Match match in JsonCall.Matches(code))
            {
                calls++;
                if (!HasJsonMetadata(code, match.Index + match.Length))
                {
                    offenders.Add($"{Relative(file)}:{code.AsSpan(0, match.Index).Count('\n') + 1}");
                }
            }
        }
        Assert.NotEqual(0, calls);
        Assert.Empty(offenders);
    }

    [Theory]
    [InlineData("JsonSerializer.Serialize(value)", false)]
    [InlineData("JsonSerializer.Deserialize<List<string>>(text, options)", false)]
    [InlineData("JsonSerializer.Serialize(value, DataJsonContext.Instance.AppSettings)", true)]
    [InlineData("JsonSerializer.Serialize(Pick(\")\", a[0]), TypeInfo<T>())", true)]
    [InlineData("JsonSerializer.Deserialize(JsonSerializer.Serialize(value, DataJsonContext.Instance.AppSettings), typeof(AppSettings))", false)]
    public void Json_check_looks_at_the_arguments_of_the_call_itself(string code, bool expected)
    {
        var match = JsonCall.Match(code);
        Assert.True(match.Success);
        Assert.Equal(expected, HasJsonMetadata(code, match.Length));
    }

    [Fact]
    public void No_stock_avalonia_theme_is_used()
    {
        // AtomUI themes every control; a second theme would hide a control that AtomUI does not cover.
        var folders = new[] { Path.Combine(Root, "src"), Path.Combine(Root, "third_party", "Iciclecreek.Avalonia.Terminal") };
        var files = folders.SelectMany(f => Files(f, "*.csproj").Concat(Files(f, "*.axaml"))).ToArray();
        Assert.NotEmpty(files);
        Assert.DoesNotContain(files, f => Regex.IsMatch(ReadText(f), @"Avalonia\.Themes\.(Fluent|Simple)|<(\w+:)?(Fluent|Simple)Theme\b"));
    }

    private static string Root { get; } = FindRoot();

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TermFold.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("TermFold.slnx was not found above the test output.");
    }

    private static IEnumerable<XElement> Items(string project, string name)
        => XDocument.Parse(ReadText(Path.Combine(Root, "src", project, project + ".csproj"))).Descendants(name);

    private static string Relative(string file) => Path.GetRelativePath(Root, file).Replace('\\', '/');

    private static IEnumerable<string> Files(string folder, string pattern)
        => Directory.EnumerateFiles(folder, pattern, SearchOption.AllDirectories)
            .Where(f => !Relative(f).Split('/').Any(part => part is "bin" or "obj"));

    // The data verification runner is a test program that never ships, so product rules do not apply to it.
    private static IEnumerable<string> SourceFiles()
        => Files(Path.Combine(Root, "src"), "*.cs").Where(f => !Relative(f).StartsWith("src/TermFold.Data/Verification/", StringComparison.Ordinal));

    private static string ReadText(string file)
    {
        var text = File.ReadAllText(file);
        // An unreadable (for example transparently encrypted) file must not pass as one without violations.
        Assert.False(text.Contains('\0'), $"{Relative(file)} is not readable as text.");
        return text;
    }

    /// <summary>The file with whole-line comments blanked, keeping line numbers.</summary>
    private static string ReadCode(string file)
        => string.Join('\n', ReadText(file).Split('\n').Select(line => line.TrimStart().StartsWith("//", StringComparison.Ordinal) ? "" : line));

    /// <summary>Whether a direct argument of the call, not one of a nested call, supplies generated metadata.</summary>
    private static bool HasJsonMetadata(string code, int start)
    {
        var argument = new StringBuilder();
        var depth = 0;
        for (var i = start; i < code.Length; i++)
        {
            var c = code[i];
            if (c is '"' or '\'')
            {
                for (i++; i < code.Length && code[i] != c; i++)
                {
                    if (code[i] == '\\') i++;
                }
                continue;
            }
            if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}' && --depth < 0)
            {
                break;
            }
            else if (depth == 0)
            {
                argument.Append(c);
            }
        }
        return JsonMetadata.IsMatch(argument.ToString());
    }
}
