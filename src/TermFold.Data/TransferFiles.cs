using System.Text.Json;

namespace TermFold.Data;

public enum TransferKind { Unknown, Settings, Full }

/// <summary>The chosen file belongs to the other import; nothing was read from it.</summary>
public sealed class TransferKindException(TransferKind actual) : InvalidOperationException($"The file is not of the expected kind ({actual}).")
{
    public TransferKind Actual { get; } = actual;
}

/// <summary>What an import would do, counted before anything is written.</summary>
/// <param name="Changes">Settings that get another value, by name.</param>
public sealed record ImportPreview(int Added, int Updated, int Removed, IReadOnlyList<string> Changes);

public static class TransferFiles
{
    public const string SettingsMarker = "termfold-settings";
    public const string FullMarker = "termfold-full";

    public static async Task RequireAsync(string path, TransferKind expected, CancellationToken cancellationToken = default)
    {
        TransferKind actual;
        try
        {
            await using var stream = File.OpenRead(path);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            actual = KindOf(document.RootElement);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The file is not valid JSON.", ex);
        }
        if (actual != expected && actual != TransferKind.Unknown)
        {
            throw new TransferKindException(actual);
        }
    }

    internal static TransferKind KindOf(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return TransferKind.Unknown;
        }
        var names = root.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.OrdinalIgnoreCase);
        if (names.TryGetValue("Kind", out var kind) && kind.ValueKind == JsonValueKind.String)
        {
            return kind.GetString() switch { SettingsMarker => TransferKind.Settings, FullMarker => TransferKind.Full, _ => TransferKind.Unknown };
        }
        // Files written before the marker existed are told apart by what only one of them has.
        return names.ContainsKey("Projects") || names.ContainsKey("LaunchPlans") ? TransferKind.Full
            : names.ContainsKey("Keybindings") || names.ContainsKey("GlobalTemplates") ? TransferKind.Settings : TransferKind.Unknown;
    }

    /// <summary>
    /// The free text an exported file would carry and TermFold cannot judge: commands, arguments, addresses and
    /// environment values. The user looks through it before the file is written.
    /// </summary>
    public static IReadOnlyList<string> Review(SettingsSyncBundle bundle) =>
        Lines(bundle.Settings, bundle.GlobalTemplates, bundle.LayoutTemplates);

    public static IReadOnlyList<string> Review(TermFoldSnapshot snapshot)
    {
        var lines = new List<string>(Lines(snapshot.Settings, snapshot.Settings.CommandTemplates, snapshot.Settings.LayoutTemplates));
        foreach (var project in snapshot.Projects)
        {
            lines.AddRange(project.Environment.Select(pair => $"{project.Name}: {pair.Key}={pair.Value}"));
        }
        foreach (var tool in snapshot.Tools)
        {
            Add(lines, tool.Name, string.Join(' ', tool.Arguments));
            lines.AddRange(tool.Environment.Select(pair => $"{tool.Name}: {pair.Key}={pair.Value}"));
        }
        foreach (var plan in snapshot.LaunchPlans)
        {
            Add(lines, plan.Name, string.Join(' ', plan.Arguments ?? []));
        }
        return lines.Distinct(StringComparer.Ordinal).ToList();
    }

    private static IReadOnlyList<string> Lines(AppSettings? settings, IEnumerable<CommandTemplate> commands, IEnumerable<LayoutTemplate> layouts)
    {
        var lines = new List<string>();
        if (settings is not null)
        {
            Add(lines, nameof(settings.AiApiEndpoint), settings.AiApiEndpoint);
            Add(lines, nameof(settings.ErrorExplainCommand), settings.ErrorExplainCommand);
            Add(lines, nameof(settings.GlobalProxy), settings.GlobalProxy);
            lines.AddRange(settings.GlobalEnvironment.Select(pair => $"{pair.Key}={pair.Value}"));
        }
        foreach (var command in commands)
        {
            Add(lines, command.Name, command.Command);
        }
        foreach (var layout in layouts)
        {
            foreach (var pane in LayoutTemplates.Panes(layout.Tree))
            {
                Add(lines, layout.Name, string.Join(' ', new[] { pane.Executable ?? pane.ToolId ?? "" }.Concat(pane.Arguments)));
            }
        }
        return lines.Distinct(StringComparer.Ordinal).ToList();
    }

    private static void Add(List<string> lines, string name, string? text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            lines.Add($"{name}: {text}");
        }
    }
}
