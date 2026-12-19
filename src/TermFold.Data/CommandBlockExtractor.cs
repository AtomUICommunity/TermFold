using System.Text;
using System.Text.RegularExpressions;

namespace TermFold.Data;

/// <summary>One command started at an OSC 133 prompt and the output it produced.</summary>
public sealed record TerminalCommandBlock(
    int PromptRow,
    int OutputStartRow,
    int OutputEndRow,
    int? ExitCode,
    string CommandText,
    string OutputText)
{
    /// <summary>Number of output lines a copy notice reports.</summary>
    public int OutputLineCount => string.IsNullOrEmpty(OutputText) ? 0 : OutputText.Split('\n').Length;
}

/// <summary>
/// A terminal row reduced to the facts the extractor needs. XTerm exposes the same data as
/// <c>BufferLine.Marks</c>; keeping this record free of XTerm types makes block extraction testable
/// without a PTY or a live terminal control.
/// </summary>
public sealed record CommandBlockLine(
    string Text,
    bool PromptStart = false,
    bool CommandStart = false,
    int CommandStartColumn = 0,
    bool CommandExecuted = false,
    bool CommandFinished = false,
    int? ExitCode = null);

/// <summary>
/// Splits an OSC 133 marked terminal buffer into command blocks and extracts the exact text of a
/// command and its output. Pure and stateless: callers pass the rows they want scanned.
/// </summary>
public static class CommandBlockExtractor
{
    private static readonly Regex PromptPrefix = new(
        @"^(?:(?:PS\s+)?[A-Za-z]:\\[^>]*>|[\w.-]+@[\w.-]+:[^$#%]*[$#%]|\[[^\]]+\]\s*[$#%]?|[^\s$#%]{1,40}[$#%]|[❯➜]\s*)\s*",
        RegexOptions.CultureInvariant);
    private static readonly Regex Ansi = new(@"\x1B(?:[@-Z\\-_]|\[[0-?]*[ -/]*[@-~]|\][^\x07]*(?:\x07|\x1B\\)?)", RegexOptions.CultureInvariant);

    /// <summary>Removes common shell prompt prefixes when the OSC 133 B mark's column is unknown.</summary>
    public static string StripPromptPrefix(string promptLine)
    {
        if (string.IsNullOrEmpty(promptLine)) return "";
        var text = promptLine.TrimStart();
        var match = PromptPrefix.Match(text);
        return match.Success && match.Length < text.Length ? text[match.Length..].TrimStart() : text.Trim();
    }

    /// <summary>Removes ANSI escape sequences and other non-printing control characters.</summary>
    public static string CleanLine(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var cleaned = Ansi.Replace(text, "");
        var builder = new StringBuilder(cleaned.Length);
        foreach (var ch in cleaned)
        {
            if (ch == '\t') builder.Append(' ');
            else if (!char.IsControl(ch)) builder.Append(ch);
        }
        return builder.ToString().TrimEnd();
    }

