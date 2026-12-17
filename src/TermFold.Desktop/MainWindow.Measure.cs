#if TERMFOLD_VERIFY
using System.Diagnostics;
using System.Text;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using TermFold.Data;

namespace TermFold.Desktop;

/// <summary>
/// Memory and CPU measurement, run by scripts/measure-memory.ps1 (a verification build started with
/// --verify-ui and TERMFOLD_MEASURE=1). It drives the real app through the same paths a user does --
/// new terminals, splits, workspaces, heavy output, switching and closing -- and records the process's
/// memory after each step, so an optimisation is judged by numbers before and after, never by a guess.
/// </summary>
public sealed partial class MainWindow
{
    private sealed record MeasureSample(string Step, int Panes, int Terminals, int Sessions, long WorkingSet, long Private,
        long ManagedLive, long GcCommitted, long SkiaResources, long SkiaFonts, double CpuSeconds, double FloodSeconds = 0);

    private readonly List<MeasureSample> _measureSamples = [];
    private readonly Stopwatch _measureClock = Stopwatch.StartNew();
    // Seconds the last FloodVisibleAsync took from sending to every terminal drawing its end marker.
    private double _floodSeconds;

    private async Task RunMeasurementAsync()
    {
        var output = Path.Combine(Program.DataDirectory, "verification");
        Directory.CreateDirectory(output);
        var error = "";
        try
        {
            // As a user runs it: the event subscription and timers stay on (verification turns them off).
            _ = RunEventSubscriptionAsync(_windowClosedCts.Token);
            _settings.ConfirmCloseRunningSessions = false;
            _settings.CloseToTray = false;
            _settings.DefaultShell = "powershell";
            _store.SaveSettings(_settings);
            await _client.EnsureHostAsync();

            if (_terminals.Count == 0) await CreateShellAsync();
            await SampleAsync("startup, 1 terminal");

            await FloodVisibleAsync();
            await SampleAsync("1 terminal after 3000 lines");

            for (var i = 0; i < 3; i++) await CreateShellAsync(i % 2 == 0 ? "vertical" : "horizontal");
            await FloodVisibleAsync();
            await SampleAsync("4 terminals (1 workspace), output in each");
            await RequestHeapDumpAsync("a-4-terminals");

            await SampleIdleCpuAsync("idle 10 s, 4 terminals visible");

            var first = WorkspaceLayout.Current(_layout)!;
            for (var w = 0; w < 2; w++)
            {
                await CreateShellAsync(newWorkspace: true);
                for (var i = 0; i < 3; i++) await CreateShellAsync(i % 2 == 0 ? "vertical" : "horizontal");
                await FloodVisibleAsync();
            }
            await SampleAsync("3 workspaces x 4 terminals, last one shown");
            await SelectWorkspaceAsync(first);
            await SampleAsync("back on the first workspace (others hidden)");
            foreach (var workspace in _layout.WorkspaceTabs.ToList()) await SelectWorkspaceAsync(workspace);
            await SelectWorkspaceAsync(first);
            await SampleAsync("after visiting every workspace");

            // Leak check: open and close the same work again and again; memory should come back each time.
            for (var round = 1; round <= 3; round++)
            {
                await CreateShellAsync(newWorkspace: true);
                for (var i = 0; i < 3; i++) await CreateShellAsync(i % 2 == 0 ? "vertical" : "horizontal");
                await FloodVisibleAsync();
                var extra = WorkspaceLayout.Current(_layout)!;
                await CloseWorkspaceAsync(extra);
                await SelectWorkspaceAsync(first);
                await SampleAsync($"open+close cycle {round}");
            }

            foreach (var workspace in _layout.WorkspaceTabs.Where(w => w.Id != first.Id).ToList())
                await CloseWorkspaceAsync(workspace);
            await SelectWorkspaceAsync(first);
            await SampleAsync("extra workspaces closed (4 terminals left)");
            await RequestHeapDumpAsync("b-after-cycles");
            await SampleIdleCpuAsync("idle 10 s, end");
        }
        catch (Exception ex) { error = ex.ToString(); Environment.ExitCode = 1; }
        finally
        {
            File.WriteAllText(Path.Combine(output, "measure.tsv"), FormatSamples(error), new UTF8Encoding(false));
            foreach (var id in _sessions.Select(s => s.Id).ToList()) { try { await _client.StopAsync(id); } catch { } }
            var hostPid = _client.HostProcessId;
            Quit();
            if (hostPid is > 0) { try { Process.GetProcessById(hostPid.Value).Kill(true); } catch { } }
        }
    }

