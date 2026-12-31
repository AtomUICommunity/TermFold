using System.Text.Json;

namespace TermFold.Data;

/// <summary>A portable settings package: no local paths, secrets or session history.</summary>
public sealed class SettingsSyncBundle
{
    /// <summary>Tells this file from a full export, which the other import reads.</summary>
    public string Kind { get; set; } = TransferFiles.SettingsMarker;
    public int SchemaVersion { get; set; } = 1;
    public DateTimeOffset ExportedAt { get; set; } = DateTimeOffset.UtcNow;
    public AppSettings? Settings { get; set; }
    public List<CommandTemplate> GlobalTemplates { get; set; } = new();
    public List<LayoutTemplate> LayoutTemplates { get; set; } = new();
    public Dictionary<string, List<string>> Keybindings { get; set; } = new();
}

/// <summary>Exports and imports portable settings bundles using source-generated JSON metadata.</summary>
public sealed class SettingsSyncService
{
    public const int CurrentSchemaVersion = 1;
    public const long MaxFileBytes = 1024 * 1024;

    private readonly Func<AppSettings> _load;
    private readonly Action<AppSettings> _save;
    private readonly TermFoldStore? _store;

    public SettingsSyncService(TermFoldStore store) : this(store.LoadSettings, store.SaveSettings) => _store = store;

