using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Data.Sqlite;

namespace TermFold.Data;

/// <summary>SQLite-backed configuration. Each operation owns its connection; instances may be shared by UI callers.</summary>
public sealed class TermFoldStore : IProjectStore
{
    private const int SchemaVersion = 1;
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip
    };
    private static JsonTypeInfo<T> TypeInfo<T>() => (JsonTypeInfo<T>)(DataJsonContext.Instance.GetTypeInfo(typeof(T)) ?? throw new NotSupportedException($"No JSON metadata registered for {typeof(T)}."));
    private readonly string _connectionString;
    public string DataDirectory { get; }
    public string DatabasePath { get; }

    public TermFoldStore(string? dataDirectory = null) : this(dataDirectory, null) { }

    public TermFoldStore(string? dataDirectory, string? agentPath)
    {
        DataDirectory = Path.GetFullPath(dataDirectory ?? Path.Combine(
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "Workbench"));
        System.IO.Directory.CreateDirectory(DataDirectory);
        DatabasePath = Path.Combine(DataDirectory, "workbench.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath, Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false, DefaultTimeout = 5
        }.ToString();
        Initialize(agentPath);
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private void Initialize(string? agentPath)
    {
        using var db = Open();
        using (var pragma = db.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode=WAL;";
            pragma.ExecuteScalar();
        }
        using var tx = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(command.ExecuteScalar());
        if (version > SchemaVersion)
            throw new InvalidDataException($"Database schema {version} is newer than supported schema {SchemaVersion}.");
        command.CommandText = "CREATE TABLE IF NOT EXISTS documents (kind TEXT NOT NULL, id TEXT NOT NULL, json TEXT NOT NULL, PRIMARY KEY(kind,id));";
        command.ExecuteNonQuery();
        command.CommandText = $"CREATE INDEX IF NOT EXISTS recent_history ON documents({HistoryOrder}) WHERE kind='command-history'";
        command.ExecuteNonQuery();
        if (version == 0)
        {
            foreach (var tool in CreateDefaultTools(agentPath)) Put(db, tx, "tool", tool.Id, tool);
            Put(db, tx, "settings", "default", new AppSettings());
            Put(db, tx, "layout", "default", new SavedLayout());
            command.CommandText = "PRAGMA user_version=1;";
            command.ExecuteNonQuery();
        }
        SeedResumeTemplates(db, tx);
        SeedDetectedAgentPresets(db, tx, agentPath);
        tx.Commit();
    }

    /// <summary>
    /// Gives the built-in Claude Code and Codex presets their resume command once, also in an existing database.
    /// A preset the user already gave resume arguments keeps them, and clearing them later sticks: a settings flag
    /// records that the seeding ran. This needs no schema change, so an older TermFold can still open the file.
    /// </summary>
    private static void SeedResumeTemplates(SqliteConnection db, SqliteTransaction tx)
    {
        var settings = ReadOne<AppSettings>(db, tx, "settings") ?? new AppSettings();
        if (settings.ResumeTemplatesSeeded) return;
        foreach (var tool in ReadAll<ToolProfile>(db, tx, "tool"))
        {
            if (tool.ResumeArguments.Count > 0 || DefaultResumeArguments(tool.Id) is not { } template) continue;
            tool.ResumeArguments = template;
            Put(db, tx, "tool", tool.Id, tool);
        }
        settings.ResumeTemplatesSeeded = true;
        Put(db, tx, "settings", "default", settings);
    }

    private static void SeedDetectedAgentPresets(SqliteConnection db, SqliteTransaction tx, string? agentPath)
    {
        var existing = ReadAll<ToolProfile>(db, tx, "tool").Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var preset in BuiltInAgentPresets)
        {
            if (existing.Contains(preset.Id) || !AgentIntegration.IsOnPath(preset.Executable, agentPath)) continue;
            using var check = db.CreateCommand();
            check.Transaction = tx;
            check.CommandText = "SELECT 1 FROM documents WHERE kind='dismissed-preset' AND id=$id";
            check.Parameters.AddWithValue("$id", preset.Id);
            if (check.ExecuteScalar() is not null) continue;
            Put(db, tx, "tool", preset.Id, CloneTool(preset));
        }
    }

    /// <summary>The placeholder TermFold replaces with the agent's own session id when it resumes a terminal.</summary>
    /// <remarks>Same text as TermFold.Protocol.AgentResume.Placeholder, which the host fills in.</remarks>
    public const string AgentSessionPlaceholder = "${agentSessionId}";

    /// <summary>
    /// Resume arguments of the built-in agent presets. They name the agent's own session, which the agent's hook
    /// reports (termfold integration install claude|codex); without it a restart starts a new conversation
    /// rather than guess one, as "--continue" would in a folder with two of them.
    /// </summary>
    public static List<string>? DefaultResumeArguments(string toolId) => toolId switch
    {
        "claude" => ["--resume", AgentSessionPlaceholder],
        "codex" => ["resume", AgentSessionPlaceholder],
        "gemini" => ["--resume", AgentSessionPlaceholder],
        _ => null
    };

    public static IReadOnlyList<ToolProfile> CreateDefaultTools(string? pathOverride = null)
    {
        var tools = new List<ToolProfile>
        {
            OperatingSystem.IsWindows()
                ? new() { Id = "powershell", Name = "PowerShell", Executable = "pwsh", Color = "#5391FE", Arguments = new() { "-NoLogo" } }
                : new() { Id = "bash", Name = "Bash", Executable = "bash", Color = "#5391FE" },
            OperatingSystem.IsWindows()
                ? new() { Id = "cmd", Name = "CMD", Executable = "cmd", Color = "#B7BEC8" }
                : new() { Id = "sh", Name = "Shell", Executable = "sh", Color = "#B7BEC8" },
            new() { Id = "claude", Name = "Claude Code", Executable = "claude", Color = "#D69576", ResumeArguments = DefaultResumeArguments("claude")! },
            new() { Id = "codex", Name = "Codex", Executable = "codex", Color = "#74C6A4", ResumeArguments = DefaultResumeArguments("codex")! },
            new() { Id = "custom", Name = "Custom", Executable = "", Color = "#AC8BE8" }
        };
        foreach (var preset in BuiltInAgentPresets)
        {
            if (AgentIntegration.IsOnPath(preset.Executable, pathOverride))
                tools.Insert(tools.Count - 1, CloneTool(preset));
        }
        return tools;
    }

    /// <summary>Additional coding-agent presets activated when their executable is found on PATH.</summary>
    public static IReadOnlyList<ToolProfile> BuiltInAgentPresets { get; } = new List<ToolProfile>
    {
        new() { Id = "gemini", Name = "Gemini CLI", Executable = "gemini", Color = "#4E8CFF", ResumeArguments = DefaultResumeArguments("gemini")! },
        new() { Id = "opencode", Name = "OpenCode", Executable = "opencode", Color = "#F5A623" },
        new() { Id = "aider", Name = "Aider", Executable = "aider", Color = "#7ED321" },
        new() { Id = "copilot", Name = "Copilot CLI", Executable = "copilot", Color = "#A78BFA" }
    };

    private static ToolProfile CloneTool(ToolProfile tool) => new()
    {
        Id = tool.Id, Name = tool.Name, Executable = tool.Executable, Arguments = tool.Arguments.ToList(),
        ResumeArguments = tool.ResumeArguments.ToList(), Environment = new Dictionary<string, string>(tool.Environment),
        Color = tool.Color, RegionCheckEnabled = tool.RegionCheckEnabled,
        AllowedRegions = tool.AllowedRegions?.ToList()
    };

    public IReadOnlyList<ProjectProfile> LoadProjects() => Load<ProjectProfile>("project").OrderByDescending(p => p.IsFavorite).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    public void SaveProject(ProjectProfile project) { Validate(project); Save("project", project.Id, project); }
    public void DeleteProject(string id)
    {
        RequireId(id);
        using var db = Open();
        using var tx = db.BeginTransaction();
        Remove(db, tx, "project", id);
        foreach (var plan in ReadAll<ProjectLaunchPlan>(db, tx, "plan").Where(p => p.ProjectId == id)) Remove(db, tx, "plan", plan.Id);
        var removedSessions = ReadAll<SessionMetadata>(db, tx, "session").Where(s => s.ProjectId == id).Select(s => s.Id).ToHashSet();
        foreach (var sessionId in removedSessions) Remove(db, tx, "session", sessionId);
        var layout = ReadOne<SavedLayout>(db, tx, "layout") ?? new();
        WorkspaceLayout.Migrate(layout);
        WorkspaceLayout.RemoveProject(layout, id);
        if (layout.SelectedSessionId is not null && removedSessions.Contains(layout.SelectedSessionId)) layout.SelectedSessionId = null;
        if (layout.SecondarySessionId is not null && removedSessions.Contains(layout.SecondarySessionId)) layout.SecondarySessionId = null;
        if (layout.Panes is not null)
            layout.Panes = PaneLayout.Normalize(layout.Panes, ReadAll<SessionMetadata>(db, tx, "session").Select(s => s.Id).ToHashSet(StringComparer.Ordinal));
        Put(db, tx, "layout", "default", layout);
        tx.Commit();
    }
    public IReadOnlyList<ToolProfile> LoadTools() => Load<ToolProfile>("tool");
    public void SaveTool(ToolProfile tool) { Validate(tool); Save("tool", tool.Id, tool); }
    public void DeleteTool(string id)
    {
        RequireId(id);
        using var db = Open();
        using var tx = db.BeginTransaction();
        Remove(db, tx, "tool", id);
        if (BuiltInAgentPresets.FirstOrDefault(p => p.Id == id) is { } preset)
            Put(db, tx, "dismissed-preset", id, preset);
        tx.Commit();
    }
    public AppSettings LoadSettings() => Load<AppSettings>("settings").SingleOrDefault() ?? new();
    public void SaveSettings(AppSettings settings) { Validate(settings); Save("settings", "default", settings); }

    /// <summary>
    /// Stores only what changed between <paramref name="before"/> and <paramref name="edited"/> and returns the
    /// settings as they are now, with everything other windows saved in the meantime.
    /// </summary>
    public AppSettings SaveSettingsChanges(AppSettings before, AppSettings edited)
    {
        Validate(edited);
        using var db = Open();
        using var tx = db.BeginTransaction();
        var merged = SettingsMerge.Apply(before, edited, ReadOne<AppSettings>(db, tx, "settings") ?? new());
        Validate(merged);
        Put(db, tx, "settings", "default", merged);
        tx.Commit();
        return merged;
    }

    /// <summary>Replaces the settings and keeps the previous ones for <see cref="RestoreImportBackup"/>.</summary>
    internal void ReplaceSettingsWithBackup(AppSettings settings)
    {
        Validate(settings);
        using var db = Open();
        using var tx = db.BeginTransaction();
        BeginBackup(db, tx);
        Backup(db, tx, "settings", "default");
        Put(db, tx, "settings", "default", settings);
        tx.Commit();
    }

    /// <summary>Puts back every document the last import wrote, and removes the ones it added.</summary>
    public bool RestoreImportBackup()
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='import_backup';";
        if (Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 0)
        {
            return false;
        }
        command.CommandText = """
            DELETE FROM documents WHERE EXISTS (SELECT 1 FROM import_backup b WHERE b.kind=documents.kind AND b.id=documents.id AND b.json IS NULL);
            UPDATE documents SET json=(SELECT b.json FROM import_backup b WHERE b.kind=documents.kind AND b.id=documents.id)
                WHERE EXISTS (SELECT 1 FROM import_backup b WHERE b.kind=documents.kind AND b.id=documents.id);
            INSERT INTO documents(kind,id,json) SELECT kind,id,json FROM import_backup b WHERE json IS NOT NULL
                AND NOT EXISTS (SELECT 1 FROM documents d WHERE d.kind=b.kind AND d.id=b.id);
            DROP TABLE import_backup;
            """;
        command.ExecuteNonQuery();
        tx.Commit();
        return true;
    }

    private static void BeginBackup(SqliteConnection db, SqliteTransaction tx)
    {
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "DROP TABLE IF EXISTS import_backup; CREATE TABLE import_backup(kind TEXT NOT NULL, id TEXT NOT NULL, json TEXT);";
        command.ExecuteNonQuery();
    }

    private static void Backup(SqliteConnection db, SqliteTransaction tx, string kind, string id)
    {
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "INSERT INTO import_backup(kind,id,json) VALUES($kind,$id,(SELECT json FROM documents WHERE kind=$kind AND id=$id));";
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>Reads a full export and counts what a merge import would add or overwrite, without writing.</summary>
    public async Task<ImportPreview> PreviewImportAsync(string path, CancellationToken cancellationToken = default)
    {
        var incoming = await ReadSnapshotAsync(path, cancellationToken).ConfigureAwait(false);
        var local = LoadSnapshot();
        var added = 0;
        var updated = 0;
        void Count<TItem>(IEnumerable<TItem> now, IEnumerable<TItem> next, Func<TItem, string> id)
        {
            var known = now.ToDictionary(id, item => JsonSerializer.Serialize(item, TypeInfo<TItem>()), StringComparer.Ordinal);
            foreach (var item in next)
            {
                if (!known.TryGetValue(id(item), out var old))
                {
                    added++;
                }
                else if (old != JsonSerializer.Serialize(item, TypeInfo<TItem>()))
                {
                    updated++;
                }
            }
        }
        Count(local.Projects, incoming.Projects, p => p.Id);
        Count(local.Tools, incoming.Tools, t => t.Id);
        Count(local.LaunchPlans, incoming.LaunchPlans, p => p.Id);
        Count(local.Sessions, incoming.Sessions, s => s.Id);
        return new(added, updated, 0, []);
    }

    private static async Task<TermFoldSnapshot> ReadSnapshotAsync(string path, CancellationToken cancellationToken)
    {
        await TransferFiles.RequireAsync(path, TransferKind.Full, cancellationToken).ConfigureAwait(false);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
        var snapshot = await JsonSerializer.DeserializeAsync(stream, TypeInfo<TermFoldSnapshot>(), cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("Snapshot is empty.");
        ValidateSnapshot(snapshot);
        return snapshot;
    }
    public SavedLayout LoadLayout() { var layout = Load<SavedLayout>("layout").SingleOrDefault() ?? new(); WorkspaceLayout.Migrate(layout); return layout; }
    public void SaveLayout(SavedLayout layout) { Validate(layout); Save("layout", "default", layout); }
    public IReadOnlyList<ProjectLaunchPlan> LoadLaunchPlans(string? projectId = null) => Load<ProjectLaunchPlan>("plan").Where(p => projectId is null || p.ProjectId == projectId).ToList();
    public void SaveLaunchPlan(ProjectLaunchPlan plan) { Validate(plan); Save("plan", plan.Id, plan); }
    public void DeleteLaunchPlan(string id) => Delete("plan", id);
    // Retain the document format so earlier builds can still read and update history.
    private const string HistoryOrder = "julianday(json_extract(json,'$.LastUsedAt')) DESC, json_extract(json,'$.Count') DESC, id";
    private const int HistoryCapacity = 10000;

    public CommandHistoryEntry? AddCommandHistory(string command, string? projectId = null, string? directory = null, DateTimeOffset? at = null)
    {
        var text = (command ?? "").Trim();
        if (text.Length is 0 or > 4000 || text.Contains('\0') || CommandTemplateEngine.IsSensitiveCommand(text)) return null;
        var id = CommandTemplateEngine.HistoryId(text);
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var query = db.CreateCommand();
        query.Transaction = tx;
        query.CommandText = "SELECT json FROM documents WHERE kind='command-history' AND id=$id";
        query.Parameters.AddWithValue("$id", id);
        var existing = query.ExecuteScalar() is string json
            ? JsonSerializer.Deserialize(json, TypeInfo<CommandHistoryEntry>()) : null;
        var now = at ?? DateTimeOffset.UtcNow;
        var entry = existing is null
            ? new CommandHistoryEntry { Id = id, Command = text, ProjectId = projectId ?? "", Directory = directory ?? "", LastUsedAt = now, Count = 1 }
            : new CommandHistoryEntry
            {
                Id = id, Command = text, ProjectId = projectId ?? existing.ProjectId,
                Directory = directory ?? existing.Directory, LastUsedAt = now, Count = existing.Count + 1
            };
        Put(db, tx, "command-history", id, entry);
        if (existing is null)
        {
            query.CommandText = $"""
                DELETE FROM documents WHERE kind='command-history' AND id IN (
                    SELECT id FROM documents WHERE kind='command-history'
                    ORDER BY {HistoryOrder} LIMIT 1 OFFSET {HistoryCapacity})
                """;
            query.ExecuteNonQuery();
        }
        tx.Commit();
        return entry;
    }

    public IReadOnlyList<CommandHistoryEntry> LoadCommandHistory(int limit = 200)
    {
        if (limit <= 0) return [];
        using var db = Open();
        using var query = db.CreateCommand();
        query.CommandText = $"SELECT json FROM documents WHERE kind='command-history' ORDER BY {HistoryOrder} LIMIT $limit";
        query.Parameters.AddWithValue("$limit", limit);
        using var reader = query.ExecuteReader();
        var result = new List<CommandHistoryEntry>();
        while (reader.Read())
            result.Add(JsonSerializer.Deserialize(reader.GetString(0), TypeInfo<CommandHistoryEntry>())
                ?? throw new InvalidDataException("Null command history entry."));
        return result;
    }

    public void ClearCommandHistory()
    {
        using var db = Open();
        using var query = db.CreateCommand();
        query.CommandText = "DELETE FROM documents WHERE kind='command-history'";
        query.ExecuteNonQuery();
    }

    public IReadOnlyList<SessionMetadata> LoadSessions(string? projectId = null, int limit = 100)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        return Load<SessionMetadata>("session").Where(s => projectId is null || s.ProjectId == projectId)
            .OrderByDescending(s => s.IsPinned).ThenByDescending(s => s.LastUsedAt).Take(limit).ToList();
    }
    public void SaveSession(SessionMetadata session) { Validate(session); Save("session", session.Id, session); }
    public void DeleteSession(string id)
    {
        RequireId(id);
        using var db = Open();
        using var tx = db.BeginTransaction();
        Remove(db, tx, "session", id);
        var layout = ReadOne<SavedLayout>(db, tx, "layout") ?? new();
        WorkspaceLayout.Migrate(layout);
        WorkspaceLayout.RemoveSession(layout, id);
        if (layout.SelectedSessionId == id) layout.SelectedSessionId = null;
        if (layout.SecondarySessionId == id) layout.SecondarySessionId = null;
        if (layout.Panes is not null)
            layout.Panes = PaneLayout.Normalize(layout.Panes, ReadAll<SessionMetadata>(db, tx, "session").Select(s => s.Id).ToHashSet(StringComparer.Ordinal));
        Put(db, tx, "layout", "default", layout);
        tx.Commit();
    }

    public TermFoldSnapshot LoadSnapshot()
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        var snapshot = new TermFoldSnapshot
        {
            Projects = ReadAll<ProjectProfile>(db, tx, "project"), Tools = ReadAll<ToolProfile>(db, tx, "tool"),
            Settings = ReadOne<AppSettings>(db, tx, "settings") ?? new(), Layout = ReadOne<SavedLayout>(db, tx, "layout") ?? new(),
            LaunchPlans = ReadAll<ProjectLaunchPlan>(db, tx, "plan"), Sessions = ReadAll<SessionMetadata>(db, tx, "session")
        };
        tx.Commit();
        return snapshot;
    }

    public async Task ExportAsync(string path, CancellationToken cancellationToken = default)
    {
        var snapshot = LoadSnapshot();
        // The exported file is plain JSON that people move around and share; the key never leaves this machine.
        snapshot.Settings.AiApiKey = "";
        snapshot.Settings.AiApiEndpoint = AddressRedactor.WithoutCredentials(snapshot.Settings.AiApiEndpoint);
        snapshot.Settings.GlobalProxy = AddressRedactor.WithoutCredentials(snapshot.Settings.GlobalProxy);
        var fullPath = Path.GetFullPath(path);
        if (StringComparer.OrdinalIgnoreCase.Equals(fullPath, DatabasePath) ||
            StringComparer.OrdinalIgnoreCase.Equals(fullPath, DatabasePath + "-wal") ||
            StringComparer.OrdinalIgnoreCase.Equals(fullPath, DatabasePath + "-shm"))
            throw new ArgumentException("Export path must differ from the database files.", nameof(path));
        var temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
                await JsonSerializer.SerializeAsync(stream, snapshot, TypeInfo<TermFoldSnapshot>(), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, fullPath, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public async Task<ImportResult> ImportAsync(string path, bool replace = false, CancellationToken cancellationToken = default)
    {
        var snapshot = await ReadSnapshotAsync(path, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        using var db = Open();
        using var tx = db.BeginTransaction();
        BeginBackup(db, tx);
        foreach (var (kind, id) in snapshot.Projects.Select(p => ("project", p.Id)).Concat(snapshot.Tools.Select(t => ("tool", t.Id)))
            .Concat(snapshot.LaunchPlans.Select(p => ("plan", p.Id))).Concat(snapshot.Sessions.Select(x => ("session", x.Id))))
        {
            Backup(db, tx, kind, id);
        }
        if (replace)
        {
            snapshot.Settings.AiApiKey = AiCommandService.KeyForImport(
                ReadOne<AppSettings>(db, tx, "settings"), snapshot.Settings.AiApiEndpoint);
            using var clear = db.CreateCommand();
            clear.Transaction = tx;
            clear.CommandText = "DELETE FROM documents;";
            clear.ExecuteNonQuery();
        }
        foreach (var project in snapshot.Projects) { cancellationToken.ThrowIfCancellationRequested(); Put(db, tx, "project", project.Id, project); }
        foreach (var tool in snapshot.Tools) { cancellationToken.ThrowIfCancellationRequested(); Put(db, tx, "tool", tool.Id, tool); }
        foreach (var plan in snapshot.LaunchPlans) { cancellationToken.ThrowIfCancellationRequested(); Put(db, tx, "plan", plan.Id, plan); }
        foreach (var session in snapshot.Sessions) { cancellationToken.ThrowIfCancellationRequested(); Put(db, tx, "session", session.Id, session); }
        // A merge import must not silently replace global settings or the current workspace layout.
        if (replace)
        {
            Put(db, tx, "settings", "default", snapshot.Settings);
            Put(db, tx, "layout", "default", snapshot.Layout);
        }
        cancellationToken.ThrowIfCancellationRequested();
        tx.Commit();
        return new(snapshot.Projects.Count, snapshot.Tools.Count, snapshot.LaunchPlans.Count, snapshot.Sessions.Count, replace);
    }

    private List<T> Load<T>(string kind)
    {
        using var db = Open();
        return ReadAll<T>(db, null, kind);
    }
    private void Save<T>(string kind, string id, T value)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        if (kind == "tool") Remove(db, tx, "dismissed-preset", id);
        Put(db, tx, kind, id, value);
        tx.Commit();
    }
    private void Delete(string kind, string id)
    {
        RequireId(id);
        using var db = Open();
        using var tx = db.BeginTransaction();
        Remove(db, tx, kind, id);
        tx.Commit();
    }
    private static List<T> ReadAll<T>(SqliteConnection db, SqliteTransaction? tx, string kind)
    {
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT json FROM documents WHERE kind=$kind ORDER BY rowid;";
        command.Parameters.AddWithValue("$kind", kind);
        using var reader = command.ExecuteReader();
        var result = new List<T>();
        while (reader.Read()) result.Add(JsonSerializer.Deserialize(reader.GetString(0), TypeInfo<T>()) ?? throw new InvalidDataException("Null database document."));
        return result;
    }
    private static T? ReadOne<T>(SqliteConnection db, SqliteTransaction tx, string kind) => ReadAll<T>(db, tx, kind).SingleOrDefault();
    private static void Put<T>(SqliteConnection db, SqliteTransaction tx, string kind, string id, T value)
    {
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "INSERT INTO documents(kind,id,json) VALUES($kind,$id,$json) ON CONFLICT(kind,id) DO UPDATE SET json=excluded.json;";
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(value, TypeInfo<T>()));
        command.ExecuteNonQuery();
    }
    private static void Remove(SqliteConnection db, SqliteTransaction tx, string kind, string id)
    {
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "DELETE FROM documents WHERE kind=$kind AND id=$id;";
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }
    private static void RequireId(string id) => ArgumentException.ThrowIfNullOrWhiteSpace(id);
    private static void ValidateEnvironment(Dictionary<string, string>? environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        foreach (var (key, value) in environment)
            if (string.IsNullOrWhiteSpace(key) || key.Contains('=') || key.Contains('\0') || value is null || value.Contains('\0'))
                throw new ArgumentException("Environment entries require a valid name and non-null value.");
    }
    private static void Validate(ProjectProfile value)
    {
        ArgumentNullException.ThrowIfNull(value); RequireId(value.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(value.Name); ArgumentException.ThrowIfNullOrWhiteSpace(value.Directory);
        ValidateEnvironment(value.Environment);
    }
    private static void Validate(ToolProfile value)
    {
        ArgumentNullException.ThrowIfNull(value); RequireId(value.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(value.Name); ArgumentNullException.ThrowIfNull(value.Executable);
        ArgumentNullException.ThrowIfNull(value.Color); ValidateArguments(value.Arguments); ValidateArguments(value.ResumeArguments); ValidateEnvironment(value.Environment);
        if (value.AllowedRegions is not null)
        {
            value.AllowedRegions = value.AllowedRegions
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Select(r => r.Trim().ToUpperInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
    private static void ValidateArguments(List<string>? arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Any(a => a is null || a.Contains('\0'))) throw new ArgumentException("Arguments must be non-null and contain no NUL.");
    }
    private static void Validate(AppSettings value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (string.IsNullOrWhiteSpace(value.DefaultShell) || value.DefaultShell.Length > 128 || value.DefaultShell.Contains('\0'))
            throw new ArgumentException("DefaultShell must be non-empty and at most 128 characters.");
        if (value.CloseOnExit is not ("graceful" or "always" or "never")) throw new ArgumentException("CloseOnExit must be graceful, always or never.");
        if (value.RestoreOnHostRestart is not ("ask" or "auto" or "never")) throw new ArgumentException("RestoreOnHostRestart must be ask, auto or never.");
        if (value.Theme is not ("dark" or "light")) throw new ArgumentException("Theme must be dark or light.");
        if (string.IsNullOrEmpty(value.Language)) value.Language = "system";
        if (value.Language is not ("system" or "zh-CN" or "zh-TW" or "en-US")) throw new ArgumentException("Language must be system, zh-CN, zh-TW or en-US.");
        if (!double.IsFinite(value.FontSize) || value.FontSize <= 0) throw new ArgumentException("FontSize must be positive and finite.");
        if (!double.IsFinite(value.TerminalBackgroundOpacity) || value.TerminalBackgroundOpacity is < 0 or > 100) throw new ArgumentException("TerminalBackgroundOpacity must be between 0 and 100.");
        if (!double.IsFinite(value.TerminalBackgroundImageOpacity) || value.TerminalBackgroundImageOpacity is < 0 or > 100) throw new ArgumentException("TerminalBackgroundImageOpacity must be between 0 and 100.");
        if (!double.IsFinite(value.SidebarWidth) || value.SidebarWidth is < 160 or > 480) throw new ArgumentException("SidebarWidth must be between 160 and 480.");
        if (value.BackdropMaterial is not ("acrylic" or "mica" or "blur" or "transparent" or "off")) throw new ArgumentException("BackdropMaterial must be acrylic, mica, blur, transparent or off.");
        if (value.TerminalBackground is null || (value.TerminalBackground != "theme" && !System.Text.RegularExpressions.Regex.IsMatch(value.TerminalBackground, @"^#[0-9A-Fa-f]{6}$"))) throw new ArgumentException("TerminalBackground must be theme or #RRGGBB.");
        ArgumentException.ThrowIfNullOrWhiteSpace(value.FontFamily); ArgumentNullException.ThrowIfNull(value.GlobalProxy);
        value.CommandTemplates ??= new();
        value.LayoutTemplates ??= new();
        ValidateEnvironment(value.GlobalEnvironment);
        ValidateShortcuts(value.Shortcuts);
    }
    private static void ValidateShortcuts(Dictionary<string, string>? shortcuts)
    {
        ArgumentNullException.ThrowIfNull(shortcuts);
        foreach (var (id, gesture) in shortcuts)
        {
            if (string.IsNullOrWhiteSpace(id) || id.Length > 64 || id.Contains('\0'))
                throw new ArgumentException("Shortcut command ids must be non-empty and at most 64 characters.");
            if (string.IsNullOrWhiteSpace(gesture) || gesture.Length > 64 || gesture.Contains('\0') || gesture.Contains('\n'))
                throw new ArgumentException("Shortcut gestures must be non-empty and at most 64 characters.");
        }
    }
    private static void Validate(SavedLayout value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.SplitOrientation is not ("vertical" or "horizontal")) throw new ArgumentException("SplitOrientation must be vertical or horizontal.");
        ValidatePaneTree(value.Panes);
        ArgumentNullException.ThrowIfNull(value.WorkspaceTabs);
        ArgumentNullException.ThrowIfNull(value.Workspaces);
        ArgumentNullException.ThrowIfNull(value.ActiveWorkspaceIds);
        ArgumentNullException.ThrowIfNull(value.SessionColors);
        foreach (var (sessionId, color) in value.SessionColors)
        {
            RequireId(sessionId);
            if (color.Length != 0 && !System.Text.RegularExpressions.Regex.IsMatch(color, @"^#[0-9A-Fa-f]{6}$"))
                throw new ArgumentException("Session colours must be empty or #RRGGBB.");
        }
        var workspaceIds = new HashSet<string>(StringComparer.Ordinal);
        var ownedSessions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var workspace in value.WorkspaceTabs)
        {
            RequireId(workspace.Id); RequireId(workspace.ProjectId);
            if (!workspaceIds.Add(workspace.Id)) throw new ArgumentException("Duplicate workspace ID.");
            if (workspace.SplitOrientation is not ("vertical" or "horizontal")) throw new ArgumentException("Invalid workspace orientation.");
            ValidatePaneTree(workspace.Panes);
            foreach (var session in PaneLayout.SessionIds(workspace.Panes))
                if (!ownedSessions.Add(session)) throw new ArgumentException("A session may belong to only one workspace.");
        }
        foreach (var state in value.Workspaces.Values) ValidatePaneTree(state.Panes);
    }
    private static void ValidatePaneTree(PaneNode? root)
    {
        if (root is null) return;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<PaneNode>(ReferenceEqualityComparer.Instance);
        void Visit(PaneNode? node, int depth)
        {
            if (node is null) throw new ArgumentException("Pane branches must have two children.");
            if (depth > 16) throw new ArgumentException("Pane tree depth cannot exceed 16.");
            if (!visited.Add(node)) throw new ArgumentException("Pane tree cannot contain cycles or shared nodes.");
            var leaf = !string.IsNullOrWhiteSpace(node.SessionId) && node.First is null && node.Second is null;
            if (leaf)
            {
                if (!ids.Add(node.SessionId!)) throw new ArgumentException("Pane tree contains duplicate session IDs.");
                return;
            }
            if (node.SessionId is not null || node.First is null || node.Second is null)
                throw new ArgumentException("Pane nodes must be leaves or binary branches.");
            if (node.Orientation is not ("vertical" or "horizontal"))
                throw new ArgumentException("Pane orientation must be vertical or horizontal.");
            if (!double.IsFinite(node.Ratio) || node.Ratio < 0.1 || node.Ratio > 0.9)
                throw new ArgumentException("Pane ratio must be between 0.1 and 0.9.");
            Visit(node.First, depth + 1);
            Visit(node.Second, depth + 1);
        }
        Visit(root, 0);
    }
    private static void Validate(ProjectLaunchPlan value)
    {
        ArgumentNullException.ThrowIfNull(value); RequireId(value.Id); RequireId(value.ProjectId); RequireId(value.ToolId);
        ArgumentException.ThrowIfNullOrWhiteSpace(value.Name); ValidateEnvironment(value.Environment);
        if (value.Arguments is not null) ValidateArguments(value.Arguments);
    }
    private static void Validate(SessionMetadata value)
    {
        ArgumentNullException.ThrowIfNull(value); RequireId(value.Id); RequireId(value.ProjectId); RequireId(value.ToolId);
        ArgumentNullException.ThrowIfNull(value.Title); ArgumentNullException.ThrowIfNull(value.WorkingDirectory);
    }
    private static void ValidateSnapshot(TermFoldSnapshot snapshot)
    {
        if (snapshot.SchemaVersion != SchemaVersion) throw new InvalidDataException($"Unsupported snapshot schema {snapshot.SchemaVersion}.");
        ArgumentNullException.ThrowIfNull(snapshot.Projects); ArgumentNullException.ThrowIfNull(snapshot.Tools);
        ArgumentNullException.ThrowIfNull(snapshot.LaunchPlans); ArgumentNullException.ThrowIfNull(snapshot.Sessions);
        foreach (var value in snapshot.Projects) Validate(value);
        foreach (var value in snapshot.Tools) Validate(value);
        foreach (var value in snapshot.LaunchPlans) Validate(value);
        foreach (var value in snapshot.Sessions) Validate(value);
        Validate(snapshot.Settings); Validate(snapshot.Layout);
        Unique(snapshot.Projects.Select(p => p.Id)); Unique(snapshot.Tools.Select(p => p.Id));
        Unique(snapshot.LaunchPlans.Select(p => p.Id)); Unique(snapshot.Sessions.Select(p => p.Id));
    }
    private static void Unique(IEnumerable<string> ids)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (ids.Any(id => !seen.Add(id))) throw new InvalidDataException("Duplicate ID in snapshot collection.");
    }
}