    /// <summary>Fills every visible terminal past its scrollback and waits until each has drawn the end marker.</summary>
    private async Task FloodVisibleAsync()
    {
        // A new pane's terminal control appears a moment after the pane: wait for every visible one.
        var expected = PaneLayout.SessionIds(_layout.Panes).Count();
        var wait = Stopwatch.StartNew();
        while (_terminals.Count < expected)
        {
            if (wait.Elapsed > TimeSpan.FromSeconds(30)) throw new TimeoutException($"Only {_terminals.Count} of {expected} terminals appeared.");
            await Task.Delay(100);
        }
        var marker = "MEASURE_END_" + _measureClock.ElapsedMilliseconds;
        var flood = Stopwatch.StartNew();
        var ids = _terminals.Keys.ToList();
        foreach (var id in ids)
            await _terminals[id].SendInputAsync(
                "1..3000 | % { 'line {0:D6} ' -f $_ + ('abcdefghij' * 10) }; 'MEASURE_' + '" + marker["MEASURE_".Length..] + "'\r");
        var deadline = Stopwatch.StartNew();
        foreach (var id in ids)
        {
            while (_terminals.TryGetValue(id, out var term) && await term.FindInBufferAsync(marker) == 0)
            {
                if (deadline.Elapsed > TimeSpan.FromSeconds(90))
                {
                    // The screen's last lines say whether the command never arrived, stalled or lost output.
                    var tail = string.Join(" | ", ReadTerminalBufferText(id).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(6));
                    throw new TimeoutException($"Terminal {id} did not finish its output. Last lines: {tail}");
                }
                await Task.Delay(100);
            }
        }
        _floodSeconds = flood.Elapsed.TotalSeconds;
    }

    private async Task SampleAsync(string step)
    {
        // Let rendering, replay and the sidebar settle, then measure what is still alive after a full collection.
        await Task.Delay(2000);
        var process = Process.GetCurrentProcess();
        process.Refresh();
        long workingSet = process.WorkingSet64, privateBytes = process.PrivateMemorySize64;
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        var live = GC.GetTotalMemory(false);
        var committed = GC.GetGCMemoryInfo().TotalCommittedBytes;
        long skiaResources = 0, skiaFonts = 0;
        try { skiaResources = SkiaSharp.SKGraphics.GetResourceCacheTotalBytesUsed(); skiaFonts = SkiaSharp.SKGraphics.GetFontCacheUsed(); } catch { }
        var paneIds = PaneLayout.SessionIds(_layout.Panes).ToList();
        Serilog.Log.Information("Measure {Step}: panes [{Panes}] terminals [{Terminals}] sessions [{Sessions}] workspaces {Workspaces}",
            step, string.Join(",", paneIds.Select(id => id[..6])), string.Join(",", _terminals.Keys.Select(id => id[..6])),
            string.Join(",", _sessions.Select(s => s.Id[..6])), _layout.WorkspaceTabs.Count);
        _measureSamples.Add(new MeasureSample(step, paneIds.Count, _terminals.Count, _sessions.Count, workingSet, privateBytes, live, committed,
            skiaResources, skiaFonts, process.TotalProcessorTime.TotalSeconds, _floodSeconds));
        _floodSeconds = 0;
        RecordLoadedFonts(step);
        Serilog.Log.Information("Measure {Step}: WS {Ws} MB, private {Private} MB, managed {Managed} MB",
            step, workingSet >> 20, privateBytes >> 20, live >> 20);
    }

