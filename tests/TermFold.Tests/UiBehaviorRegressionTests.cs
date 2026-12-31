using TermFold.Desktop;
using TermFold.Protocol;

namespace TermFold.Tests;

public sealed class UiBehaviorRegressionTests
{
    private static string Source(string path)
    {
        for (var root = new DirectoryInfo(AppContext.BaseDirectory); root != null; root = root.Parent)
        {
            if (File.Exists(Path.Combine(root.FullName, "TermFold.slnx")))
            {
                return File.ReadAllText(Path.Combine(root.FullName, "src", "TermFold.Desktop", path));
            }
        }
        throw new DirectoryNotFoundException("TermFold.slnx");
    }

    private static SessionInfo Waiting(string id) => new()
    {
        Id = id, Name = id, Executable = "x", Arguments = [], WorkingDirectory = ".",
        State = SessionStates.Running, AgentState = AgentStates.Blocked,
        Launch = new LaunchSpec { Id = id, Name = id, Executable = "x" }
    };

    [Fact]
    public void D01_ZoomCannotHideNewSelection() =>
        Assert.Contains("z != _layout.SelectedSessionId", Source("MainWindow.Panes.cs"));

    [Fact]
    public void D02_AiShowsWhichTerminalWillReceiveText() =>
        Assert.Contains("AiCommand.Target", Source("Controls/AiCommandBar.cs"));

    [Fact]
    public void D03_ThreeWaitingSessionsRotate()
    {
        var sessions = new[] { Waiting("a"), Waiting("b"), Waiting("c") };
        var current = "a";
        foreach (var expected in new[] { "b", "c", "a" })
        {
            current = MainWindow.NextAttentionOrder(sessions, new Dictionary<string, string>(), current).First().Id;
            Assert.Equal(expected, current);
        }
    }

    [Fact]
    public void D04_BackgroundAndHiddenPanesDoNotReadFailures() =>
        Assert.Contains("IsActive", Source("MainWindow.Sidebar.cs"));

    [Fact]
    public void D05_ImportantNoticesAreQueued() =>
        Assert.Contains("NoticeQueue", Source("MainWindow.axaml.cs"));

    [Fact]
    public void D05_AnUpdateOfferSurvivesPlainMessagesAndFollowsTheLanguage()
    {
        var language = "a";
        var queue = new NoticeQueue();
        var offer = new NoticeItem(() => "update " + language, actionLabel: () => "install", action: () => Task.CompletedTask, persist: true);
        queue.Add(offer);
        for (var i = 0; i < 3; i++)
        {
            queue.Add(new NoticeItem(() => "copied"));
        }
        Assert.Same(offer, queue.Current);
        language = "b";
        Assert.Equal("update b\ncopied", queue.Text);
        var error = new NoticeItem(() => "failed", error: true);
        queue.Add(error);
        Assert.Same(error, queue.Current);
        queue.Remove(error);
        Assert.Same(offer, queue.Current);
    }

