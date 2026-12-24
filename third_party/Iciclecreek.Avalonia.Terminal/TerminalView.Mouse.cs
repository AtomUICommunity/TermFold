using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering;
using Avalonia.Threading;
using Iciclecreek.Avalonia.Terminal;
using Porta.Pty;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using XTerm.Buffer;
using XTerm.Events;
using XT = global::XTerm;

namespace Iciclecreek.Terminal
{

    public partial class TerminalView
    {
        private bool _suppressNextContextRequested;

        protected override async void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);

            // Request focus when clicked
            Focus();

            try
            {
                var point = e.GetPosition(this);
                var col = PointerColumn(point.X);
                var row = PointerRow(point.Y);

                // Any press hands selection back to the mouse — a later Shift+arrow re-anchors at the
                // cursor rather than extending whatever the pointer just drew. FIRST, so it still runs
                // when the Ctrl+Click path below returns early.
                _kbSelAnchor = null;
                _kbSelWholeInput = false;

                // Ctrl+Click (LinkClickModifiers) on a URL. Resolved from the press position rather than
                // the hover state, which goes stale whenever the viewport moves without the pointer
                // (wheel scroll, new output), and armed here but raised on release the way other
                // terminals do it.
                _pendingUrlClick = null;
                _suppressNextContextRequested = false;
                if (LinkModifiersHeld(e.KeyModifiers) &&
                    e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                {
                    var pressed = FindUrlAtColumn(_terminal.Buffer.ViewportY + row, col);
                    if (pressed != null)
                    {
                        _pendingUrlClick = pressed;
                        e.Handled = true;
                        _suppressNextContextRequested = true;
                        return;
                    }
                }

                // Check if we should handle selection (app doesn't want mouse, or Shift override)
                if (ShouldHandleSelection(e.KeyModifiers))
                {
                    var props = e.GetCurrentPoint(this).Properties;

                    // Right-click: copy if selection exists, otherwise paste
                    if (props.IsRightButtonPressed)
                    {
                        // Claimed BEFORE the await, not after it.
                        //
                        // This handler is async void. The first await returns to the caller, and the
                        // routed event finishes bubbling right then -- with Handled still false,
                        // because the line that sets it has not run yet. It runs afterwards, on an
                        // event nothing is listening to any more. So the press was consumed here AND
                        // delivered to everything upstream: a host with its own context menu on
                        // right-click got both.
                        //
                        // Unconditional because both branches below claim it: copy when there is a
                        // selection, paste when there is not. There is no path here that declines.
                        e.Handled = true;
                        _suppressNextContextRequested = true;

                        // A selection of nothing but blanks is not something anyone meant to copy: paste instead,
                        // rather than replacing what the user copied elsewhere with whitespace.
                        if (_terminal.Selection.HasSelection && string.IsNullOrWhiteSpace(_terminal.Selection.GetSelectionText()))
                        {
                            _terminal.Selection.ClearSelection();
                            RequestPaint();
                        }

                        if (_terminal.Selection.HasSelection)
                        {
                            // Only once it is on the clipboard: a failed copy keeps the selection to retry.
                            if (await TryClipboardGestureAsync(ClipboardOperation.Copy, CopyAsync))
                                _terminal.Selection.ClearSelection();
                            RequestPaint();
                        }
                        else
                        {
                            await TryClipboardGestureAsync(ClipboardOperation.Paste, () => HandlePasteGestureAsync(PasteSource.RightClick));
                        }
                        return;
                    }

                    // Left-click clears existing selection before starting new one
                    if (props.IsLeftButtonPressed && _terminal.Selection.HasSelection)
                    {
                        _terminal.Selection.ClearSelection();
                        RequestPaint();
                    }

                    // Determine selection mode based on click count
                    var clickCount = e.ClickCount;
                    var mode = clickCount switch
                    {
                        2 => XT.Selection.SelectionMode.Word,
                        3 => XT.Selection.SelectionMode.Line,
                        _ => XT.Selection.SelectionMode.Normal
                    };

                    if (mode == XT.Selection.SelectionMode.Normal && !ShowCaretOnClick)
                    {
                        // Defer single-click selection until the pointer actually moves;
                        // this avoids showing a single-cell caret on every click.
                        // The ABSOLUTE buffer row, not the viewport row. Output arriving between the
                        // press and the first movement scrolls the viewport, and a viewport row then
                        // names different content than it did when the user clicked -- so the
                        // selection began somewhere they had not pressed. Absolute rows do not move.
                        _pendingSelectionStart = (col, _terminal.Buffer.ViewportY + row);
                        _pendingSelectionPoint = point;
                        _isSelecting = true;
                    }
                    else
                    {
                        // Word / line select, or ShowCaretOnClick=true — start immediately.
                        int viewportRow = row;
                        BeginSelection(col, viewportRow, mode);
                        _isSelecting = true;
                        _pendingSelectionStart = null;
                        RequestPaint();
                    }
                    e.Handled = true;
                    return;
                }

                // Forward mouse event to application
                if (_ptyConnection == null)
                    return;

                var button = ConvertPointerButton(e.GetCurrentPoint(this).Properties);
                var modifiers = ConvertAvaloniaModifiers(e.KeyModifiers);

                var sequence = _terminal.GenerateMouseEvent(button, col, row, PointerPixelX(point.X), PointerPixelY(point.Y), XT.Input.MouseEventType.Down, modifiers);
                if (!string.IsNullOrEmpty(sequence))
                {
                    // A right-click the program receives is the program's (Claude Code copies or pastes on
                    // it): the host's context menu must not open on top of that, as in Windows Terminal.
                    // Set before the await, while the release that raises ContextRequested is still to come.
                    if (button == XT.Input.MouseButton.Right)
                    {
                        e.Handled = true;
                        _suppressNextContextRequested = true;
                    }
                    await SendToPtyAsync(sequence, TerminalInputKind.Mouse).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error handling mouse press: {ex.Message}");
            }
        }

        protected override async void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);

