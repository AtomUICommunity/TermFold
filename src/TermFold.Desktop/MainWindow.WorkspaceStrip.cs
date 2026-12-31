using AtomUI.Theme.Resources;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using TermFold.Data;
using TermFold.Protocol;
using AButton = AtomUI.Desktop.Controls.Button;
using AButtonType = AtomUI.Desktop.Controls.ButtonType;

namespace TermFold.Desktop;

/// <summary>
/// The status bar's workspace chips: one per workspace of the project with the state of its terminals, so a
/// full-screen window without the sidebar still shows which workspace finished or waits, as a tab strip does.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>More chips than this keep the current one and the ones with news; the rest fold into "+N".</summary>
    private const int MaxWorkspaceChips = 8;

    private string _workspaceStripKey = "";

    private enum WorkspaceActivity { Idle, Working, Done, Blocked, Message, Failed }

    private bool WorkspaceStripShown => _settings.WorkspaceStrip switch
    {
        WorkspaceStripModes.Always => true,
        WorkspaceStripModes.Never => false,
        _ => _settings.SidebarCollapsed
    };

    /// <summary>What a workspace's terminals are doing, the most urgent first.</summary>
    private WorkspaceActivity ActivityOf(WorkspacePaneState workspace)
    {
        var root = workspace.Id == _layout.SelectedWorkspaceId ? _layout.Panes ?? workspace.Panes : workspace.Panes;
        var ids = PaneLayout.SessionIds(root).ToHashSet(StringComparer.Ordinal);
        var sessions = _sessions.Where(s => ids.Contains(s.Id)).ToList();
        if (sessions.Any(s => s.AgentState == AgentStates.Blocked) || ids.Any(id => _unreadSessions.GetValueOrDefault(id) == AgentStates.Blocked))
        {
            return WorkspaceActivity.Blocked;
        }
        if (ids.Any(id => _unreadSessions.GetValueOrDefault(id) == "failed")) return WorkspaceActivity.Failed;
        if (ids.Any(id => _unreadSessions.GetValueOrDefault(id) == "message")) return WorkspaceActivity.Message;
        if (ids.Any(_unreadSessions.ContainsKey))
        {
            return WorkspaceActivity.Done;
        }
        return sessions.Any(s => s.AgentState == AgentStates.Working) ? WorkspaceActivity.Working : WorkspaceActivity.Idle;
    }

    private static Color ActivityColor(WorkspaceActivity activity) => activity switch
    {
        WorkspaceActivity.Blocked => Color.Parse("#F59E0B"),
        WorkspaceActivity.Failed => Color.Parse("#EF4444"),
        WorkspaceActivity.Message => Color.Parse("#3B82F6"),
        WorkspaceActivity.Done => Color.Parse("#22C55E"),
        WorkspaceActivity.Working => Color.Parse("#3B82F6"),
        _ => Color.Parse("#6B7280")
    };

    private static double WorkspaceStripWidth(double window) => Math.Max(150, window - 720);

    /// <summary>All entries when they fit, else the current one first and then the ones with news, in their order.</summary>
    internal static List<T> VisibleChips<T>(IReadOnlyList<T> entries, int limit, Func<T, bool> current, Func<T, bool> news)
    {
        if (entries.Count <= limit)
        {
            return entries.ToList();
        }
        var kept = entries.Select((entry, index) => (entry, index)).Where(e => current(e.entry) || news(e.entry))
            .OrderByDescending(e => current(e.entry)).ThenBy(e => e.index).Take(limit);
        return kept.OrderBy(e => e.index).Select(e => e.entry).ToList();
    }

    private void RenderWorkspaceStrip()
    {
        if (TryFind<StackPanel>("WorkspaceStrip") is not { } strip)
        {
            return;
        }
        var workspaces = _layout.WorkspaceTabs.Where(w => w.ProjectId == _layout.SelectedProjectId).ToList();
        if (!WorkspaceStripShown || workspaces.Count == 0)
        {
            strip.IsVisible = false;
            strip.Children.Clear();
            _workspaceStripKey = "";
            return;
        }
        var entries = workspaces.Select((w, i) => (Workspace: w, Index: i, Activity: ActivityOf(w), Current: w.Id == _layout.SelectedWorkspaceId)).ToList();
        // A chip needs about 100 px; one that would be cut off is folded instead.
        var limit = Math.Clamp((int)(strip.MaxWidth / 100), 1, MaxWorkspaceChips);
        var shown = VisibleChips(entries, limit, e => e.Current, e => e.Activity != WorkspaceActivity.Idle);
        var hidden = entries.Count - shown.Count;
        // Rebuilt only when something it shows changed: refreshes run on every session update.
        var key = string.Join("|", shown.Select(e => $"{e.Workspace.Id}:{e.Workspace.Name}:{e.Activity}:{e.Current}")) + "|" + hidden;
        strip.IsVisible = true;
        if (key == _workspaceStripKey)
        {
            return;
        }
        _workspaceStripKey = key;
        strip.Children.Clear();
        foreach (var entry in shown)
        {
            strip.Children.Add(BuildWorkspaceChip(entry.Workspace, entry.Index, entry.Activity, entry.Current));
        }
        if (hidden > 0)
        {
            var more = new AButton
            {
                Content = Localization.Strings.F("Strip.More", hidden),
                ButtonType = AButtonType.Text,
                SizeType = AtomUI.CustomizableSizeType.Small
            };
            var folded = entries.Where(e => !shown.Contains(e)).Select(e => e.Workspace.Name);
            ToolTip.SetTip(more, Localization.Strings.F("Strip.MoreTip", ShortcutMap.Hint(_shortcuts, "workspace.next")) + "\n" + string.Join("\n", folded));
            more.Click += (_, _) => _ = Guard(() => CycleSessionAsync(true));
            strip.Children.Add(more);
        }
    }

    private AButton BuildWorkspaceChip(WorkspacePaneState workspace, int index, WorkspaceActivity activity, bool current)
    {
        var dot = new Ellipse { Width = 7, Height = 7, Fill = new SolidColorBrush(ActivityColor(activity)), VerticalAlignment = VerticalAlignment.Center };
        if (activity is WorkspaceActivity.Blocked or WorkspaceActivity.Done or WorkspaceActivity.Message or WorkspaceActivity.Failed)
        {
            Motion.PulseBriefly(dot, true);
        }
        var name = new TextBlock
        {
            Text = workspace.Name,
            MaxWidth = 140,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = current ? FontWeight.SemiBold : FontWeight.Normal
        };
        if (current)
        {
            name.Foreground = ThemeTokens.Brush(this, SharedTokenKey.ColorPrimary, Colors.DodgerBlue);
        }
        var chip = new AButton
        {
            ButtonType = AButtonType.Text,
            SizeType = AtomUI.CustomizableSizeType.Small,
            Padding = new Thickness(6, 0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { dot, name } }
        };
        var tip = workspace.Name + "  ·  " + Localization.Strings.T("Strip.Activity." + activity);
        if (index < 8)
        {
            tip += "\n" + Localization.Strings.F("Strip.KeyTip", ShortcutMap.Hint(_shortcuts, $"workspace.go-{index + 1}"));
        }
        ToolTip.SetTip(chip, tip);
        Avalonia.Automation.AutomationProperties.SetName(chip, tip);
        chip.Click += (_, _) => _ = Guard(() => SelectWorkspaceAsync(workspace));
        return chip;
    }

    /// <summary>
    /// While the window is in front the system notification stays quiet, and without the sidebar nothing else
    /// told the user that another workspace finished: a notice with a button that goes there does.
    /// </summary>
    private void NoticeBackgroundWorkspace(SessionInfo session, bool needsYou)
    {
        if (Program.VerifyMode || !IsVisible || !IsActive || !_settings.InAppWorkspaceNotices)
        {
            return;
        }
        if (PaneLayout.SessionIds(_layout.Panes).Contains(session.Id))
        {
            return;
        }
        var workspace = _layout.WorkspaceTabs.FirstOrDefault(w => PaneLayout.SessionIds(w.Panes).Contains(session.Id));
        if (workspace is null)
        {
            return;
        }
        var project = workspace.ProjectId == _layout.SelectedProjectId ? "" : (_projects.FirstOrDefault(p => p.Id == workspace.ProjectId)?.Name ?? "") + " / ";
        var message = Localization.Strings.F(needsYou ? "Strip.NoticeBlocked" : "Strip.NoticeDone", project + workspace.Name, DisplayPaneTitle(session));
        if (session.Notice is { Length: > 0 } detail)
        {
            message += "  ·  " + detail;
        }
        Notice(() => message, () => Localization.Strings.T("Strip.NoticeGo"), async () =>
        {
            if (_layout.WorkspaceTabs.Contains(workspace))
            {
                _collapsedProjectIds.Remove(workspace.ProjectId);
                await SelectWorkspaceAsync(workspace);
                ActivatePane(session.Id);
            }
        }, persist: needsYou);
    }
}