    /// <summary>
    /// With TERMFOLD_MEASURE_DUMP=1, asks measure-memory.ps1 for a heap snapshot here: writes dump-&lt;name&gt;.request
    /// with this process id and waits (up to two minutes) for dump-&lt;name&gt;.done.
    /// </summary>
    /// <summary>
    /// Appends to verification/fonts.txt every face Avalonia has loaded, with the size of its glyf table:
    /// GlyphTypeface copies that whole table into the managed heap, so each CJK face costs 10-20 MB.
    /// Reads Avalonia's private caches by reflection; only this measurement build does.
    /// </summary>
    private void RecordLoadedFonts(string step)
    {
        var text = new StringBuilder($"== {step}\n");
        try
        {
            const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            var collections = new List<object> { FontManager.Current.SystemFonts };
            foreach (var field in typeof(FontManager).GetFields(Any))
                if (field.GetValue(FontManager.Current) is System.Collections.IDictionary map)
                    foreach (System.Collections.DictionaryEntry entry in map)
                        if (entry.Value is IFontCollection c && !collections.Contains(c)) collections.Add(c);
            foreach (var collection in collections)
            {
                var cacheField = typeof(FontCollectionBase).GetField("_glyphTypefaceCache", Any);
                if (cacheField?.GetValue(collection) is not System.Collections.IDictionary families) continue;
                foreach (System.Collections.DictionaryEntry family in families)
                    foreach (System.Collections.DictionaryEntry face in (System.Collections.IDictionary)family.Value!)
                    {
                        if (face.Value is not GlyphTypeface typeface) { text.Append($"{collection.GetType().Name}\t{family.Key}\t{face.Key}\t(none)\n"); continue; }
                        var glyf = typeof(GlyphTypeface).GetField("_glyfTable", Any)?.GetValue(typeface);
                        var data = glyf?.GetType().GetField("_glyfData", Any)?.GetValue(glyf) as ReadOnlyMemory<byte>?;
                        text.Append($"{collection.GetType().Name}\t{family.Key}\t{face.Key}\t{typeface.FamilyName} {typeface.Weight} {typeface.Style}\tglyf {(data?.Length ?? 0) / 1048576.0:F1} MB\n");
                    }
            }
        }
        catch (Exception ex) { text.Append(ex.GetType().Name).Append(": ").Append(ex.Message).Append('\n'); }
        File.AppendAllText(Path.Combine(Program.DataDirectory, "verification", "fonts.txt"), text.ToString());
    }

    private async Task RequestHeapDumpAsync(string name)
    {
        if (Environment.GetEnvironmentVariable("TERMFOLD_MEASURE_DUMP") != "1") return;
        var folder = Path.Combine(Program.DataDirectory, "verification");
        File.WriteAllText(Path.Combine(folder, $"dump-{name}.request"), Environment.ProcessId.ToString());
        var done = Path.Combine(folder, $"dump-{name}.done");
        var wait = Stopwatch.StartNew();
        while (!File.Exists(done) && wait.Elapsed < TimeSpan.FromMinutes(2)) await Task.Delay(250);
    }

    private async Task SampleIdleCpuAsync(string step)
    {
        var process = Process.GetCurrentProcess();
        await Task.Delay(2000);
        process.Refresh();
        var before = process.TotalProcessorTime;
        await Task.Delay(10_000);
        process.Refresh();
        var used = (process.TotalProcessorTime - before).TotalSeconds;
        _measureSamples.Add(new MeasureSample(step + $" (CPU {used / 10 * 100:F1}% of one core)", PaneLayout.SessionIds(_layout.Panes).Count(), _terminals.Count, _sessions.Count,
            process.WorkingSet64, process.PrivateMemorySize64, GC.GetTotalMemory(false), GC.GetGCMemoryInfo().TotalCommittedBytes, 0, 0, used));
    }

    private string FormatSamples(string error)
    {
        var text = new StringBuilder("step\tpanes\tterminals\tsessions\tworkingSetMB\tprivateMB\tmanagedLiveMB\tgcCommittedMB\tskiaResourceMB\tskiaFontMB\tcpuSeconds\tfloodSeconds\n");
        static string Mb(long bytes) => (bytes / 1048576.0).ToString("F1", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var s in _measureSamples)
            text.Append($"{s.Step}\t{s.Panes}\t{s.Terminals}\t{s.Sessions}\t{Mb(s.WorkingSet)}\t{Mb(s.Private)}\t{Mb(s.ManagedLive)}\t{Mb(s.GcCommitted)}\t{Mb(s.SkiaResources)}\t{Mb(s.SkiaFonts)}\t{s.CpuSeconds.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}\t{s.FloodSeconds.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)}\n");
        if (error.Length > 0) text.Append("ERROR\t").Append(error.Replace('\n', ' ')).Append('\n');
        return text.ToString();
    }
}
#endif
