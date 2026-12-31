using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Iciclecreek.Terminal;
using Serilog;
using TermFold.Data;
using TermFold.Desktop.Localization;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    private void AttachFileDrop(TerminalControl term, string sessionId)
    {
        DragDrop.SetAllowDrop(term, true);
        term.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = e.DataTransfer.TryGetFiles() is { Length: > 0 } ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        });
        term.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            if (e.DataTransfer.TryGetFiles() is not { Length: > 0 } files) return;
            e.Handled = true;
            await PasteIntoSessionAsync(sessionId, PasteSource.Api,
                announce => Task.FromResult(FilePaste(files, announce)));
        });
    }

    internal sealed record PasteContent(string? Text = null, TerminalPasteFormats? Formats = null,
        string[]? Paths = null, byte[]? Image = null, bool LocalOnly = false)
    {
        public bool Broadcast => !LocalOnly && !string.IsNullOrEmpty(Text);
    }

    private sealed record PasteTarget(TerminalControl Control, bool Announce, Func<bool> Current);

    private PasteTarget? CapturePasteTarget(string id)
    {
        if (!_terminals.TryGetValue(id, out var control) || !control.IsLive ||
            !_connections.TryGetValue(id, out var connection)) return null;

        var terminal = control.Terminal;
        var session = control.SessionId;
        var announce = terminal.PasteNotificationMode;
        bool Current() => _terminals.GetValueOrDefault(id) == control && control.IsLive
            && control.Terminal == terminal && control.SessionId == session
            && ReferenceEquals(_connections.GetValueOrDefault(id), connection)
            && !terminal.KeyboardLocked && terminal.PasteNotificationMode == announce;
        return new(control, announce, Current);
    }

    private async Task PasteIntoSessionAsync(string sessionId, PasteSource source = PasteSource.Api,
        Func<bool, Task<PasteContent>>? read = null)
    {
        string? temporary = null;
        try
        {
            // Capture every potential recipient before opening the clipboard. Even reattaching
            // the same connection is a new session. Hidden workspaces can still have live PTYs.
            if (CapturePasteTarget(sessionId) is not { } origin || !origin.Current()) return;
            var workspace = _layout.SelectedWorkspaceId;
            if (!PaneLayout.SessionIds(_layout.Panes).Contains(sessionId)) return;
            var selected = _layout.SelectedSessionId;
            if (_broadcastInput) ValidateBroadcast();
            var group = _broadcastTargets;
            var targets = new List<PasteTarget> { origin };
            var missing = false;
            if (_broadcastInput && group.Contains(sessionId))
            {
                foreach (var id in group.Where(id => id != sessionId))
                {
                    if (CapturePasteTarget(id) is { } target && target.Current()) targets.Add(target);
                    else missing = true;
                }
            }

            var content = read != null ? await read(origin.Announce)
                : await TimeClipboardAsync("Paste read", () => ReadClipboardAsync(origin.Announce));
            if (!content.Broadcast) targets = [origin];

            bool Current() => workspace == _layout.SelectedWorkspaceId && selected == _layout.SelectedSessionId
                && PaneLayout.SessionIds(_layout.Panes).Contains(sessionId)
                && (!content.Broadcast || (!missing && group == _broadcastTargets &&
                    (!_broadcastInput || group.IsSubsetOf(RunningPanes()))))
                && targets.All(t => t.Current());
            if (!Current()) return;

            var text = content.Text;
            var checkChildSsh = false;
            if (content.Paths != null || content.Image != null)
            {
                var executable = _sessions.FirstOrDefault(s => s.Id == sessionId)?.Executable;
                var remote = NeedsPathWarning(executable, _detectedChildSshSpecs.ContainsKey(sessionId));
                if (remote && (!await ConfirmLocalPathAsync() || !Current())) return;
                var paths = content.Paths;
                if (content.Image != null)
                {
                    temporary = await SaveClipboardImageAsync(content.Image);
                    if (!Current()) return;
                    paths = [temporary];
                }
                text = FormatDroppedPaths(paths!, executable);
                if (text.Length == 0) { Notice(Strings.T("Paste.InvalidPath")); return; }
                checkChildSsh = !remote;
                if (checkChildSsh && _detectedChildSshSpecs.ContainsKey(sessionId)) return;
            }

            // A veto or a changed target invalidates the entire group before the first write.
            // Once committed, independent PTY writes cannot be rolled back.
            var prepared = new List<PreparedPaste>();
            foreach (var target in targets)
            {
                var paste = await target.Control.PreparePasteAsync(source, text, target == origin ? content.Formats : null);
                if (paste == null || !Current()) return;
                prepared.Add(paste);
            }
            if (!prepared.All(p => p.CanCommit) || (checkChildSsh && _detectedChildSshSpecs.ContainsKey(sessionId))) return;
            temporary = null; // the receiving program may open the image later
            await Task.WhenAll(prepared.Select(p => p.CommitAsync()));
        }
        catch (Exception ex) { ReportClipboardFailure(ClipboardOperation.Paste, ex); }
        finally
        {
            if (temporary != null)
            {
                try { File.Delete(temporary); }
                catch (Exception ex) { Log.Debug("Cancelled paste cleanup failed: {Error}", ex.GetType().Name); }
            }
        }
    }

    /// <summary>
    /// Pastes a diff instead of typing it, so a shell cannot run its lines unasked: it gets the multi-line
    /// confirmation and arrives as one bracketed paste where the program supports that. It is never broadcast.
    /// </summary>
    private async Task PasteDiffIntoActivePaneAsync(string diff)
    {
        if (Session is not { } active || CapturePasteTarget(active.Id) is null)
        {
            Notice(Strings.T("Notice.NoActiveSession"));
            return;
        }
        await PasteIntoSessionAsync(active.Id, PasteSource.Api,
            _ => Task.FromResult(new PasteContent(diff.TrimEnd('\r', '\n'), LocalOnly: true)));
    }

    private async Task<PasteContent> ReadClipboardAsync(bool announce)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard ?? throw new InvalidOperationException();
        using (var data = await clipboard.TryGetDataAsync())
        {
            if (data != null)
            {
                var content = await ReadPasteContentAsync(data, announce);
                if (announce || content != new PasteContent()) return content;
            }
        }
        // The external tool is a last resort for classic paste only, after releasing the clipboard.
        return !announce && OperatingSystem.IsLinux() && await TryReadLinuxClipboardPngAsync() is { } png
            ? new(Image: png, LocalOnly: true) : new();
    }

    internal static async Task<PasteContent> ReadPasteContentAsync(IAsyncDataTransfer data, bool announce)
    {
        var local = data.Contains(DataFormat.File) || data.Contains(DataFormat.Bitmap) ||
            data.Formats.Any(f => f.Identifier is "text/uri-list" or "PNG" || f.Identifier.StartsWith("image/", StringComparison.OrdinalIgnoreCase));
        if (announce)
        {
            var formats = await TerminalPasteFormats.ReadAsync(data);
            return new(formats.Text, formats, LocalOnly: local || formats.Has("image/png") || formats.Has("text/uri-list"));
        }

        var failed = false;
        try
        {
            if (await data.TryGetTextAsync() is { Length: > 0 } text) return new(text, LocalOnly: local);
        }
        catch { failed = true; }
        try
        {
            if (await data.TryGetFilesAsync() is { Length: > 0 } files) return FilePaste(files, false);
        }
        catch { failed = true; }
        if (await TerminalPasteFormats.ReadPngAsync(data) is { } png) return new(Image: png, LocalOnly: true);
        if (failed) throw new InvalidDataException();
        return new();
    }

    private static PasteContent FilePaste(IStorageItem[] files, bool announce)
    {
        if (!announce)
            return new(Paths: files.Select(f => f.TryGetLocalPath() ?? "").ToArray(), LocalOnly: true);
        var formats = new TerminalPasteFormats();
        formats.Add("text/uri-list", Encoding.UTF8.GetBytes(string.Join('\n', files.Select(f => f.Path.AbsoluteUri))));
        return new(Formats: formats, LocalOnly: true);
    }

    internal static bool NeedsPathWarning(string? executable, bool childSsh) =>
        childSsh || string.IsNullOrEmpty(executable) || SshReconnectPolicy.IsSshExecutable(executable)
        || Path.GetFileNameWithoutExtension(executable).ToLowerInvariant() is "wsl" or "docker" or "podman" or "kubectl";

    private async Task<bool> ConfirmLocalPathAsync()
    {
        var dialog = new FormDialog(Strings.T("Paste.ConfirmTitle"), 480);
        dialog.Add(new TextBlock { Text = Strings.T("Paste.LocalOnly"), TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        dialog.Actions(() => Task.CompletedTask, Strings.T("Paste.PathAnyway"));
        return await dialog.ShowDialog<bool>(this);
    }

    internal static string FormatDroppedPaths(IEnumerable<string> paths, string? executable = null)
    {
        var shell = Path.GetFileNameWithoutExtension(executable?.Trim().Trim('"'))?.ToLowerInvariant();
        var powerShell = shell is "powershell" or "pwsh" || (shell == null && OperatingSystem.IsWindows());
        var posix = shell is "sh" or "bash" or "zsh" or "fish" or "dash" || (!OperatingSystem.IsWindows() && executable != null && !powerShell);
        var result = new List<string>();
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl)) return "";
            if (shell == "cmd" && path.IndexOfAny(['%', '!', '"']) >= 0) return "";
            if (shell != "cmd" && (path.IndexOfAny(['$', '\x60', '"', '\'']) >= 0 ||
                (posix && path.IndexOfAny(['\\', '!']) >= 0)))
            {
                result.Add("'" + path.Replace("'", powerShell ? "''" : "'\\''") + "'");
            }
            else result.Add(path.Any(c => char.IsWhiteSpace(c) || "&|;()<>*?[]{}!#^~".Contains(c)) ? $"\"{path}\"" : path);
        }
        return string.Join(' ', result);
    }

    private static async Task<string> SaveClipboardImageAsync(byte[] png)
    {
        var dir = Path.Combine(Path.GetTempPath(), "termfold-clipboard");
        Directory.CreateDirectory(dir);
        try
        {
            var cutoff = DateTime.UtcNow.AddHours(-24);
            foreach (var old in Directory.EnumerateFiles(dir, "paste-*.png"))
                if (File.GetLastWriteTimeUtc(old) < cutoff) File.Delete(old);
        }
        catch { /* Best effort cleanup. */ }

        var path = Path.Combine(dir, $"paste-{Guid.NewGuid():N}.png");
        var options = new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.CreateNew,
            Share = FileShare.None, Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var file = new FileStream(path, options);
        try
        {
            await using (file) await file.WriteAsync(png);
            return path;
        }
        catch
        {
            File.Delete(path);
            throw;
        }
    }

    private static async Task<byte[]?> TryReadLinuxClipboardPngAsync()
    {
        var candidates = new List<(string Tool, string[] Args)>();
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            candidates.Add(("wl-paste", ["--no-newline", "--type", "image/png"]));
        candidates.Add(("xclip", ["-selection", "clipboard", "-t", "image/png", "-o"]));

        foreach (var (tool, args) in candidates)
        {
            try
            {
                var start = new ProcessStartInfo(tool)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                foreach (var a in args) start.ArgumentList.Add(a);
                using var proc = Process.Start(start);
                if (proc is null) continue;
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
                using var ms = new MemoryStream();
                await proc.StandardOutput.BaseStream.CopyToAsync(ms, cts.Token);
                await proc.WaitForExitAsync(cts.Token);
                if (proc.ExitCode == 0 && ms.Length > 8)
                {
                    var bytes = ms.ToArray();
                    // Verify PNG signature (89 50 4E 47)
                    if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
                        return bytes;
                }
            }
            catch { /* tool unavailable or no PNG in clipboard */ }
        }
        return null;
    }

}
