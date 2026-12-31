using System.Text;
using Avalonia.Input.Platform;
using TermFold.Data;
using TermFold.Protocol;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    private async Task<bool> CopyTextToClipboardAsync(string text)
    {
        if (Avalonia.Controls.TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return false;
        try
        {
            await ClipboardExtensions.SetTextAsync(clipboard, text);
            return true;
        }
        catch (Exception ex)
        {
            ReportClipboardFailure(Iciclecreek.Terminal.ClipboardOperation.Copy, ex);
            return false;
        }
    }

    internal async Task CopyLastCommandOutputAsync(string sessionId, TerminalCommandBlock? block = null)
    {
        if (!_terminals.TryGetValue(sessionId, out var terminal) || terminal.Terminal is not { } xt)
        {
            Notice(Localization.Strings.T("Notice.NoActiveSession"));
            return;
        }
        block ??= TerminalCommandBlocks.LastCompletedBlock(xt);
        if (block is null || string.IsNullOrEmpty(block.OutputText))
        {
            Notice(Localization.Strings.T("CommandBlock.NoOutput"));
            return;
        }
        if (await CopyTextToClipboardAsync(block.OutputText))
            Notice(Localization.Strings.F("CommandBlock.OutputCopiedLines", block.OutputLineCount));
    }

    internal async Task CopyCommandAndOutputAsync(string sessionId, TerminalCommandBlock? block = null)
    {
        if (!_terminals.TryGetValue(sessionId, out var terminal) || terminal.Terminal is not { } xt)
        {
            Notice(Localization.Strings.T("Notice.NoActiveSession"));
            return;
        }
        block ??= TerminalCommandBlocks.LastCompletedBlock(xt);
        if (block is null || (string.IsNullOrEmpty(block.CommandText) && string.IsNullOrEmpty(block.OutputText)))
        {
            Notice(Localization.Strings.T("CommandBlock.NoOutput"));
            return;
        }
        var text = string.IsNullOrEmpty(block.OutputText)
            ? block.CommandText
            : string.IsNullOrEmpty(block.CommandText) ? block.OutputText : block.CommandText + "\n" + block.OutputText;
        if (await CopyTextToClipboardAsync(text))
            Notice(Localization.Strings.F("CommandBlock.CommandAndOutputCopied", block.OutputLineCount));
    }

    internal async Task RerunLastCommandAsync(string sessionId, TerminalCommandBlock? block = null)
    {
        if (!_terminals.TryGetValue(sessionId, out var terminal))
        {
            Notice(Localization.Strings.T("Notice.NoActiveSession"));
            return;
        }
        var command = block?.CommandText;
        if (string.IsNullOrWhiteSpace(command)) command = TerminalCommandBlocks.LastCommandText(terminal.Terminal);
        if (string.IsNullOrWhiteSpace(command))
        {
            Notice(Localization.Strings.T("CommandBlock.NoPrevious"));
            return;
        }
        await _client.WriteInputAsync(sessionId, Encoding.UTF8.GetBytes(command.Trim() + "\r"));
        FocusActiveTerminal();
    }

    internal async Task ShowCommandBlockViewerAsync(string sessionId, TerminalCommandBlock? block = null)
    {
        if (!_terminals.TryGetValue(sessionId, out var terminal) || terminal.Terminal is not { } xt)
        {
            Notice(Localization.Strings.T("Notice.NoActiveSession"));
            return;
        }
        block ??= TerminalCommandBlocks.LastCompletedBlock(xt);
        if (block is null)
        {
            Notice(Localization.Strings.T("CommandBlock.NoPrevious"));
            return;
        }
        var dialog = new FormDialog(Localization.Strings.T("CommandBlock.ViewerTitle"), 760);
        var search = dialog.Add(new AtomUI.Desktop.Controls.LineEdit
        {
            PlaceholderText = Localization.Strings.T("CommandBlock.ViewerSearch"),
            IsClearButtonEnabled = true
        });
        var text = block.OutputText.Length > 0 ? block.OutputText : block.CommandText;
        var editor = dialog.Add(new TextBox
        {
            Text = text,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = Avalonia.Media.TextWrapping.NoWrap,
            MinHeight = 320,
            MaxHeight = 480
        });
        var status = dialog.Add(new TextBlock
        {
            Classes = { "secondary", "status" },
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Text = string.IsNullOrEmpty(block.CommandText) ? "" : Localization.Strings.F("CommandBlock.ViewerCommand", block.CommandText)
        });
        search.TextChanged += (_, _) =>
        {
            var query = search.Text ?? "";
            if (query.Length == 0) { status.Text = string.IsNullOrEmpty(block.CommandText) ? "" : Localization.Strings.F("CommandBlock.ViewerCommand", block.CommandText); return; }
            var index = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            status.Text = index >= 0
                ? Localization.Strings.F("CommandBlock.ViewerFound", query)
                : Localization.Strings.F("CommandBlock.ViewerNotFound", query);
            if (index >= 0 && editor is TextBox box)
            {
                box.SelectionStart = index;
                box.SelectionEnd = index + query.Length;
            }
        };
        dialog.Actions(() => Task.CompletedTask, Localization.Strings.T("Dialog.Close"));
        await dialog.ShowDialog<bool>(this);
        FocusActiveTerminal();
    }

    internal async Task ExplainLastErrorAsync(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(_settings.ErrorExplainCommand))
        {
            Notice(() => Localization.Strings.T("ErrorExplain.NotConfigured"), true);
            return;
        }
        var session = _sessions.FirstOrDefault(s => s.Id == sessionId);
        if (session is null) return;
        var exitCode = session.LastCommandExitCode ?? 1;
        string output;
        try { output = await _client.ReadAsync(sessionId, 80); }
        catch (Exception ex)
        {
            Notice(() => Localization.Strings.F("ErrorExplain.Failed", ex.Message), true);
            return;
        }
        if (string.IsNullOrWhiteSpace(output))
        {
            Notice(Localization.Strings.T("ErrorExplain.Empty"));
            return;
        }
        var prompt = Localization.Strings.F("ErrorExplain.Prompt", exitCode, SecretRedactor.Redact(output));
        Notice(Localization.Strings.T("ErrorExplain.Running"));
        string reply;
        try
        {
            reply = await ErrorExplainService.RunAsync(_settings.ErrorExplainCommand, prompt, session.WorkingDirectory, _windowClosedCts.Token);
        }
        catch (Exception ex)
        {
            Notice(() => Localization.Strings.F("ErrorExplain.Failed", ex.Message), true);
            return;
        }
        // Show the exact command that would be filled in, apart from any explanation the tool added.
        var suggestion = AiCommandService.ParseSuggestion(reply);
        var command = TerminalPasteGuard.ToSingleLine(suggestion.Command);
        if (command.Length == 0)
        {
            Notice(Localization.Strings.T("ErrorExplain.EmptyResult"));
            return;
        }
        var suggestionText = suggestion.Explanation.Length == 0 ? command : command + "\n" + suggestion.Explanation;
        if (suggestionText.Length > 500) suggestionText = suggestionText[..500] + "…";
        Notice(() => Localization.Strings.F("ErrorExplain.Suggestion", suggestionText), () => Localization.Strings.T("ErrorExplain.Fill"),
            () => FillAiCommandAsync(sessionId, command), persist: true);
    }

    private void OpenTerminalAiCommand()
    {
        if (Session is not { } session || !_terminals.TryGetValue(session.Id, out var terminal))
        {
            Notice(Localization.Strings.T("Notice.NoActiveSession"));
            return;
        }
        TryFind<Controls.TerminalFindBar>("TerminalFindBarControl")?.Close(restoreFocus: false);
        CloseCoveringSidePanels();
        var targetSessionId = session.Id;
        var bar = C<Controls.AiCommandBar>("AiCommandBarControl");
        bar.GenerateAsync = (request, token) => GenerateAiCommandAsync(session, request, token);
        bar.FillCommand = command => FillAiCommandAsync(targetSessionId, command);
        bar.OpenSettings = OpenSettingsForAiCommand;
        bar.LifetimeToken = _windowClosedCts.Token;
        bar.Open(terminal, FocusActiveTerminal, DisplayPaneTitle(session));
    }

    private async Task<AiCommandResult> GenerateAiCommandAsync(SessionInfo session, string userRequest, CancellationToken cancellationToken)
    {
        var shell = AiCommandService.DescribeShell(session.Executable, session.Arguments, session.OscTitle, session.RemoteDirectory is not null);
        var workingDirectory = string.IsNullOrWhiteSpace(session.RemoteDirectory) ? session.WorkingDirectory : session.RemoteDirectory!;
        var language = Localization.Strings.Resolve(_settings.Language);
        var context = new AiCommandPromptContext(userRequest, AiCommandService.CurrentOperatingSystemName(), shell, workingDirectory, language);
        return await _aiCommandService.GenerateAsync(_settings, context, cancellationToken);
    }

    private async Task FillAiCommandAsync(string sessionId, string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return;
        if (!_terminals.ContainsKey(sessionId))
        {
            Notice(Localization.Strings.T("Notice.NoActiveSession"));
            return;
        }
        // Write only a single-line command without Enter, so the user reviews it before running.
        var text = TerminalPasteGuard.ToSingleLine(command);
        if (text.Length == 0) return;
        await _client.WriteInputAsync(sessionId, Encoding.UTF8.GetBytes(text));
        if (PaneLayout.SessionIds(_layout.Panes).Contains(sessionId))
        {
            await FocusPaneAsync(sessionId);
        }
        else if (_sessions.FirstOrDefault(s => s.Id == sessionId) is { } target)
        {
            await JumpToSessionAsync(target);
        }
    }

    private void OpenSettingsForAiCommand()
    {
        C<Controls.AiCommandBar>("AiCommandBarControl").Close(restoreFocus: false);
        _ = Guard(async () =>
        {
            await CreateSettingsDialog(initialTab: 2).ShowDialog<bool>(this);
            FocusActiveTerminal();
        });
    }
}
