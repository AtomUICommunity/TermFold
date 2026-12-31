#if TERMFOLD_VERIFY
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Iciclecreek.Terminal;
using Porta.Pty;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    // Record actual writes from the rendered terminal controls without typing into shells
    // or replacing the user's clipboard.
    private sealed class PasteProbe : IPtyConnection
    {
        private sealed class IdleReader : MemoryStream
        {
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return 0;
            }
            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        private readonly MemoryStream _writer = new();
        public string Take()
        {
            var text = Encoding.UTF8.GetString(_writer.ToArray());
            _writer.SetLength(0);
            return text;
        }

        public Stream ReaderStream { get; } = new IdleReader();
        public Stream WriterStream => _writer;
        public bool SupportsCancellableRead => true;
        public int Pid => 1234;
        public bool HasExited => false;
        public int ExitCode => 0;
        public int ExitSignal => 0;
        public event EventHandler<PtyExitedEventArgs>? ProcessExited { add { } remove { } }
        public bool WaitForExit(int milliseconds) => false;
        public void Kill() { }
        public Task KillAsync(bool force = false, TimeSpan? timeout = null) => Task.CompletedTask;
        public void Resize(int columns, int rows) { }
        public void Dispose() { _writer.Dispose(); ReaderStream.Dispose(); }
    }

    private async Task VerifyPasteAsync(string excluded, string sibling, string origin, List<string> checks)
    {
        string[] ids = [excluded, sibling, origin];
        var original = ids.ToDictionary(id => id, id => _connections[id]);
        var probes = ids.ToDictionary(id => id, _ => new PasteProbe());
        var first = _terminals[origin];
        var second = _terminals[sibling];
        var confirm = _settings.ConfirmMultiLinePaste;
        var allowKam = second.Terminal.Options.KeyboardActionModeAllowed;
        void Expect(string scenario, string source = "", string other = "", bool ignoreFocus = false)
        {
            string[] actual = [probes[origin].Take(), probes[sibling].Take(), probes[excluded].Take()];
            // A dialog takes the focus, which the terminal reports to programs that asked for it.
            if (ignoreFocus) actual = [.. actual.Select(sent => sent.Replace("\x1b[I", "").Replace("\x1b[O", ""))];
            if (actual[0] != source || actual[1] != other || actual[2] != "")
                throw new Exception($"Unexpected paste bytes for {scenario}: {string.Join(" | ", actual).Replace("\u001b", "<ESC>")}");
        }
        Task Paste(PasteContent value) =>
            PasteIntoSessionAsync(origin, PasteSource.RightClick, _ => Task.FromResult(value));
        try
        {
            _settings.ConfirmMultiLinePaste = false;
            foreach (var id in ids)
            {
                _terminals[id].DetachConnection();
                _connections[id] = probes[id];
                _terminals[id].AttachConnection(probes[id]);
            }
            ToggleBroadcastInput([origin, sibling]);
            first.Terminal.Write("\x1b[?2004h");
            second.Terminal.Write("\x1b[?2004l");
            const string text = "中文🙂\r\nA\nB\rC";
            await Paste(new(text + "\u001b"));
            Expect("framing", "\x1b[200~" + text + "\x1b[201~", text);
            await Paste(new(Paths: ["abc.txt"], LocalOnly: true));
            Expect("file", "\x1b[200~abc.txt\x1b[201~");
            await Paste(new("abc.txt"));
            Expect("plain text", "\x1b[200~abc.txt\x1b[201~", "abc.txt");
            checks.Add("Mixed bracketed paste preserves Unicode and line endings, with file paths confined to the source");

            var asked = false;
            void Veto(object? sender, PasteRequestedEventArgs e) { asked = true; e.Cancel = true; }
            second.PasteRequested += Veto;
            try { await Paste(new("cancel")); }
            finally { second.PasteRequested -= Veto; }
            if (!asked) throw new Exception("Sibling paste confirmation was bypassed.");
            Expect("sibling veto");
            second.Terminal.Options.KeyboardActionModeAllowed = true;
            second.Terminal.Write("\x1b[2h");
            if (!second.Terminal.KeyboardLocked) throw new Exception("Could not set KAM.");
            await Paste(new("locked"));
            Expect("locked sibling");
            second.Terminal.Write("\x1b[2l");
            await PasteIntoSessionAsync(origin, PasteSource.Keyboard, async _ =>
            {
                await Task.Yield();
                ToggleBroadcastInput();
                ToggleBroadcastInput([origin, sibling]);
                return new("changed group");
            });
            Expect("group replacement");
            checks.Add("A sibling veto, keyboard lock or changed broadcast group cancels all paste writes");

            void Reattach()
            {
                first.DetachConnection();
                first.AttachConnection(probes[origin]);
            }
            await PasteIntoSessionAsync(origin, PasteSource.Keyboard, async _ =>
            {
                await Task.Yield();
                Reattach();
                return new("old read");
            });
            Expect("reattachment during read");
            void Replace(object? sender, PasteRequestedEventArgs e) => Reattach();
            second.PasteRequested += Replace;
            try { await Paste(new("old approval")); }
            finally { second.PasteRequested -= Replace; }
            Expect("reattachment during approval");
            checks.Add("Reattaching the same PTY during clipboard read or approval invalidates the whole paste");

            first.Terminal.Write("\x1b[?5522h");
            if (!first.Terminal.PasteNotificationMode) throw new Exception("Could not set paste notifications.");
            using var transfer = new DataTransfer();
            transfer.Add(DataTransferItem.Create(DataFormat.Bitmap, new RenderTargetBitmap(new PixelSize(2, 2))));
            transfer.Add(DataTransferItem.CreateText("image caption"));
            var rich = await ReadPasteContentAsync(transfer, true);
            if (rich.Formats?.Has("image/png") != true || rich.Text != "image caption" || rich.Broadcast || rich.Image != null)
                throw new Exception("Bitmap and text were not collected for a single rich paste.");
            await Paste(rich);
            var announcement = probes[origin].Take();
            var offered = Convert.ToBase64String(Encoding.UTF8.GetBytes("text/plain image/png"));
            if (!announcement.Contains(offered) || announcement.Split("status=OK").Length != 2 ||
                announcement.Contains("image caption") || announcement.Contains(".png"))
                throw new Exception("Expected one MIME announcement without path or text fallback.");
            var start = announcement.IndexOf(":pw=", StringComparison.Ordinal) + 4;
            var token = announcement[start..announcement.IndexOf('\u001b', start)];
            var mime = Convert.ToBase64String("image/png"u8);
            first.Terminal.Write($"\u001b]5522;type=read:pw={token}:name=VGVzdA==;{mime}\u001b\\");
            if (!probes[origin].Take().Contains("iVBORw0KGgo"))
                throw new Exception("PNG redemption did not return the bitmap.");
            Expect("local rich paste");
            first.Terminal.Write("\x1b[?5522l");
            checks.Add("A bitmap with text becomes one local 5522 announcement offering PNG and text without fallback");

            _settings.ConfirmMultiLinePaste = true;
            var drawer = C<Controls.GitDiffDrawer>("GitDiffDrawerControl");
            async Task SendDiff(bool approve)
            {
                drawer.SetDiff("a.txt", false, new(true, "-old\n rm -rf x\n+new\n", 0, false, false, null));
                drawer.FindControl<AtomUI.Desktop.Controls.Button>("CopyDiffButton")!
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                await UntilAsync(() => Task.FromResult(OwnedWindows.OfType<FormDialog>().Any()));
                Expect("diff before confirmation", ignoreFocus: true);
                OwnedWindows.OfType<FormDialog>().Single().Close(approve);
                await UntilAsync(() => Task.FromResult(!OwnedWindows.OfType<FormDialog>().Any()));
                await Task.Delay(300);
            }
            await SendDiff(approve: false);
            Expect("declined diff", ignoreFocus: true);
            await SendDiff(approve: true);
            Expect("approved diff", "\x1b[200~-old\n rm -rf x\n+new\x1b[201~", ignoreFocus: true);
            drawer.ClearDiff();
            checks.Add("Sending a diff asks first, then pastes it as one block into the active pane only");
        }
        finally
        {
            if (_broadcastInput) ToggleBroadcastInput();
            _settings.ConfirmMultiLinePaste = confirm;
            second.Terminal.Options.KeyboardActionModeAllowed = allowKam;
            foreach (var id in ids)
            {
                _terminals[id].DetachConnection();
                _connections[id] = original[id];
                _terminals[id].AttachConnection(original[id]);
                probes[id].Dispose();
            }
        }
    }
}
#endif
