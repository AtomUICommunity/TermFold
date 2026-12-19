using System.Text;
using TermFold.Data;
using TermFold.Protocol;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    internal async Task CopyLastCommandOutputAsync(string sessionId)
    {
        if (!_terminals.TryGetValue(sessionId, out var terminal) || terminal.Terminal is not { } xt)
        {
            Notice(Localization.Strings.T("Notice.NoActiveSession"));
            return;
        }
        var row = TerminalCommandBlock.LastExecutedRow(xt);
        if (row is null || !terminal.SelectCommandOutput(row.Value))
        {
            Notice(Localization.Strings.T("CommandBlock.NoOutput"));
            return;
        }
        await terminal.CopyAsync();
        Notice(Localization.Strings.T("CommandBlock.OutputCopied"));
    }

    internal async Task RerunLastCommandAsync(string sessionId)
    {
        if (!_terminals.TryGetValue(sessionId, out var terminal))
        {
            Notice(Localization.Strings.T("Notice.NoActiveSession"));
            return;
        }
        var command = TerminalCommandBlock.LastCommandText(terminal.Terminal);
        if (string.IsNullOrWhiteSpace(command))
        {
            Notice(Localization.Strings.T("CommandBlock.NoPrevious"));
            return;
        }
        await _client.WriteInputAsync(sessionId, Encoding.UTF8.GetBytes(command + "\r"));
        FocusActiveTerminal();
    }

    internal async Task ExplainLastErrorAsync(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(_settings.ErrorExplainCommand))
        {
            Notice(Localization.Strings.T("ErrorExplain.NotConfigured"), true);
            return;
        }
        var session = _sessions.FirstOrDefault(s => s.Id == sessionId);
        if (session is null) return;
        var exitCode = session.LastCommandExitCode ?? 1;
        string output;
        try { output = await _client.ReadAsync(sessionId, 80); }
        catch (Exception ex)
        {
            Notice(Localization.Strings.F("ErrorExplain.Failed", ex.Message), true);
            return;
        }
        if (string.IsNullOrWhiteSpace(output))
        {
            Notice(Localization.Strings.T("ErrorExplain.Empty"));
            return;
        }
        var prompt = Localization.Strings.F("ErrorExplain.Prompt", exitCode, output);
        Notice(Localization.Strings.T("ErrorExplain.Running"));
        string suggestion;
        try
        {
            suggestion = await ErrorExplainService.RunAsync(_settings.ErrorExplainCommand, prompt, session.WorkingDirectory, _windowClosedCts.Token);
        }
        catch (Exception ex)
        {
            Notice(Localization.Strings.F("ErrorExplain.Failed", ex.Message), true);
            return;
        }
        suggestion = suggestion.Trim();
        if (suggestion.Length == 0)
        {
            Notice(Localization.Strings.T("ErrorExplain.EmptyResult"));
            return;
        }
        var suggestionText = suggestion.Length > 500 ? suggestion[..500] + "…" : suggestion;
        Notice(Localization.Strings.F("ErrorExplain.Suggestion", suggestionText), Localization.Strings.T("ErrorExplain.Fill"),
            async () =>
            {
                await _client.WriteInputAsync(sessionId, Encoding.UTF8.GetBytes(suggestion));
                FocusActiveTerminal();
            }, persist: true);
    }
}
