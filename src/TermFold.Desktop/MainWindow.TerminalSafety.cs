using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Iciclecreek.Terminal;
using TermFold.Data;
using TermFold.Protocol;
using Serilog;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    private static readonly PasteConfirmationMutes PasteMutes = new();

    private RunningProcess? ProcessOf(string sessionId) =>
        PasteConfirmationMutes.ProcessOf(_sessions.FirstOrDefault(s => s.Id == sessionId));

    private bool NeedsPasteConfirmation(string sessionId, string text) =>
        _settings.ConfirmMultiLinePaste
        && !PasteMutes.IsMuted(ProcessOf(sessionId))
        && TerminalPasteGuard.NeedsConfirmation(text);

    private void AttachPasteGuard(TerminalControl term, string sessionId)
    {
        term.PasteRequested += (_, e) => HandlePasteRequested(sessionId, e);
    }

    private void HandlePasteRequested(string sessionId, PasteRequestedEventArgs e)
    {
        if (!NeedsPasteConfirmation(sessionId, e.Text)) return;
        var text = e.Text;
        var process = ProcessOf(sessionId);
        var deferral = e.GetDeferral();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (!await ConfirmPasteAsync(sessionId, text, process)) e.Cancel = true;
            }
            catch (Exception ex)
            {
                Log.Warning("Paste confirmation failed: {Error}", ex.GetType().Name);
                e.Cancel = true;
            }
            finally
            {
                deferral.Dispose();
                FocusActiveTerminal();
            }
        });
    }

    private async Task<bool> ConfirmPasteAsync(string sessionId, string text, RunningProcess? process)
    {
        var total = TerminalPasteGuard.LineCount(text);
        var previewLines = TerminalPasteGuard.PreviewLines(text, 10);
        var preview = string.Join('\n', previewLines);
        if (total > previewLines.Count)
            preview += "\n" + Localization.Strings.F("Paste.MoreLines", total - previewLines.Count);
        var title = Localization.Strings.T("Paste.ConfirmTitle");
        if (_broadcastInput && _sessions.FirstOrDefault(s => s.Id == sessionId) is { } target)
            title += " — " + DisplayPaneTitle(target);
        var dialog = new FormDialog(title, 540);
        dialog.Add(new TextBlock
        {
            Text = Localization.Strings.F("Paste.ConfirmMessage", total),
            TextWrapping = TextWrapping.Wrap
        });
        dialog.Add(new Border
        {
            Padding = new Avalonia.Thickness(12, 10),
            CornerRadius = new Avalonia.CornerRadius(6),
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Color.FromArgb(36, 128, 128, 128)),
            BorderThickness = new Avalonia.Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(48, 128, 128, 128)),
            Child = new ScrollViewer
            {
                MaxHeight = 240,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new TextBlock
                {
                    Text = preview,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                    FontSize = 12,
                    LineHeight = 18,
                    TextWrapping = TextWrapping.Wrap
                }
            }
        });
        var dontAsk = dialog.Check(Localization.Strings.T("Paste.DontAskAgain"), false);
        dialog.Actions(() =>
        {
            if (dontAsk.IsChecked == true) PasteMutes.Mute(process);
            return Task.CompletedTask;
        }, Localization.Strings.T("Paste.PasteBtn"));
        return await dialog.ShowDialog<bool>(this);
    }

    private void AttachHoverPreview(TerminalControl term, string sessionId)
    {
        term.HoveredLinkChanged += (_, e) => ShowHoveredLink(sessionId, e.Link?.Url);
    }

    private void ShowHoveredLink(string sessionId, string? url)
    {
        if (Session?.Id != sessionId) return;
        if (string.IsNullOrWhiteSpace(url))
        {
            ClearHoveredLink();
            return;
        }
        if (this.FindControl<Border>("HoverLinkBar") is { } bar &&
            this.FindControl<TextBlock>("HoverLinkText") is { } text)
        {
            text.Text = TerminalLinks.Display(url);
            bar.IsVisible = true;
        }
    }

    private void ClearHoveredLink()
    {
        if (this.FindControl<Border>("HoverLinkBar") is { } bar) bar.IsVisible = false;
        if (this.FindControl<TextBlock>("HoverLinkText") is { } text) text.Text = "";
    }
}
