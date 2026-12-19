using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using TermFold.Desktop.ViewModels;

namespace TermFold.Desktop.Controls;

/// <summary>
/// Standalone AtomUI sidebar control hosting the project filter header, project/workspace tree,
/// and recoverable empty state.
/// </summary>
public sealed partial class SidebarPanel : UserControl
{
    public event EventHandler<RoutedEventArgs>? FilterToggleRequested;
    public event EventHandler<RoutedEventArgs>? AddProjectRequested;
    public event EventHandler<RoutedEventArgs>? ClearFilterRequested;
    public event EventHandler<TextChangedEventArgs>? FilterTextChanged;
    public event EventHandler<KeyEventArgs>? FilterKeyDownRequested;

    public SidebarPanel()
    {
        AvaloniaXamlLoader.Load(this);
        var list = this.FindControl<ItemsControl>("ProjectList")!;
        list.AddHandler(PointerPressedEvent, OnRowPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        list.AddHandler(PointerMovedEvent, OnRowPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        list.AddHandler(PointerReleasedEvent, OnRowPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        list.PointerCaptureLost += (_, _) => EndRowDrag(null);
    }

    // Dragging a workspace row onto another of the same project moves it there.
    private WorkspaceRow? _dragRow;
    private WorkspaceRow? _dropRow;
    private Point _dragStart;
    private bool _rowDragging;

    private static WorkspaceRow? RowAt(object? source) =>
        (source as Visual)?.GetSelfAndVisualAncestors().OfType<StyledElement>().Select(v => v.DataContext).OfType<WorkspaceRow>().FirstOrDefault();

    private void OnRowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragRow = RowAt(e.Source);
        _dragStart = e.GetPosition(this);
        _rowDragging = false;
    }

    private void OnRowPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragRow is null || sender is not ItemsControl list) return;
        var position = e.GetPosition(this);
        if (!_rowDragging)
        {
            if (Math.Abs(position.Y - _dragStart.Y) < 6 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            _rowDragging = true;
            e.Pointer.Capture(list);
            list.Cursor = new Cursor(StandardCursorType.DragMove);
        }
        e.Handled = true;
        var over = RowAt(list.InputHitTest(e.GetPosition(list)));
        var target = over is not null && over != _dragRow && over.ProjectId == _dragRow.ProjectId ? over : null;
        if (target == _dropRow) return;
        if (_dropRow is not null) _dropRow.IsDropTarget = false;
        _dropRow = target;
        if (_dropRow is not null) _dropRow.IsDropTarget = true;
    }

    private void OnRowPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragRow is null) return;
        var (dragged, source, target) = (_rowDragging, _dragRow, _dropRow);
        EndRowDrag(e.Pointer);
        if (!dragged) return;
        e.Handled = true;
        if (target is not null) source.MoveOnto(target);
    }

    private void EndRowDrag(IPointer? pointer)
    {
        if (_rowDragging) pointer?.Capture(null);
        if (_dropRow is not null) _dropRow.IsDropTarget = false;
        if (this.FindControl<ItemsControl>("ProjectList") is { } list) list.Cursor = null;
        _dragRow = null;
        _dropRow = null;
        _rowDragging = false;
    }

    public T? FindChild<T>(string name) where T : Control => this.FindControl<T>(name);

    /// <summary>The workspace row under a point in sidebar coordinates, for dropping a dragged pane.</summary>
    public string? WorkspaceIdAt(Point point)
    {
        var list = this.FindControl<ItemsControl>("ProjectList");
        if (list is null || !list.IsEffectivelyVisible) return null;
        if (this.TranslatePoint(point, list) is not { } local) return null;
        var hit = list.InputHitTest(local) as Visual;
        return hit?.GetSelfAndVisualAncestors().OfType<StyledElement>()
            .Select(element => element.DataContext).OfType<WorkspaceRow>().FirstOrDefault()?.WorkspaceId;
    }

    private void OnFilterToggleClick(object? sender, RoutedEventArgs e) => FilterToggleRequested?.Invoke(sender, e);
    private void OnAddProjectClick(object? sender, RoutedEventArgs e) => AddProjectRequested?.Invoke(sender, e);
    private void OnClearFilterClick(object? sender, RoutedEventArgs e) => ClearFilterRequested?.Invoke(sender, e);
    private void OnFilterTextChanged(object? sender, TextChangedEventArgs e) => FilterTextChanged?.Invoke(sender, e);
    private void OnFilterKeyDown(object? sender, KeyEventArgs e) => FilterKeyDownRequested?.Invoke(sender, e);
}
