using XTerm.Common;

namespace TermFold.Desktop;

/// <summary>Finds the latest OSC 133 command block in the terminal buffer.</summary>
internal static class TerminalCommandBlock
{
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
