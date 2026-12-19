using AtomUI;
using AtomUI.Controls;
using AtomUI.Desktop.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using TermFold.Data;

namespace TermFold.Desktop.Controls;

internal sealed record WorktreeManagerRow(GitWorktreeInfo Info, WorktreeState? State, int OpenTerminals);

internal sealed partial class WorktreeManagerDialog : Window
{
    private readonly StackPanel _list;
    private readonly TextBlock _status;
    private readonly AtomUI.Desktop.Controls.Empty _empty;
    private readonly Button _prune;
    private readonly Button _refresh;

    public Func<Task>? RefreshRequested { get; set; }
    public Func<Task>? PruneRequested { get; set; }
    public Func<GitWorktreeInfo, Task>? OpenRequested { get; set; }
    public Func<GitWorktreeInfo, Task>? DiffRequested { get; set; }
    public Func<GitWorktreeInfo, Task>? MergeRequested { get; set; }
    public Func<GitWorktreeInfo, Task>? RebaseRequested { get; set; }
    public Func<GitWorktreeInfo, Task>? PullRequestRequested { get; set; }
    public Func<GitWorktreeInfo, Task>? DeleteRequested { get; set; }

    public WorktreeManagerDialog()
    {
        AvaloniaXamlLoader.Load(this);
        Title = Localization.Strings.T("Worktree.ManagerTitle");
        Width = 860;
        Height = 580;
        MaxHeight = 760;
        CanResize = true;
        ShowInTaskbar = false;
        IsMinimizeCaptionButtonVisible = false;
        IsMaximizeCaptionButtonVisible = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _list = this.FindControl<StackPanel>("ListPanel")!;
        _status = this.FindControl<TextBlock>("StatusMessage")!;
        _empty = this.FindControl<AtomUI.Desktop.Controls.Empty>("EmptyState")!;
        _prune = this.FindControl<Button>("PruneButton")!;
        _refresh = this.FindControl<Button>("RefreshButton")!;
        _empty.Description = Localization.Strings.T("Worktree.ManagerEmpty");
        AddHandler(Avalonia.Input.InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape) { e.Handled = true; Close(); }
        }, RoutingStrategies.Tunnel);
    }

    public void SetStatusMessage(string? message, bool error = false)
    {
        _status.Text = message ?? "";
        if (error) _status.Classes.Add("error");
        else _status.Classes.Remove("error");
        _status.IsVisible = !string.IsNullOrWhiteSpace(message);
    }

    public void SetRows(IReadOnlyList<WorktreeManagerRow> rows)
    {
        _list.Children.Clear();
        _empty.IsVisible = rows.Count == 0;
        foreach (var row in rows)
            _list.Children.Add(BuildRow(row));
    }

    private Border BuildRow(WorktreeManagerRow row)
    {
        var info = row.Info;
        var border = new Border
        {
            Padding = new Thickness(10, 8),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1)
        };
        border[!Border.BackgroundProperty] = new DynamicResourceExtension("SurfaceElevated");
        border[!Border.BorderBrushProperty] = new DynamicResourceExtension("SurfaceLine");

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
        var details = new StackPanel { Spacing = 2 };
        details.Children.Add(new TextBlock
        {
            Text = info.Path,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var branch = info.IsBare ? Localization.Strings.T("Worktree.ManagerBare")
            : info.IsDetached || info.Branch is null ? Localization.Strings.T("Worktree.ManagerDetached")
            : Localization.Strings.F("Worktree.ManagerBranch", info.Branch);
        details.Children.Add(new TextBlock { Text = branch, Classes = { "secondary", "status" } });
        var stateText = row.State is null ? Localization.Strings.T("Worktree.ManagerStateUnknown")
            : row.State.IsClean ? Localization.Strings.T("Worktree.ManagerClean")
            : Localization.Strings.F("Worktree.ManagerDirty", row.State.ChangedFiles, row.State.UnmergedCommits);
        var meta = $"{stateText}  ·  {Localization.Strings.F("Worktree.ManagerTerminals", row.OpenTerminals)}";
        if (info.IsPrunable) meta += "  ·  " + Localization.Strings.T("Worktree.ManagerOrphan");
        if (info.IsLocked) meta += "  ·  " + Localization.Strings.T("Worktree.ManagerLocked");
        details.Children.Add(new TextBlock { Text = meta, Classes = { "secondary", "status" }, TextWrapping = TextWrapping.Wrap });
        grid.Children.Add(details);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };
        actions.Children.Add(RowButton("Worktree.ManagerOpen", async () =>
        {
            if (OpenRequested is not null) await OpenRequested(info);
            Close();
        }));
        actions.Children.Add(RowButton("Worktree.ManagerDiff", async () =>
        {
            if (DiffRequested is not null) await DiffRequested(info);
            Close();
        }));
        if (!info.IsMain && !info.IsBare && !info.IsDetached && info.Branch is not null)
        {
            actions.Children.Add(RowButton("Worktree.ManagerMerge", async () =>
            {
                if (MergeRequested is not null) await MergeRequested(info);
            }));
            actions.Children.Add(RowButton("Worktree.ManagerRebase", async () =>
            {
                if (RebaseRequested is not null) await RebaseRequested(info);
            }));
            actions.Children.Add(RowButton("Worktree.ManagerPullRequest", async () =>
            {
                if (PullRequestRequested is not null) await PullRequestRequested(info);
            }));
            actions.Children.Add(RowButton("Worktree.ManagerDelete", async () =>
            {
                if (DeleteRequested is not null) await DeleteRequested(info);
            }, danger: true));
        }
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);
        border.Child = grid;
        return border;
    }

    private static Button RowButton(string key, Func<Task> onClick, bool danger = false)
    {
        var button = new Button
        {
            Content = Localization.Strings.T(key),
            SizeType = CustomizableSizeType.Small,
            ButtonType = ButtonType.Text,
            IsDanger = danger
        };
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await onClick(); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }

    private async void RefreshClick(object? sender, RoutedEventArgs e)
    {
        _refresh.IsEnabled = false;
        try { if (RefreshRequested is not null) await RefreshRequested(); }
        finally { _refresh.IsEnabled = true; }
    }

    private async void PruneClick(object? sender, RoutedEventArgs e)
    {
        _prune.IsEnabled = false;
        try { if (PruneRequested is not null) await PruneRequested(); }
        finally { _prune.IsEnabled = true; }
    }

    private void CloseClick(object? sender, RoutedEventArgs e) => Close();
}
