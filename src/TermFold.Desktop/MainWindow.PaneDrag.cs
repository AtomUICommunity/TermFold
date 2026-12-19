using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Serilog;
using TermFold.Data;
using TermFold.Desktop.Controls;

namespace TermFold.Desktop;

/// <summary>
/// Rearranging panes with the mouse: drag a pane by its header onto another pane. Dropped on the middle the two
/// swap places; dropped near an edge it moves to that side of the other pane. A preview shows where it lands.
/// The drag stays inside the window (pointer capture), so it needs no system drag-and-drop.
/// </summary>
public partial class MainWindow
{
    private const double PaneDragThreshold = 6;
    private string? _paneDragSource;
    private Point _paneDragStart;
    private bool _paneDragging;
    private (string Id, string Zone)? _paneDropTarget;
    private string? _paneDropWorkspaceId;
    private Control? _paneDropAdorner;

    private void AttachPaneDrag(TerminalPaneView view, string id)
    {
        var header = view.HeaderChrome;
        header.AddHandler(PointerPressedEvent, (_, e) =>
        {
            // A title being edited keeps the mouse for selecting text.
            if (view.TitleEditor.IsFocused || !e.GetCurrentPoint(header).Properties.IsLeftButtonPressed) return;
            _paneDragSource = id;
            _paneDragStart = e.GetPosition(this);
            _paneDragging = false;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        header.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (_paneDragSource != id) return;
            var position = e.GetPosition(this);
            if (!_paneDragging)
            {
                if (Math.Abs(position.X - _paneDragStart.X) < PaneDragThreshold && Math.Abs(position.Y - _paneDragStart.Y) < PaneDragThreshold) return;
                if (!e.GetCurrentPoint(header).Properties.IsLeftButtonPressed) { _paneDragSource = null; return; }
                _paneDragging = true;
                e.Pointer.Capture(header);
                header.Cursor = new Cursor(StandardCursorType.DragMove);
            }
            e.Handled = true;
            UpdatePaneDropTarget(id, position);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        header.AddHandler(PointerReleasedEvent, async (_, e) =>
        {
            if (_paneDragSource != id) return;
            var dragged = _paneDragging;
            var target = _paneDropTarget;
            var workspaceTarget = _paneDropWorkspaceId;
            EndPaneDrag(header, e.Pointer);
            if (!dragged) return;
            e.Handled = true;
            if (target is { } drop) await Guard(() => DropPaneAsync(id, drop.Id, drop.Zone));
            else if (workspaceTarget is not null) await Guard(() => MovePaneToWorkspaceAsync(id, workspaceTarget));
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        header.PointerCaptureLost += (_, _) => { if (_paneDragSource == id && _paneDragging) EndPaneDrag(header, null); };
    }

    private void EndPaneDrag(Control header, IPointer? pointer)
    {
        if (_paneDragging) pointer?.Capture(null);
        header.Cursor = null;
        _paneDragSource = null;
        _paneDragging = false;
        _paneDropTarget = null;
        _paneDropWorkspaceId = null;
        RemovePaneDropAdorner();
    }

    private void UpdatePaneDropTarget(string sourceId, Point windowPosition)
    {
        foreach (var (id, pane) in _paneBorders)
        {
            if (id == sourceId || !pane.IsEffectivelyVisible || pane.TranslatePoint(new Point(0, 0), this) is not { } origin) continue;
            var bounds = new Rect(origin, pane.Bounds.Size);
            if (!bounds.Contains(windowPosition)) continue;
            var zone = DropZone(bounds, windowPosition);
            _paneDropWorkspaceId = null;
            if (_paneDropTarget is { } current && current.Id == id && current.Zone == zone) return;
            _paneDropTarget = (id, zone);
            ShowPaneDropAdorner(pane, zone);
            return;
        }
        _paneDropTarget = null;
        RemovePaneDropAdorner();
        _paneDropWorkspaceId = null;
        if (this.FindControl<Controls.SidebarPanel>("SidebarPanelControl") is { IsEffectivelyVisible: true } sidebar
            && this.TranslatePoint(windowPosition, sidebar) is { } local
            && sidebar.WorkspaceIdAt(local) is { } workspaceId
            && workspaceId != _layout.SelectedWorkspaceId
            && _layout.WorkspaceTabs.FirstOrDefault(w => w.Id == workspaceId) is { } target
            && PaneLayout.SessionIds(target.Panes).Contains(sourceId) == false
            && _sessions.FirstOrDefault(s => s.Id == sourceId)?.ProjectId == target.ProjectId)
        {
            _paneDropWorkspaceId = workspaceId;
        }
    }

    /// <summary>The middle half of a pane swaps; the bands along its edges place the pane on that side.</summary>
    internal static string DropZone(Rect bounds, Point point)
    {
        var x = (point.X - bounds.X) / Math.Max(1, bounds.Width);
        var y = (point.Y - bounds.Y) / Math.Max(1, bounds.Height);
        if (x is > 0.25 and < 0.75 && y is > 0.25 and < 0.75) return "center";
        // The nearest edge wins.
        var distances = new[] { ("left", x), ("right", 1 - x), ("top", y), ("bottom", 1 - y) };
        return distances.MinBy(d => d.Item2).Item1;
    }

    private void ShowPaneDropAdorner(Control pane, string zone)
    {
        RemovePaneDropAdorner();
        if (AdornerLayer.GetAdornerLayer(pane) is not { } layer) return;
        var accent = this.TryFindResource("ColorPrimary", ActualThemeVariant, out var value) && value is Color color ? color : Color.Parse("#1677FF");
        var highlight = new Border
        {
            Background = new SolidColorBrush(accent, 0.22),
            BorderBrush = new SolidColorBrush(accent, 0.9),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(4),
            HorizontalAlignment = zone switch { "left" => HorizontalAlignment.Left, "right" => HorizontalAlignment.Right, _ => HorizontalAlignment.Stretch },
            VerticalAlignment = zone switch { "top" => VerticalAlignment.Top, "bottom" => VerticalAlignment.Bottom, _ => VerticalAlignment.Stretch },
            Width = zone is "left" or "right" ? pane.Bounds.Width / 2 : double.NaN,
            Height = zone is "top" or "bottom" ? pane.Bounds.Height / 2 : double.NaN,
            IsHitTestVisible = false
        };
        var adorner = new Panel { IsHitTestVisible = false, Children = { highlight } };
        AdornerLayer.SetAdornedElement(adorner, pane);
        layer.Children.Add(adorner);
        _paneDropAdorner = adorner;
    }

    private void RemovePaneDropAdorner()
    {
        if (_paneDropAdorner is null) return;
        if (_paneDropAdorner.Parent is AdornerLayer layer) layer.Children.Remove(_paneDropAdorner);
        _paneDropAdorner = null;
    }

    private async Task DropPaneAsync(string sourceId, string targetId, string zone)
    {
        if (_layout.Panes is not { } panes) return;
        try
        {
            _layout.Panes = zone == "center" ? PaneLayout.Swap(panes, sourceId, targetId) : PaneLayout.Move(panes, sourceId, targetId, zone);
        }
        catch (ArgumentException ex)
        {
            Log.Debug(ex, "Pane drop {Source} -> {Target} {Zone} rejected", sourceId, targetId, zone);
            return;
        }
        _zoomedSessionId = null;
        _layout.SelectedSessionId = sourceId;
        _workspaceKey = "";
        SaveLayout();
        await RenderWorkspaceAsync();
        FocusActiveTerminal();
    }
}