    public SettingsSyncService(Func<AppSettings> load, Action<AppSettings> save)
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _save = save ?? throw new ArgumentNullException(nameof(save));
    }

    private static AppSettings CloneSettings(AppSettings settings) =>
        JsonSerializer.Deserialize(JsonSerializer.Serialize(settings, DataJsonContext.Instance.AppSettings),
            DataJsonContext.Instance.AppSettings) ?? new AppSettings();

    private static List<string> SplitChords(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];
        if (string.Equals(value.Trim(), "none", StringComparison.OrdinalIgnoreCase)) return [];
        return value.Split(" / ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).ToList();
    }

    private static string JoinChords(List<string> chords)
    {
        var list = chords.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct(StringComparer.Ordinal).ToList();
        return list.Count == 0 ? "none" : string.Join(" / ", list);
    }

    /// <summary>Builds a filtered bundle for export: local paths, proxy/env credentials and history are stripped.</summary>
    public static SettingsSyncBundle BuildBundle(AppSettings settings)
    {
        var copy = CloneSettings(settings);
        copy.TerminalBackgroundImage = "";
        copy.GlobalProxy = "";
        copy.GlobalEnvironment = new();
        copy.ErrorExplainCommand = "";
        copy.AiApiKey = "";
        copy.AiApiEndpoint = AddressRedactor.WithoutCredentials(copy.AiApiEndpoint);
        copy.GlobalHotkey = "";
        copy.Worktrees = new();
        copy.SshHosts = new();
        copy.Shortcuts = new(StringComparer.Ordinal);
        copy.CommandTemplates = new();
        copy.LayoutTemplates = new();
        var globalTemplates = settings.CommandTemplates
            .Where(t => string.Equals(t.Scope, "global", StringComparison.OrdinalIgnoreCase))
            .Select(t => new CommandTemplate
            {
                Id = t.Id, Name = t.Name, Command = t.Command, Scope = "global", ScopeId = null,
                AutoExecute = t.AutoExecute, Category = t.Category, Pinned = t.Pinned, ShortcutId = t.ShortcutId
            }).ToList();
        return new SettingsSyncBundle
        {
            SchemaVersion = CurrentSchemaVersion,
            ExportedAt = DateTimeOffset.UtcNow,
            Settings = copy,
            GlobalTemplates = globalTemplates,
            LayoutTemplates = settings.LayoutTemplates.ToList(),
            Keybindings = settings.Shortcuts.ToDictionary(pair => pair.Key, pair => SplitChords(pair.Value), StringComparer.Ordinal)
        };
    }

    /// <summary>Merges a bundle into <paramref name="local"/>, preserving local paths, credentials and history.</summary>
    public static AppSettings MergeBundle(AppSettings local, SettingsSyncBundle bundle, bool overwriteKeybindings)
    {
        if (bundle.SchemaVersion != CurrentSchemaVersion)
            throw new InvalidDataException($"Unsupported settings bundle schema {bundle.SchemaVersion}.");
        if (bundle.Settings is null)
            throw new InvalidDataException("The settings bundle has no settings section.");

        var imported = CloneSettings(bundle.Settings);
        // Machine-local paths and sensitive / machine-specific fields never come from a bundle.
        imported.TerminalBackgroundImage = local.TerminalBackgroundImage;
        imported.GlobalProxy = local.GlobalProxy;
        imported.GlobalEnvironment = new Dictionary<string, string>(local.GlobalEnvironment);
        imported.ErrorExplainCommand = local.ErrorExplainCommand;
        imported.AiApiKey = AiCommandService.KeyForImport(local, imported.AiApiEndpoint);
        imported.GlobalHotkey = local.GlobalHotkey;
        imported.Worktrees = local.Worktrees.ToList();
        imported.SshHosts = local.SshHosts.ToList();

        // Merging adds and updates: a shortcut or template only this computer has is never taken away.
        var shortcuts = new Dictionary<string, string>(local.Shortcuts, StringComparer.Ordinal);
        foreach (var pair in bundle.Keybindings ?? [])
        {
            if (overwriteKeybindings || !shortcuts.ContainsKey(pair.Key))
                shortcuts[pair.Key] = JoinChords(pair.Value ?? []);
        }
        imported.Shortcuts = shortcuts;

        var templates = local.CommandTemplates.ToList();
        foreach (var template in bundle.GlobalTemplates ?? [])
        {
            if (template is null || string.IsNullOrWhiteSpace(template.Name) || template.Command is null) continue;
            var copy = new CommandTemplate
            {
                Id = string.IsNullOrWhiteSpace(template.Id) ? Guid.NewGuid().ToString("N") : template.Id,
                Name = template.Name,
                Command = template.Command,
                Scope = "global",
                ScopeId = null,
                AutoExecute = template.AutoExecute,
                Category = template.Category ?? "",
                Pinned = template.Pinned,
                ShortcutId = template.ShortcutId ?? ""
            };
            var existing = templates.FindIndex(t => string.Equals(t.Id, copy.Id, StringComparison.Ordinal));
            if (existing >= 0) templates[existing] = copy; else templates.Add(copy);
        }
        imported.CommandTemplates = templates;

        var layouts = local.LayoutTemplates.ToList();
        foreach (var layout in bundle.LayoutTemplates ?? [])
        {
            if (layout is null) continue;
            try { LayoutTemplates.Validate(layout); }
            catch (InvalidDataException) { continue; }
            if (string.IsNullOrWhiteSpace(layout.Id)) layout.Id = Guid.NewGuid().ToString("N");
            var existing = layouts.FindIndex(t => string.Equals(t.Id, layout.Id, StringComparison.Ordinal));
            if (existing >= 0) layouts[existing] = layout; else layouts.Add(layout);
        }
        imported.LayoutTemplates = layouts;
        return imported;
    }

    public async Task ExportToFileAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var bundle = BuildBundle(_load());
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temp = fullPath + ".tmp";
        try
        {
            await using (var stream = File.Create(temp))
                await JsonSerializer.SerializeAsync(stream, bundle, DataJsonContext.Instance.SettingsSyncBundle, cancellationToken).ConfigureAwait(false);
            File.Move(temp, fullPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    /// <summary>Reads the file and says what importing it would change, without writing anything.</summary>
    public async Task<ImportPreview> PreviewAsync(string path, bool overwriteKeybindings, CancellationToken cancellationToken = default)
    {
        var local = _load();
        return Compare(local, MergeBundle(local, await ReadAsync(path, cancellationToken).ConfigureAwait(false), overwriteKeybindings));
    }

    public async Task<AppSettings> ImportFromFileAsync(string path, bool overwriteKeybindings, CancellationToken cancellationToken = default)
    {
        var bundle = await ReadAsync(path, cancellationToken).ConfigureAwait(false);
        var merged = MergeBundle(_load(), bundle, overwriteKeybindings);
        if (_store is not null)
        {
            _store.ReplaceSettingsWithBackup(merged);
        }
        else
        {
            _save(merged);
        }
        return merged;
    }

    internal static ImportPreview Compare(AppSettings local, AppSettings merged)
    {
        var added = 0;
        var updated = 0;
        var removed = 0;
        void Count(Dictionary<string, string> before, Dictionary<string, string> after)
        {
            added += after.Keys.Count(key => !before.ContainsKey(key));
            updated += after.Count(pair => before.TryGetValue(pair.Key, out var old) && old != pair.Value);
            removed += before.Keys.Count(key => !after.ContainsKey(key));
        }
        Count(local.Shortcuts, merged.Shortcuts);
        Count(local.CommandTemplates.ToDictionary(t => t.Id, t => JsonSerializer.Serialize(t, DataJsonContext.Instance.CommandTemplate)),
            merged.CommandTemplates.ToDictionary(t => t.Id, t => JsonSerializer.Serialize(t, DataJsonContext.Instance.CommandTemplate)));
        Count(local.LayoutTemplates.ToDictionary(t => t.Id, t => JsonSerializer.Serialize(t, DataJsonContext.Instance.LayoutTemplate)),
            merged.LayoutTemplates.ToDictionary(t => t.Id, t => JsonSerializer.Serialize(t, DataJsonContext.Instance.LayoutTemplate)));
        string[] counted = [nameof(AppSettings.Shortcuts), nameof(AppSettings.CommandTemplates), nameof(AppSettings.LayoutTemplates)];
        var before = JsonSerializer.SerializeToNode(local, DataJsonContext.Instance.AppSettings)!.AsObject();
        var after = JsonSerializer.SerializeToNode(merged, DataJsonContext.Instance.AppSettings)!.AsObject();
        var changes = after.Where(pair => !counted.Contains(pair.Key)
            && !System.Text.Json.Nodes.JsonNode.DeepEquals(pair.Value, before[pair.Key])).Select(pair => pair.Key).ToList();
        return new(added, updated, removed, changes);
    }

    private static async Task<SettingsSyncBundle> ReadAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("Settings bundle not found.", path);
        if (info.Length > MaxFileBytes) throw new InvalidDataException("The settings bundle is larger than 1 MB.");
        await TransferFiles.RequireAsync(path, TransferKind.Settings, cancellationToken).ConfigureAwait(false);
        SettingsSyncBundle? bundle;
        try
        {
            await using var stream = File.OpenRead(path);
            bundle = await JsonSerializer.DeserializeAsync(stream, DataJsonContext.Instance.SettingsSyncBundle, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The settings bundle is not valid JSON.", ex);
        }
        if (bundle is null) throw new InvalidDataException("The settings bundle is empty.");
        if (bundle.SchemaVersion != CurrentSchemaVersion)
            throw new InvalidDataException($"Unsupported settings bundle schema {bundle.SchemaVersion}.");
        if (bundle.Settings is null) throw new InvalidDataException("The settings bundle has no settings section.");
        bundle.GlobalTemplates ??= new();
        bundle.LayoutTemplates ??= new();
        bundle.Keybindings ??= new();
        return bundle;
    }
}
