using Avalonia.Input;
using TermFold.Data;
using TermFold.Desktop;

namespace TermFold.Tests;

public sealed class CommandBlockTests
{
    private static CommandBlockLine L(string text, bool prompt = false, bool command = false, int column = 0,
        bool executed = false, bool finished = false, int? exit = null) =>
        new(text, prompt, command, column, executed, finished, exit);

    [Fact]
    public void Splits_multiple_command_blocks_at_prompt_marks()
    {
        var lines = new[]
        {
            L("PS C:\\repo> dir", prompt: true, command: true, column: 12, executed: true),
            L("a.txt"),
            L("b.txt"),
            L("", finished: true, exit: 0),
            L("PS C:\\repo> echo hi", prompt: true, command: true, column: 12, executed: true),
            L("hi", finished: true, exit: 0),
            L("PS C:\\repo> ", prompt: true, command: true, column: 12)
        };
        var blocks = CommandBlockExtractor.ExtractAll(lines);
        Assert.Equal(2, blocks.Count);
        Assert.Equal(0, blocks[0].PromptRow);
        Assert.Equal(1, blocks[0].OutputStartRow);
        Assert.Equal(2, blocks[0].OutputEndRow);
        Assert.Equal("dir", blocks[0].CommandText);
        Assert.Equal("a.txt\nb.txt", blocks[0].OutputText);
        Assert.Equal(0, blocks[0].ExitCode);
        Assert.Equal(4, blocks[1].PromptRow);
        Assert.Equal("echo hi", blocks[1].CommandText);
        Assert.Equal("hi", blocks[1].OutputText);
    }

    [Fact]
    public void Single_line_command_without_output_has_empty_output_and_rows()
    {
        var lines = new[]
        {
            L("$ pwd", prompt: true, command: true, column: 2, executed: true),
            L("$ ", prompt: true)
        };
        var block = CommandBlockExtractor.FindMostRecentCompleted(lines);
        Assert.NotNull(block);
        Assert.Equal("pwd", block!.CommandText);
        Assert.Equal("", block.OutputText);
        Assert.True(block.OutputEndRow < block.OutputStartRow);
        Assert.Equal(0, block.OutputLineCount);
    }

    [Fact]
    public void Extracts_multiline_output_stripping_trailing_blank_lines_and_control_characters()
    {
        var lines = new[]
        {
            L("user@host:~$ printf hi", prompt: true, command: true, column: 13, executed: true),
            L("line one"),
            L(""),
            L("line \u001b[31mtwo\u001b[0m   "),
            L("   "),
            L("", finished: true, exit: 2),
            L("user@host:~$ ", prompt: true)
        };
        var blocks = CommandBlockExtractor.ExtractAll(lines);
        Assert.Single(blocks);
        Assert.Equal("printf hi", blocks[0].CommandText);
        Assert.Equal("line one\n\nline two", blocks[0].OutputText);
        Assert.Equal(2, blocks[0].ExitCode);
    }

    [Fact]
    public void Falls_back_to_most_recent_command_block_when_row_has_no_marks()
    {
        var lines = new[]
        {
            L("$ first", prompt: true, command: true, column: 2, executed: true),
            L("one", finished: true, exit: 0),
            L("$ second", prompt: true, command: true, column: 2, executed: true),
            L("two", finished: true, exit: 0),
            L("$ ", prompt: true),
            L("unmarked shell row"),
            L("another unmarked row")
        };
        var block = CommandBlockExtractor.FindAtOrNearest(lines, 5);
        Assert.NotNull(block);
        Assert.Equal("second", block!.CommandText);
        Assert.Equal("two", block.OutputText);
        var byRow = CommandBlockExtractor.FindAtOrNearest(lines, 1);
        Assert.Equal("first", byRow!.CommandText);
    }

    [Fact]
    public void Strips_common_prompt_prefixes_when_command_column_is_unknown()
    {
        Assert.Equal("ls -la", CommandBlockExtractor.StripPromptPrefix("user@host:~$ ls -la"));
        Assert.Equal("dir", CommandBlockExtractor.StripPromptPrefix("PS C:\\repo> dir"));
        Assert.Equal("git status", CommandBlockExtractor.StripPromptPrefix("❯ git status"));
        var block = CommandBlockExtractor.FindMostRecentCompleted(new[]
        {
            L("user@host:~$ echo ok", prompt: true, command: true, executed: true),
            L("ok", finished: true, exit: 0)
        });
        Assert.Equal("echo ok", block!.CommandText);
    }

    [Fact]
    public void Copy_last_command_output_shortcut_defaults_to_ctrl_shift_o()
    {
        var command = ShortcutMap.Commands.Single(c => c.Id == "Terminal.CopyLastCommandOutput");
        Assert.Contains(new KeyChord(Key.O, KeyModifiers.Control | KeyModifiers.Shift), command.DefaultChords);
    }
}