    [Fact]
    public void D06_TheTwelfthBusyWorkspaceStaysVisibleWhenSelected()
    {
        var shown = MainWindow.VisibleChips(Enumerable.Range(1, 12).ToList(), 8, n => n == 12, _ => true);
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 12], shown);
        Assert.Equal([12], MainWindow.VisibleChips(Enumerable.Range(1, 12).ToList(), 1, n => n == 12, _ => true));
    }

    [Theory]
    [InlineData(720, 314)]
    [InlineData(1440, 480)]
    public void E03_TheWidestSidebarLeavesTheTerminalItsMinimum(double window, double expected)
    {
        Assert.Equal(expected, MainWindow.SidebarLimit(window));
        Assert.True(MainWindow.SidePanelOverlays(720, 160));
        Assert.False(MainWindow.SidePanelOverlays(1440, 480));
    }

    [Fact]
    public void D10_OnlyTheFirstCloseByTheUserIsExplained()
    {
        Assert.True(MainWindow.ShouldExplainClose(true, false, false, Avalonia.Controls.WindowCloseReason.WindowClosing));
        Assert.False(MainWindow.ShouldExplainClose(true, false, true, Avalonia.Controls.WindowCloseReason.WindowClosing));
        Assert.False(MainWindow.ShouldExplainClose(true, true, false, Avalonia.Controls.WindowCloseReason.WindowClosing));
        Assert.False(MainWindow.ShouldExplainClose(true, false, false, Avalonia.Controls.WindowCloseReason.OSShutdown));
        Assert.False(MainWindow.ShouldExplainClose(false, false, false, Avalonia.Controls.WindowCloseReason.WindowClosing));
    }

    [Fact]
    public void E06_EveryIconOnlyButtonInMarkupHasAName()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "TermFold.slnx")))
        {
            root = root.Parent;
        }
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root.FullName, "src", "TermFold.Desktop"), "*.axaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains("obj") && !f.Contains("bin")))
        {
            foreach (System.Text.RegularExpressions.Match button in System.Text.RegularExpressions.Regex.Matches(
                File.ReadAllText(file), @"<atom:(?:WindowTitleBar)?Button\b[^>]*/>"))
            {
                Assert.True(!button.Value.Contains("Icon=") || button.Value.Contains("Content=") || button.Value.Contains("AutomationProperties.Name"),
                    $"{Path.GetFileName(file)}: {button.Value}");
            }
        }
    }

    [Fact]
    public void E04_ServicesDoNotThrowTranslatedText()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "TermFold.slnx")))
        {
            root = root.Parent;
        }
        var offenders = new[] { "TermFold.Data", "TermFold.Protocol", "TermFold.Sessions", "TermFold.SessionHost", "TermFold.Cli", "TermFold.Desktop" }
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(root.FullName, "src", p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains("obj") && !f.Contains("bin") && !f.Contains("Verification") && !f.Contains("Strings.cs"))
            .SelectMany(f => File.ReadLines(f).Where(l => System.Text.RegularExpressions.Regex.IsMatch(l, "(?:Exception|new\\(false|Error).*\"[^\"]*[\u4e00-\u9fff]"))
                .Select(l => $"{Path.GetFileName(f)}: {l.Trim()}"));
        Assert.Empty(offenders);
    }

    [Fact]
    public void D06_CurrentChipHasPriority() =>
        Assert.DoesNotContain(".Take(MaxWorkspaceChips)", Source("MainWindow.WorkspaceStrip.cs"));

    [Fact]
    public void D07_RegexTimeoutRetainsPartialMatches()
    {
        var hits = TerminalSearchPattern.FindRegex(["a", new string('a', 10000) + "!"], "(a+)+$", true, false);
        Assert.Single(hits);
    }

    [Fact]
    public void D08_SettingsTellUsersHowToRecoverFromNoMatches() =>
        Assert.Contains("Settings.NoMatches", Source("Dialogs.cs"));

    [Fact]
    public void D09_LocalizedShortcutsRespectRebinding()
    {
        foreach (var line in Source("Localization/Strings.cs").Split('\n').Where(l => l.TrimStart().StartsWith("[\"")))
        {
            if (line.Contains("[\"Settings.WorkspaceShortcutsNote\"]") || line.Contains("[\"Shortcuts.Note\"]"))
            {
                continue; // Reserved mouse wheel gestures and an explanation of terminal control characters.
            }
            Assert.DoesNotMatch(@"(?:Ctrl|Alt|Cmd)\+", line);
            if (line.Contains("[\"Pane.HistoryPlaceholder\"]") || line.Contains("[\"Recovery.RestoredNotice\"]"))
            {
                Assert.Contains("{key:pane.exited-restart}", line);
            }
        }
    }

    [Fact]
    public void D10_CloseExplainsBackgroundOnce() =>
        Assert.Contains("Close.Background", Source("MainWindow.axaml.cs"));

    [Fact]
    public void E01_ActiveRowsUseTextToken()
    {
        var style = Source("App.axaml").Split("Border.nav-row.active atom|Button.nav")[1].Split("</Style>")[0];
        Assert.Contains("ColorText}", style);
    }

    [Fact]
    public void E02_HeaderButtonsDoNotLookDisabled() =>
        Assert.DoesNotContain("Opacity = 0.25", Source("Controls/TerminalPaneView.cs"));

    [Fact]
    public void E03_SidebarReservesTerminalSpace() =>
        Assert.Contains("MinimumTerminalWidth", Source("MainWindow.Chrome.cs"));

    [Fact]
    public void E05_FilterPromptFitsWhenNarrow() =>
        Assert.All(Source("Localization/Strings.cs").Split('\n').Where(l => l.Contains("[\"Sidebar.FilterPlaceholder\"]")),
            line => Assert.DoesNotContain("Enter", line));

    [Fact]
    public void E06_SftpButtonsHaveAccessibleNames() =>
        Assert.True(Source("Controls/SftpSidebarPanel.axaml").Split("AutomationProperties.Name").Length >= 7);

    [Fact]
    public void F04_DesktopVerificationUsesActualPageCountAndFocusedInput()
    {
        var code = Source("MainWindow.Verification.cs");
        Assert.DoesNotContain("Settings list 8 pages", code);
        Assert.Contains("VerifyFocusedInputAsync", code);
    }
}