    public static IReadOnlyList<TerminalCommandBlock> ExtractAll(IReadOnlyList<CommandBlockLine> lines)
    {
        var blocks = new List<TerminalCommandBlock>();
        if (lines.Count == 0) return blocks;

        var executedRows = new List<int>();
        for (var i = 0; i < lines.Count; i++)
        {
            // A single row may carry C and D when a command produced no output; mark it once.
            if (lines[i].CommandExecuted) executedRows.Add(i);
        }
        if (executedRows.Count == 0) return blocks;

        for (var index = 0; index < executedRows.Count; index++)
        {
            var executed = executedRows[index];
            var prompt = executed;
            var commandColumn = 0;
            for (var row = executed; row >= 0; row--)
            {
                var line = lines[row];
                if (line.CommandStart || line.PromptStart)
                {
                    prompt = row;
                    if (line.CommandStart) commandColumn = Math.Max(0, line.CommandStartColumn);
                    else
                    {
                        for (var scan = row; scan <= executed; scan++)
                        {
                            if (lines[scan].CommandStart)
                            {
                                commandColumn = Math.Max(0, lines[scan].CommandStartColumn);
                                break;
                            }
                        }
                    }
                    break;
                }
            }
            if (commandColumn == 0)
            {
                for (var scan = prompt; scan <= executed; scan++)
                {
                    if (lines[scan].CommandStart)
                    {
                        commandColumn = Math.Max(0, lines[scan].CommandStartColumn);
                        break;
                    }
                }
            }

            var nextPrompt = lines.Count;
            for (var row = executed + 1; row < lines.Count; row++)
            {
                if (!lines[row].PromptStart) continue;
                nextPrompt = row;
                break;
            }
            var endInclusive = nextPrompt - 1;

            var commandLines = new List<string>();
            for (var row = prompt; row <= executed && row < lines.Count; row++)
            {
                var text = CleanLine(lines[row].Text);
                if (row == prompt)
                {
                    if (commandColumn > 0 && commandColumn <= text.Length)
                        text = text[commandColumn..];
                    else if (commandColumn == 0)
                        text = StripPromptPrefix(text);
                }
                commandLines.Add(text);
            }
            while (commandLines.Count > 0 && string.IsNullOrWhiteSpace(commandLines[^1]))
                commandLines.RemoveAt(commandLines.Count - 1);
            var command = string.Join("\n", commandLines).Trim();

            int? exitCode = null;
            var finishLimit = Math.Min(lines.Count - 1, nextPrompt);
            for (var row = executed; row <= finishLimit; row++)
            {
                if (lines[row].CommandFinished)
                {
                    if (lines[row].ExitCode is { } code) { exitCode = code; break; }
                    exitCode ??= null;
                }
            }

            var outputStart = executed + 1;
            var outputEnd = endInclusive;
            while (outputEnd >= outputStart && string.IsNullOrWhiteSpace(CleanLine(lines[outputEnd].Text)))
                outputEnd--;
            var output = new List<string>();
            for (var row = outputStart; row <= outputEnd; row++)
                output.Add(CleanLine(lines[row].Text));
            while (output.Count > 0 && string.IsNullOrWhiteSpace(output[^1]))
                output.RemoveAt(output.Count - 1);

            blocks.Add(new TerminalCommandBlock(
                prompt,
                outputStart,
                outputEnd,
                exitCode,
                command,
                string.Join("\n", output)));
        }
        return blocks;
    }

    /// <summary>
    /// The block under <paramref name="row"/>, or the most recent completed block when that row is
    /// not inside an OSC 133 block (for example a shell that emitted no marks).
    /// </summary>
    public static TerminalCommandBlock? FindAtOrNearest(IReadOnlyList<CommandBlockLine> lines, int? row)
    {
        var blocks = ExtractAll(lines);
        if (blocks.Count == 0) return null;
        if (row is { } target)
        {
            for (var i = 0; i < blocks.Count; i++)
            {
                var block = blocks[i];
                var nextStart = i + 1 < blocks.Count ? blocks[i + 1].PromptRow : int.MaxValue;
                if (target >= block.PromptRow && target < nextStart) return block;
            }
            var above = blocks.LastOrDefault(b => b.PromptRow <= target);
            return above ?? blocks[^1];
        }
        return FindMostRecentCompleted(blocks) ?? blocks[^1];
    }

    public static TerminalCommandBlock? FindMostRecentCompleted(IReadOnlyList<TerminalCommandBlock> blocks)
    {
        for (var i = blocks.Count - 1; i >= 0; i--)
            if (blocks[i].ExitCode is not null) return blocks[i];
        return blocks.Count > 0 ? blocks[^1] : null;
    }

    public static TerminalCommandBlock? FindMostRecentCompleted(IReadOnlyList<CommandBlockLine> lines) =>
        FindMostRecentCompleted(ExtractAll(lines));
}
