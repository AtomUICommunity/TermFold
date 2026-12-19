using TermFold.Data;
using XTerm.Common;

namespace TermFold.Desktop;

/// <summary>Adapts XTerm's OSC 133 marked buffer lines to <see cref="CommandBlockExtractor"/>.</summary>
internal static class TerminalCommandBlocks
{
    public static IReadOnlyList<CommandBlockLine> ReadLines(XTerm.Terminal? terminal)
    {
        if (terminal is null) return [];
        try
        {
            var lines = terminal.Buffer.Lines;
            var result = new List<CommandBlockLine>(lines.Length);
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                if (line is null)
                {
                    result.Add(new CommandBlockLine(""));
                    continue;
                }
                var text = line.TranslateToString(trimRight: true) ?? "";
                bool prompt = false, commandStart = false, executed = false, finished = false;
                var column = 0;
                int? exitCode = null;
                if (line.HasMarks)
                {
                    foreach (var mark in line.Marks)
                    {
                        switch (mark.Kind)
                        {
                            case ShellIntegrationMark.PromptStart: prompt = true; break;
                            case ShellIntegrationMark.CommandStart:
                                commandStart = true;
                                if (mark.Column > column) column = mark.Column;
                                break;
                            case ShellIntegrationMark.CommandExecuted: executed = true; break;
                            case ShellIntegrationMark.CommandFinished:
                                finished = true;
                                if (mark.ExitCode is { } code) exitCode = code;
                                break;
                        }
                    }
                }
                result.Add(new CommandBlockLine(text, prompt, commandStart, column, executed, finished, exitCode));
            }
            return result;
        }
        catch { return []; }
    }

    public static IReadOnlyList<TerminalCommandBlock> AllBlocks(XTerm.Terminal? terminal) =>
        CommandBlockExtractor.ExtractAll(ReadLines(terminal));

    public static TerminalCommandBlock? BlockAt(XTerm.Terminal? terminal, int? row = null) =>
        CommandBlockExtractor.FindAtOrNearest(ReadLines(terminal), row);

    public static TerminalCommandBlock? LastCompletedBlock(XTerm.Terminal? terminal)
    {
        var blocks = AllBlocks(terminal);
        return CommandBlockExtractor.FindMostRecentCompleted(blocks) ?? (blocks.Count > 0 ? blocks[^1] : null);
    }

    public static int? LastExecutedRow(XTerm.Terminal? terminal)
    {
        if (terminal is null) return null;
        try
        {
            var lines = terminal.Buffer.Lines;
            for (var row = lines.Length - 1; row >= 0; row--)
            {
                var line = lines[row];
                if (line?.HasMarks == true && line.Marks.Any(mark => mark.Kind == ShellIntegrationMark.CommandExecuted))
                    return row;
            }
        }
        catch { }
        return null;
    }

    public static string? LastCommandText(XTerm.Terminal? terminal)
    {
        var block = BlockAt(terminal);
        if (!string.IsNullOrEmpty(block?.CommandText)) return block.CommandText;
        var executed = LastExecutedRow(terminal);
        if (terminal is null || executed is null) return null;
        try
        {
            var lines = terminal.Buffer.Lines;
            var startRow = -1;
            var startColumn = 0;
            for (var row = executed.Value; row >= 0 && startRow < 0; row--)
            {
                var line = lines[row];
                if (line?.HasMarks != true) continue;
                foreach (var mark in line.Marks)
                {
                    if (mark.Kind is ShellIntegrationMark.CommandStart or ShellIntegrationMark.PromptStart)
                    {
                        startRow = row;
                        startColumn = mark.Kind == ShellIntegrationMark.CommandStart ? mark.Column : 0;
                        break;
                    }
                }
                if (startRow >= 0) break;
            }
            if (startRow < 0) startRow = executed.Value;
            var parts = new List<string>();
            for (var row = startRow; row <= executed.Value && row < lines.Length; row++)
            {
                var text = lines[row]?.TranslateToString(trimRight: true) ?? "";
                if (row == startRow && startColumn > 0 && startColumn < text.Length) text = text[startColumn..];
                parts.Add(text);
            }
            while (parts.Count > 0 && string.IsNullOrWhiteSpace(parts[^1])) parts.RemoveAt(parts.Count - 1);
            var result = string.Join("\n", parts).Trim();
            return result.Length == 0 ? null : result;
        }
        catch { return null; }
    }
}
