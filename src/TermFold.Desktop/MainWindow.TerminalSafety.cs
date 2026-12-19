using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Iciclecreek.Terminal;
using TermFold.Data;
using Serilog;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    private bool _suppressPasteConfirmation;

    private void AttachPasteGuard(TerminalControl term)
    {
        term.PasteRequested += (_, e) => HandlePasteRequested(e);
    }

    private void HandlePasteRequested(PasteRequestedEventArgs e)
    {
        if (!_settings.ConfirmMultiLinePaste || _suppressPasteConfirmation) return;
        if (!TerminalPasteGuard.NeedsConfirmation(e.Text)) return;
        var text = e.Text;
        var deferral = e.GetDeferral();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (!await ConfirmPasteAsync(text)) e.Cancel = true;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Paste confirmation failed");
                e.Cancel = true;
            }
            finally
            {
                deferral.Dispose();
            }
        });
    }

    private async Task<bool> ConfirmPasteAsync(string text)
    {
        var total = TerminalPasteGuard.LineCount(text);
        var previewLines = TerminalPasteGuard.PreviewLines(text, 10);
        var preview = string.Join('\n', previewLines);
        if (total > previewLines.Count)
            preview += "\n" + Localization.Strings.F("Paste.MoreLines", total - previewLines.Count);
        var dialog = new FormDialog(Localization.Strings.T("Paste.ConfirmTitle"), 540);
        dialog.Add(new TextBlock
        {
            Text = Localization.Strings.F("Paste.ConfirmMessage", total),
            TextWrapping = TextWrapping.Wrap
        });
        dialog.Add(new Border
        {
            Padding = new Avalonia.Thickness(10, 8),
            CornerRadius = new Avalonia.CornerRadius(6),
            Background = new SolidColorBrush(Color.FromArgb(36, 128, 128, 128)),
            Child = new TextBlock
            {
                Text = preview,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                TextWrapping = TextWrapping.NoWrap
            }
        });
        var dontAsk = dialog.Check(Localization.Strings.T("Paste.DontAskAgain"), false);
        dialog.Actions(() =>
        {
            if (dontAsk.IsChecked == true) _suppressPasteConfirmation = true;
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
            text.Text = url;
            bar.IsVisible = true;
        }
    }

    private void ClearHoveredLink()
    {
        if (this.FindControl<Border>("HoverLinkBar") is { } bar) bar.IsVisible = false;
        if (this.FindControl<TextBlock>("HoverLinkText") is { } text) text.Text = "";
    }
}
