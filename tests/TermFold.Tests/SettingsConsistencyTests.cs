using TermFold.Data;
using Xunit;

namespace TermFold.Tests;

public sealed class SettingsConsistencyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "termfold-settings-" + Guid.NewGuid().ToString("N"));
    private TermFoldStore Store(string name) => new(Path.Combine(_root, name));

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    [Fact]
    public void B04_two_windows_keep_each_others_changes_and_a_cleared_key_stays_cleared()
    {
        var store = Store("b04");
        store.SaveSettings(new() { AiApiKey = "fake", CommandTemplates = [new() { Id = "old", Name = "old", Command = "ls" }] });
        var a = store.LoadSettings();
        var b = store.LoadSettings();
        var a2 = SettingsMerge.Clone(a);
        a2.AiApiKey = "";
        a2.CommandTemplates.Add(new() { Id = "a", Name = "a", Command = "a" });
        store.SaveSettingsChanges(a, a2);
        var b2 = SettingsMerge.Clone(b);
        b2.SidebarCollapsed = true;
        b2.Shortcuts["terminal.new"] = "Ctrl+Alt+T";
        b2.CommandTemplates.Add(new() { Id = "b", Name = "b", Command = "b" });
        b2.CommandTemplates.RemoveAll(t => t.Id == "old");
        var now = store.SaveSettingsChanges(b, b2);
        Assert.Equal("", now.AiApiKey);
        Assert.True(now.SidebarCollapsed);
        Assert.Equal("Ctrl+Alt+T", now.Shortcuts["terminal.new"]);
        Assert.Equal(["a", "b"], now.CommandTemplates.Select(t => t.Id));
        Assert.True(SettingsMerge.Same(now, store.LoadSettings()));
        // Undo is the same merge the other way round.
        Assert.False(store.SaveSettingsChanges(b2, b).SidebarCollapsed);
    }

    [Fact]
    public async Task A03_a_file_of_the_other_kind_writes_nothing()
    {
        var source = Store("source");
        source.SaveSettings(new() { FontSize = 17 });
        var bundle = Path.Combine(_root, "bundle.json");
        var full = Path.Combine(_root, "full.json");
        await new SettingsSyncService(source).ExportToFileAsync(bundle);
        await source.ExportAsync(full);
        foreach (var file in new[] { bundle, full })
        {
            // Files from versions without the marker are told apart as well.
            File.WriteAllText(file + ".old", File.ReadAllText(file).Replace("\"Kind\"", "\"Was\""));
        }
        var target = Store("target");
        target.SaveSettings(new() { Shortcuts = { ["terminal.new"] = "Ctrl+F1" } });
        var before = target.LoadSettings();
        foreach (var suffix in new[] { "", ".old" })
        {
            Assert.Equal(TransferKind.Full, (await Assert.ThrowsAsync<TransferKindException>(() =>
                new SettingsSyncService(target).ImportFromFileAsync(full + suffix, true))).Actual);
            Assert.Equal(TransferKind.Settings, (await Assert.ThrowsAsync<TransferKindException>(() => target.ImportAsync(bundle + suffix))).Actual);
        }
        Assert.True(SettingsMerge.Same(before, target.LoadSettings()));
    }

    [Fact]
    public async Task A03_import_keeps_local_items_counts_first_and_can_be_undone()
    {
        var source = Store("source");
        source.SaveSettings(new() { FontSize = 17, CommandTemplates = [new() { Id = "new", Name = "n", Command = "n" }] });
        var file = Path.Combine(_root, "bundle.json");
        await new SettingsSyncService(source).ExportToFileAsync(file);
        var target = Store("target");
        target.SaveSettings(new()
        {
            Shortcuts = { ["terminal.new"] = "Ctrl+F1" },
            CommandTemplates = [new() { Id = "mine", Name = "m", Command = "m" }]
        });
        var before = target.LoadSettings();
        var service = new SettingsSyncService(target);
        var preview = await service.PreviewAsync(file, true);
        Assert.Equal((1, 0, 0), (preview.Added, preview.Updated, preview.Removed));
        Assert.Contains("FontSize", preview.Changes);
        Assert.True(SettingsMerge.Same(before, target.LoadSettings()));
        await service.ImportFromFileAsync(file, true);
        var after = target.LoadSettings();
        Assert.Equal("Ctrl+F1", after.Shortcuts["terminal.new"]);
        Assert.Equal(["mine", "new"], after.CommandTemplates.Select(t => t.Id));
        Assert.True(target.RestoreImportBackup());
        Assert.True(SettingsMerge.Same(before, target.LoadSettings()));
        Assert.False(target.RestoreImportBackup());
    }

    [Fact]
    public async Task A03_a_full_import_can_be_undone()
    {
        var source = Store("source");
        source.SaveProject(new() { Id = "shared", Name = "theirs", Directory = _root });
        source.SaveProject(new() { Id = "extra", Name = "extra", Directory = _root });
        var file = Path.Combine(_root, "full.json");
        await source.ExportAsync(file);
        var target = Store("target");
        target.SaveProject(new() { Id = "shared", Name = "mine", Directory = _root });
        var projects = target.LoadProjects().Select(p => (p.Id, p.Name)).ToArray();
        var preview = await target.PreviewImportAsync(file);
        Assert.True(preview.Added >= 1 && preview.Updated >= 1 && preview.Removed == 0);
        await target.ImportAsync(file);
        Assert.Contains(target.LoadProjects(), p => p.Name == "theirs");
        Assert.True(target.RestoreImportBackup());
        Assert.Equal(projects, target.LoadProjects().Select(p => (p.Id, p.Name)));
    }

    [Fact]
    public async Task B11_planted_credentials_are_hidden_or_listed_before_an_export()
    {
        const string secret = "FAKE-PASS";
        const string address = "https://user:FAKE-PASS@h.invalid/v1?api_key=FAKE-PASS";
        var store = Store("b11");
        store.SaveSettings(new()
        {
            AiApiEndpoint = address, GlobalProxy = "http://u:FAKE-PASS@proxy.invalid:80", GlobalEnvironment = { ["TOKEN"] = secret },
            CommandTemplates = [new() { Id = "t", Name = "deploy", Command = "deploy --token " + secret }]
        });
        var bundle = SettingsSyncService.BuildBundle(store.LoadSettings());
        Assert.Equal("https://h.invalid/v1", bundle.Settings!.AiApiEndpoint);
        Assert.Single(TransferFiles.Review(bundle), line => line.Contains(secret));
        var full = Path.Combine(_root, "full.json");
        await store.ExportAsync(full);
        var listed = TransferFiles.Review(store.LoadSnapshot());
        Assert.Contains(listed, line => line.Contains("TOKEN=" + secret));
        // What the file still holds is exactly what the review listed: the template and the variable.
        Assert.Equal(2, File.ReadAllText(full).Split(secret).Length - 1);

        Assert.DoesNotContain(secret, AddressRedactor.Redact($"proxy {address} failed, u:FAKE-PASS@proxy.invalid:80 too"));
        Assert.Equal("git@github.com:a/b.git at Program.cs:12", AddressRedactor.Redact("git@github.com:a/b.git at Program.cs:12"));
        var logs = Directory.CreateDirectory(Path.Combine(_root, "data", "logs")).FullName;
        File.WriteAllText(Path.Combine(logs, "desktop.log"), "failed " + address);
        var zip = Path.Combine(_root, "d.zip");
        await TermFold.Desktop.DiagnosticsExporter.ExportAsync(zip, Path.Combine(_root, "data"), "0", "ok", 0);
        using var archive = System.IO.Compression.ZipFile.OpenRead(zip);
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            Assert.DoesNotContain(secret, reader.ReadToEnd());
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(17)]
    [InlineData(5000)]
    public async Task B12_a_template_outside_the_limit_starts_nothing(int panes)
    {
        Assert.Throws<InvalidDataException>(() => LayoutTemplates.Validate(new() { Name = "x", PaneCount = panes }));
        var started = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => LayoutTemplates.StartAllAsync(panes, _ => Task.FromResult($"{++started}"), _ => Task.CompletedTask));
        Assert.Equal(0, started);
    }

    [Fact]
    public async Task B12_a_failed_pane_removes_the_ones_before_it()
    {
        var removed = new List<string>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => LayoutTemplates.StartAllAsync(4,
            i => i == 2 ? throw new InvalidOperationException() : Task.FromResult($"p{i}"), id => { removed.Add(id); return Task.CompletedTask; }));
        Assert.Equal(["p0", "p1"], removed);
    }

    [Fact]
    public void B07_a_page_reset_leaves_other_pages_and_credentials_alone_and_can_be_undone()
    {
        // Every simple setting differs from its default, so a reset shows which ones it touches.
        AppSettings Changed()
        {
            var settings = new AppSettings();
            foreach (var property in typeof(AppSettings).GetProperties().Where(p => p.CanWrite && p.CanRead))
            {
                object? value = property.GetValue(settings) switch
                {
                    bool b => !b, int i => i + 1, double d => d + 1, string s => s + "x", null when property.PropertyType == typeof(string) => "x", _ => null
                };
                if (value is not null) { property.SetValue(settings, value); }
            }
            settings.GlobalEnvironment["TOKEN"] = "fake";
            return settings;
        }
        string[] Differences(AppSettings a, AppSettings b) => typeof(AppSettings).GetProperties().Where(p => p.CanRead && p.PropertyType.IsValueType | p.PropertyType == typeof(string)
            && !Equals(p.GetValue(a), p.GetValue(b))).Select(p => p.Name).ToArray();

        var touched = new HashSet<string>();
        foreach (var (page, reset) in TermFold.Desktop.MainWindow.SettingsResets)
        {
            var before = Changed();
            var after = SettingsMerge.Clone(before);
            reset(after, new AppSettings());
            var names = Differences(before, after);
            Assert.NotEmpty(names);
            Assert.All(names, name => Assert.True(touched.Add(name), $"{name} is reset by page {page} and by another one"));
            Assert.DoesNotContain(names, name => name.StartsWith("Ai", StringComparison.Ordinal) || name.Contains("Proxy"));
            Assert.Equal("fake", after.GlobalEnvironment["TOKEN"]);
            // Undo is the merge the other way round.
            Assert.True(SettingsMerge.Same(before, SettingsMerge.Apply(after, before, after)));
        }
    }
}