            try
            {
                // Complete a Ctrl+Click armed on press. Handling the release too keeps a mouse-reporting
                // application from seeing an "up" with no matching "down".
                var pendingUrl = _pendingUrlClick;
                _pendingUrlClick = null;
                // base.OnPointerReleased above has already raised ContextRequested (Avalonia does it there),
                // so the flag has done its job; read it first so the right-button release below is claimed.
                var suppressedRightClick = _suppressNextContextRequested;
                _suppressNextContextRequested = false;
                if (pendingUrl != null)
                {
                    var releasePoint = e.GetPosition(this);
                    var releaseCol = PointerColumn(releasePoint.X);
                    var releaseRow = PointerRow(releasePoint.Y);
                    var released = FindUrlAtColumn(_terminal.Buffer.ViewportY + releaseRow, releaseCol);

                    // Only fire if the pointer is still on the same url it was pressed on.
                    if (released != null && released.Url == pendingUrl.Url)
                        UrlClicked?.Invoke(this,
                            new UrlClickedEventArgs(pendingUrl.Url, pendingUrl.FromSequence));

                    e.Handled = true;
                    return;
                }

                if (suppressedRightClick && e.InitialPressMouseButton == MouseButton.Right && ShouldHandleSelection(e.KeyModifiers))
                {
                    e.Handled = true;
                    return;
                }

                // If we were selecting, end selection
                if (_isSelecting)
                {
                    if (_pendingSelectionStart.HasValue)
                    {
                        // Pointer was never moved after the click — no visible selection was started,
                        // so just clear the pending state without leaving any caret.
                        _pendingSelectionStart = null;
                    }
                    else
                    {
                        _terminal.Selection.EndSelection();
                    }
                    _isSelecting = false;
                    e.Handled = true;
                    return;
                }

                // Forward mouse event to application
                if (_ptyConnection == null)
                    return;

                var point = e.GetPosition(this);
                var col = PointerColumn(point.X);
                var row = PointerRow(point.Y);

                var button = ConvertPointerButton(e.GetCurrentPoint(this).Properties, e.InitialPressMouseButton);
                var modifiers = ConvertAvaloniaModifiers(e.KeyModifiers);

                var sequence = _terminal.GenerateMouseEvent(button, col, row, PointerPixelX(point.X), PointerPixelY(point.Y), XT.Input.MouseEventType.Up, modifiers);
                if (!string.IsNullOrEmpty(sequence))
                {
                    await SendToPtyAsync(sequence, TerminalInputKind.Mouse).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error handling mouse release: {ex.Message}");
            }
        }

        protected override async void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);

            try
            {
                var point = e.GetPosition(this);
                var col = PointerColumn(point.X);
                var row = PointerRow(point.Y);
                _lastPointerCell = (row, col);

                // If we're selecting, update the selection
                if (_isSelecting)
                {
                    // Dragging out a selection isn't hovering — drop the hand cursor and underline
                    // rather than leaving them stuck for the length of the drag.
                    ClearHoveredUrl();

                    int viewportRow = row;
                    // A click is not a drag: a hand that shifts a pixel or two while clicking to focus the pane
                    // must not leave a one-cell selection behind. That invisible selection turned the next
                    // right-click into a copy of a blank -- nothing pasted, and the clipboard overwritten.
                    // A drag starts once the pointer has left the pressed cell AND moved past a few pixels.
                    if (_pendingSelectionStart.HasValue
                        && ((col == _pendingSelectionStart.Value.Col && _terminal.Buffer.ViewportY + row == _pendingSelectionStart.Value.Row)
                            || (_pendingSelectionPoint is { } pressed
                                && Math.Abs(point.X - pressed.X) < DragThreshold && Math.Abs(point.Y - pressed.Y) < DragThreshold)))
                    {
                        e.Handled = true;
                        return;
                    }
                    if (_pendingSelectionStart.HasValue)
                    {
                        // First movement after a single click — now actually start the selection.
                        // Back into viewport space against the CURRENT scroll position, since that is
                        // what the selection API takes. A row stored absolute and converted here
                        // names the same content it named at the press, however far the view has
                        // scrolled since.
                        var anchorRow = _pendingSelectionStart.Value.Row - _terminal.Buffer.ViewportY;
                        BeginSelection(_pendingSelectionStart.Value.Col, anchorRow,
                                                           XT.Selection.SelectionMode.Normal);
                        _pendingSelectionStart = null;
                    }
                    _terminal.Selection.UpdateSelection(col, viewportRow);

                    // Dragging past an edge scrolls the view, so the selection can reach content that
                    // is not on screen -- which is what dragging past an edge means in every other
                    // text surface. Without it the drag pinned itself to the edge row and the user
                    // had to let go, scroll, and start again.
                    ScrollForDragAt(point.Y);

                    RequestPaint();
                    e.Handled = true;
                    return;
                }

                // URL hover detection
                int bufferLine = _terminal.Buffer.ViewportY + row;
                UpdateHoveredUrl(bufferLine, col, e.KeyModifiers);

                // Forward mouse event to application
                if (_ptyConnection == null)
                    return;

                var props = e.GetCurrentPoint(this).Properties;
                var modifiers = ConvertAvaloniaModifiers(e.KeyModifiers);
                var button = ConvertPointerButton(props);
                var eventType = (props.IsLeftButtonPressed || props.IsMiddleButtonPressed || props.IsRightButtonPressed)
                    ? XT.Input.MouseEventType.Drag
                    : XT.Input.MouseEventType.Move;

                // Once per position the report can express, not once per pointer event.
                //
                // Cell reports are identical for every event inside one cell -- and a modern pointer
                // fires them at several hundred hertz. A program tracking the mouse was reading
                // hundreds of copies of "still at 40,12" a second, which is bandwidth through the
                // pty, parse work at the far end, and for anything that redraws on motion, a repaint
                // per event. Under SGR-Pixels (1016) the report carries pixels instead, and keying on
                // the cell there would swallow every movement within it -- the very thing the
                // application switched to pixels to see.
                //
                // Remembered per button state as well as position: a drag and a hover at the same
                // cell are different reports, and collapsing them would swallow the button change.
                var pixelX = PointerPixelX(point.X);
                var pixelY = PointerPixelY(point.Y);
                var encoding = _terminal.MouseEncoding;
                var pixels = encoding == XT.Input.MouseEncoding.SGRPixels;
                var here = (pixels ? pixelX : col, pixels ? pixelY : row, encoding,
                            eventType, _terminal.MouseTrackingMode, button, modifiers);
                if (_lastReportedMotion == here)
                    return;

                var sequence = _terminal.GenerateMouseEvent(button, col, row, pixelX, pixelY, eventType, modifiers);
                if (!string.IsNullOrEmpty(sequence))
                {
                    // Remember only a report that actually went out. A move while tracking is off
                    // generates nothing; caching it would suppress the first real report if an
                    // application enables tracking before the pointer crosses into another cell.
                    _lastReportedMotion = here;
                    await SendToPtyAsync(sequence, TerminalInputKind.Mouse).ConfigureAwait(false);
                }
                else
                {
                    _lastReportedMotion = null;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error handling mouse move: {ex.Message}");
            }
        }

        /// <summary>
        /// Scrolls the viewport when a drag has gone past the top or bottom edge.
        /// </summary>
        /// <remarks>
        /// One row per move event, which is what makes it feel like a scroll rather than a jump: the
        /// pointer keeps producing events while it is held outside the control, so the view keeps
        /// creeping, and it stops the moment the pointer comes back inside.
        /// </remarks>
        private void ScrollForDragAt(double y)
        {
            if (_charHeight <= 0)
                return;

            int delta = y < 0 ? -1
                      : y > _terminal.Rows * _charHeight ? 1
                      : 0;

            if (delta == 0)
                return;

            var target = Math.Clamp(ViewportY + delta, 0, MaxScrollback);
            if (target != ViewportY)
                ViewportY = target;
        }

        protected override async void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);

            // Number of lines to scroll per wheel notch
            const int scrollLines = 3;

            // Delta.Y is positive when scrolling up (towards user), negative when scrolling down
            var delta = e.Delta.Y;
            if (delta == 0)
                return;

            // ShouldHandleSelection rather than the tracking mode alone, which is the same question
            // asked the same way as for a click: Shift is the host's override, and it means "this
            // gesture is mine, not the application's". It worked for Shift+click and not for
            // Shift+wheel, so the one way to scroll a terminal's own scrollback while a full-screen
            // application had the mouse did nothing.
            if (_ptyConnection != null && !ShouldHandleSelection(e.KeyModifiers))
            {
                // The app owns the wheel — report NOTCHES to it, and notches are what Delta.Y already
                // counts: one per detent. Accumulate so a trackpad's fractional stream turns into whole
                // notches instead of one report per micro-event (which flies a pager past the end) or none
                // at all.
                //
                // Deliberately NOT scaled by scrollLines. That multiplier is the local scrollback's "three
                // lines per detent" convention and has no meaning here: an app receives discrete wheel
                // reports and applies its own step. Scaling it sent three reports per detent, tripling the
                // scroll speed of every mouse-tracking application — vim, less, htop — against a baseline
                // of exactly one.
                var notches = TakeWheelSteps(ref _wheelResidualApp, delta);
                if (notches == 0)
                {
                    e.Handled = true;
                    return;
                }

                var point = e.GetPosition(this);
                var col = PointerColumn(point.X);
                var row = PointerRow(point.Y);
                var modifiers = ConvertAvaloniaModifiers(e.KeyModifiers);

                var pixelX = PointerPixelX(point.X);
                var pixelY = PointerPixelY(point.Y);

                var button = notches > 0 ? XT.Input.MouseButton.WheelUp : XT.Input.MouseButton.WheelDown;
                var eventType = notches > 0 ? XT.Input.MouseEventType.WheelUp : XT.Input.MouseEventType.WheelDown;

                var sequence = _terminal.GenerateMouseEvent(button, col, row, pixelX, pixelY, eventType, modifiers);
                if (!string.IsNullOrEmpty(sequence))
                {
                    // Mark handled BEFORE the await — after it the event has already finished bubbling.
                    e.Handled = true;
                    var repeated = string.Concat(Enumerable.Repeat(sequence, Math.Min(Math.Abs(notches), 12)));
                    await SendToPtyAsync(repeated, TerminalInputKind.Mouse).ConfigureAwait(false);
                    return;
                }
            }
            else if (AlternateScrolls)
            {
                // Backported from upstream #246. The arrows are keystrokes, so a keyboard the
                // application locked (KAM) drops them; checked before accumulating, so notches spun
                // while locked are not replayed after the unlock.
                e.Handled = true;
                if (IsKeyboardLocked)
                    return;

                // Alternate-scroll fractions belong to the screen they were spun on: a remainder left
                // by one full-screen program must not become an arrow key in the next.
                var screen = Volatile.Read(ref _screenSwitches);
                if (screen != _wheelKeysScreen)
                {
                    _wheelResidualKeys = 0;
                    _wheelKeysScreen = screen;
                }

                // Its own fraction, counted in keys rather than the local scrollback's lines.
                var keysPerNotch = AlternateScrollKeysPerNotch;
                var keys = TakeWheelSteps(ref _wheelResidualKeys, delta * keysPerNotch);
                if (keys == 0)
                    return;

                // Through the synthetic-key encoder, so the arrows arrive as INPUT_RECORDs under
                // win32-input-mode and as CSI-u under a negotiated Kitty protocol, like a real key.
                var arrow = keys > 0
                    ? EncodeSyntheticKey(Key.Up, XT.Input.Key.UpArrow, "ArrowUp")
                    : EncodeSyntheticKey(Key.Down, XT.Input.Key.DownArrow, "ArrowDown");
                if (arrow.Length > 0)
                    await SendToPtyAsync(string.Concat(Enumerable.Repeat(arrow, Math.Min(Math.Abs(keys), 12 * keysPerNotch))), TerminalInputKind.Mouse)
                        .ConfigureAwait(false);
                return;
            }

            // Scroll up (negative delta to ViewportY) when wheel scrolls up (positive delta)
            // Scroll down (positive delta to ViewportY) when wheel scrolls down (negative delta)
            int linesToScroll = -TakeWheelSteps(ref _wheelResidual, delta * scrollLines);

            if (linesToScroll != 0)
            {
                // Calculate new viewport position
                int newViewportY = Math.Clamp(
                    ViewportY + linesToScroll,
                    0,
                    MaxScrollback);

                if (newViewportY != ViewportY)
                {
                    ViewportY = newViewportY;
                }
            }

            e.Handled = true;
        }

        /// <summary>
        /// Alternate scroll (DECSET 1007, backported from upstream #246). The alternate screen has no
        /// scrollback, so scrolling locally does nothing there; a pager or full-screen program that never
        /// asked for the mouse (less, man, git log) scrolls by cursor keys instead. Not under any mouse
        /// tracking: an application tracking the mouse reads arrows as cursor movement, not scrolling.
        /// An application can opt out with <c>CSI ? 1007 l</c>.
        /// </summary>
        private bool AlternateScrolls
            => _terminal.IsAlternateBufferActive
               && _terminal.AlternateScroll
               && _terminal.MouseTrackingMode == XT.Input.MouseTrackingMode.None
               && IsLive;

        /// <summary>
        /// Cursor keys one wheel notch sends under alternate scroll: one on Windows, as Windows Terminal
        /// sends, and three elsewhere, as Ghostty sends. Internal and settable so tests can pin either.
        /// </summary>
        internal int AlternateScrollKeysPerNotch { get; set; } = OperatingSystem.IsWindows() ? 1 : 3;

        /// <summary>
        /// Add <paramref name="step"/> to a running remainder and hand back the whole steps that have
        /// piled up, keeping the fraction for next time. A direction change drops the stale remainder so
        /// a reversal answers on the first event rather than paying off the old direction's debt first.
        /// </summary>
        private static int TakeWheelSteps(ref double residual, double step)
        {
            if (residual != 0 && Math.Sign(step) != Math.Sign(residual))
                residual = 0;

            residual += step;

            var whole = Math.Truncate(residual);
            residual -= whole;
            return (int)whole;
        }

        private XT.Input.MouseButton ConvertPointerButton(PointerPointProperties props, MouseButton? releasedButton = null)
        {
            if (props.IsLeftButtonPressed)
                return XT.Input.MouseButton.Left;
            if (props.IsMiddleButtonPressed)
                return XT.Input.MouseButton.Middle;
            if (props.IsRightButtonPressed)
                return XT.Input.MouseButton.Right;

            if (releasedButton.HasValue)
            {
                return releasedButton.Value switch
                {
                    MouseButton.Left => XT.Input.MouseButton.Left,
                    MouseButton.Middle => XT.Input.MouseButton.Middle,
                    MouseButton.Right => XT.Input.MouseButton.Right,
                    _ => XT.Input.MouseButton.None
                };
            }

            return XT.Input.MouseButton.None;
        }

        /// <summary>Whether every key in <see cref="LinkClickModifiers"/> is down in <paramref name="modifiers"/>.</summary>
        private bool LinkModifiersHeld(KeyModifiers modifiers)
        {
            var required = LinkClickModifiers;
            return (modifiers & required) == required;
        }

        private void UpdateHoveredUrl(int bufferLine, int col, KeyModifiers modifiers)
        {
            // Not armed: nothing is highlighted, whatever is under the pointer. Clearing also drops the
            // probe below, so pressing the modifier on the same cell scans it afresh.
            if (LinkHighlightRequiresModifier && !LinkModifiersHeld(modifiers))
            {
                ClearHoveredUrl();
                return;
            }

            // Pointer moves arrive far more often than they cross a cell boundary; scanning the line
            // again for the same cell would be pure waste.
            if (_lastHoverProbe is { } probe && probe.Line == bufferLine && probe.Col == col)
                return;
            _lastHoverProbe = (bufferLine, col);

            var found = FindUrlAtColumn(bufferLine, col);
            if (found == null)
            {
                ClearHoveredUrl();
                return;
            }

            if (found.SameAs(_hoveredLink))
                return;

            // One link straight to another is one change, not a leave and an enter.
            var previous = _hoveredLink;
            _hoveredLink = found;

            if (!_cursorOverridden)
            {
                _savedCursor = Cursor;
                _cursorOverridden = true;
            }
            SetCurrentValue(CursorProperty, HandCursor);
            RequestPaint();
            RaiseHoveredLinkChanged(previous, found);
        }

        private void ClearHoveredUrl()
        {
            _lastHoverProbe = null;

            // The cursor override is undone even when no link is current: Cursor defaults to null, so a
            // saved-value-only restore would leave the hand cursor stuck for the life of the control.
            if (_cursorOverridden)
            {
                SetCurrentValue(CursorProperty, _savedCursor);
                _savedCursor = null;
                _cursorOverridden = false;
            }

            if (_hoveredLink == null)
                return;

            var previous = _hoveredLink;
            _hoveredLink = null;
            // The underline is an overlay drawn after the text runs, so the cached runs stay valid.
            RequestPaint();
            RaiseHoveredLinkChanged(previous, null);
        }

        private void RaiseHoveredLinkChanged(HoveredUrl? previous, HoveredUrl? current)
        {
            var handler = HoveredLinkChanged;
            if (handler == null)
                return;

            try
            {
                handler(this, new HoveredLinkChangedEventArgs(previous?.Public, current?.Public));
            }
            catch (Exception ex)
            {
                // Raised from pointer and key handling, where an escaping exception would skip the mouse
                // report or key the program was owed, and from the link property setters, where it
                // would surface in the host as a failed assignment.
                Debug.WriteLine($"[TerminalView] HoveredLinkChanged handler threw: {ex}");
            }
        }

        /// <summary>
        /// A modifier key went down or up. With <see cref="LinkHighlightRequiresModifier"/> set that can
        /// arm or disarm the link under a pointer that has not moved, so the hover is looked at again.
        /// </summary>
        private void RefreshHoverForModifierKey(KeyEventArgs e, bool pressed)
        {
            if (!LinkHighlightRequiresModifier || _lastPointerCell is not { } cell || _isSelecting)
                return;

            var key = e.Key switch
            {
                Key.LeftCtrl or Key.RightCtrl => KeyModifiers.Control,
                Key.LeftShift or Key.RightShift => KeyModifiers.Shift,
                Key.LeftAlt or Key.RightAlt => KeyModifiers.Alt,
                Key.LWin or Key.RWin => KeyModifiers.Meta,
                _ => KeyModifiers.None,
            };
            if (key == KeyModifiers.None)
                return;

            // From the key itself rather than e.KeyModifiers alone, because platforms disagree on
            // whether a modifier's own press and release already include it.
            var modifiers = pressed ? e.KeyModifiers | key : e.KeyModifiers & ~key;
            UpdateHoveredUrl(_terminal.Buffer.ViewportY + cell.Row, cell.Col, modifiers);
        }

        /// <summary>
        /// Kitty OSC 22: the program chose a pointer shape. The link-hover hand keeps the last
        /// word while a link is under the pointer — its save/restore already treats the current
        /// cursor as "whatever the rest of the world wanted", so the program's shape goes into
        /// the saved slot during a hover and takes effect the moment the hover ends.
        /// </summary>
        private void OnTerminalPointerShapeChanged(object? sender, XT.Events.TerminalEvents.PointerShapeEventArgs e)
        {
            // LAST ONE WINS, so a program cycling shapes queues one job rather than one per change.
            // Unlike a notification, an intermediate pointer shape is not an event anybody missed:
            // it is a state, and only the final value was ever going to be visible.
            _pendingPointerShape = e.Shape;

            // And one JOB for however many arrive, not one each. Coalescing the value alone still
            // queued a callback per sequence, each of which then applied the same final shape -- so
            // a program cycling a spinner through OSC 22 grew the queue exactly as before, just to
            // do redundant work when it drained.
            lock (_pendingHostCallbacks)
            {
                if (_pointerShapeQueued)
                    return;

                _pointerShapeQueued = true;
            }

            PostToHost(() =>
            {
                lock (_pendingHostCallbacks)
                {
                    _pointerShapeQueued = false;
                }

                var shape = _pendingPointerShape;
                var cursor = MapPointerShape(shape);

                // A reset restores what the CONTROL had, not null. MapPointerShape(null) is null, and so
                // is any name Avalonia has no cursor for, so restoring the mapped value would have made
                // "the program stopped asking for a shape" mean "the embedder never set a cursor" — a
                // <c>TerminalView Cursor="IBeam"</c> lost its cursor to the first program that used OSC 22.
                if (cursor is null)
                {
                    if (!_shapeOverridden)
                        return;
                    cursor = _preShapeCursor;
                    _preShapeCursor = null;
                    _shapeOverridden = false;
                }
                else if (!_shapeOverridden)
                {
                    // During a hover the control's own cursor is the one the hover saved, not Cursor,
                    // which is currently the hand.
                    _preShapeCursor = _cursorOverridden ? _savedCursor : Cursor;
                    _shapeOverridden = true;
                }

                if (_cursorOverridden)
                {
                    _savedCursor = cursor;
                    return;
                }
                SetCurrentValue(CursorProperty, cursor);
            });
        }

        /// <summary>
        /// Kitty's CSS pointer names onto Avalonia's cursors. Null (protocol reset) and any name
        /// without an Avalonia counterpart both fall back to null — the control's default
        /// pointer — because a wrong cursor misleads where a default merely underwhelms.
        /// </summary>
        private static Cursor? MapPointerShape(string? shape) => shape switch
        {
            "default" => Cursor.Default,
            "text" or "vertical-text" => new Cursor(StandardCursorType.Ibeam),
            "pointer" => new Cursor(StandardCursorType.Hand),
            "help" => new Cursor(StandardCursorType.Help),
            "wait" or "progress" => new Cursor(StandardCursorType.Wait),
            "crosshair" or "cell" => new Cursor(StandardCursorType.Cross),
            "not-allowed" or "no-drop" => new Cursor(StandardCursorType.No),
            "grab" or "grabbing" or "move" or "all-scroll" => new Cursor(StandardCursorType.SizeAll),
            "n-resize" or "s-resize" or "ns-resize" or "row-resize" => new Cursor(StandardCursorType.SizeNorthSouth),
            "e-resize" or "w-resize" or "ew-resize" or "col-resize" => new Cursor(StandardCursorType.SizeWestEast),
            "ne-resize" or "sw-resize" or "nesw-resize" => new Cursor(StandardCursorType.TopRightCorner),
            "nw-resize" or "se-resize" or "nwse-resize" => new Cursor(StandardCursorType.TopLeftCorner),
            "e" or "ne" or "n" or "nw" or "w" or "sw" or "s" or "se" => new Cursor(StandardCursorType.Arrow),
            _ => null,
        };

        /// <summary>
        /// The column a pointer position falls in, with the gutter taken off first.
        /// </summary>
        /// <remarks>
        /// The other end of the translation the render pushes. Without this a click lands one or two
        /// columns to the right of where it looks, and only when a gutter is switched on -- the kind
        /// of thing that gets reported as "selection is off by a bit" long after the change that did
        /// it.
        /// </remarks>
        private int PointerColumn(double x)
            => _charWidth > 0
                // Clamped at BOTH ends. Zero because a pointer inside the gutter is over no column,
                // and a negative one would flow into selection and mouse reporting as an index --
                // and Cols - 1 because the control is wider than a whole number of cells, so the
                // strip of padding at the right edge resolves to a column that does not exist. A
                // click there reported a column past the last one to the application, and asked the
                // selection for a cell off the end of the line.
                ? Math.Clamp((int)((x - Math.Max(0, GutterWidth)) / _charWidth), 0, Math.Max(0, _terminal.Cols - 1))
                : 0;

        /// <summary>The row under a pointer at <paramref name="y"/>, clamped to the grid.</summary>
        /// <remarks>
        /// The counterpart to <see cref="PointerColumn"/>, and it did not exist -- every caller
        /// divided by the row height and used the result unchecked. A pointer above the control gives
        /// a NEGATIVE row and one below the last line gives a row past the end, and both reached the
        /// selection and the application as if they were positions on screen. Both happen in ordinary
        /// use: a drag that leaves the control at speed reports well outside it, and a capture keeps
        /// delivering those events.
        /// </remarks>
        private int PointerRow(double y)
            => _charHeight > 0
                ? Math.Clamp((int)(y / _charHeight), 0, Math.Max(0, _terminal.Rows - 1))
                : 0;

        /// <summary>
        /// The pointer's horizontal offset into the cell area in device pixels, for SGR-Pixels
        /// (DECSET 1016) reports.
        /// </summary>
        /// <remarks>
        /// Scaled by the CELL metrics the application was told about (CSI 16 t), not by
        /// RenderScaling directly. Those are rounded, so a raw device-pixel position divided by them
        /// can land one cell off from <see cref="PointerColumn"/> near a boundary; scaling the
        /// fractional cell position by the same integer makes that division agree with the column
        /// exactly. Clamped like PointerColumn, to the grid and off the gutter.
        /// </remarks>
        private int PointerPixelX(double x)
            => _charWidth > 0
                ? ScaleToCellPixels((x - Math.Max(0, GutterWidth)) / _charWidth,
                                    _terminal.Cols, _terminal.Options.CellWidthPixels)
                : 0;

        /// <summary>The vertical counterpart to <see cref="PointerPixelX"/>.</summary>
        private int PointerPixelY(double y)
            => _charHeight > 0
                ? ScaleToCellPixels(y / _charHeight, _terminal.Rows, _terminal.Options.CellHeightPixels)
                : 0;

        private static int ScaleToCellPixels(double cells, int count, int cellPixels)
        {
            cellPixels = Math.Max(1, cellPixels);
            var last = Math.Max(0, count * cellPixels - 1);
            return Math.Clamp((int)(Math.Max(0, cells) * cellPixels), 0, last);
        }

    }
}
