using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace TermFold.Desktop;

/// <summary>
/// Keeps keyboard focus on a text field when a part of its template takes it.
/// </summary>
/// <remarks>
/// AtomUI's <c>LineEdit</c> template wraps the text presenter in an <c>AddOnDecoratedBox</c> marked
/// <c>Focusable="True"</c>. A click into the field focuses the nearest focusable ancestor of the text, which
/// is that box and not the field. Text typed through the IME still reaches the field, but Left, Right,
/// Backspace and Delete go to the box, which ignores them: every dialog's name field looked editable and
/// could only be appended to. Focus that lands on such a template part is handed to the field itself.
/// </remarks>
internal static class TextFieldFocus
{
    public static void Attach() =>
        InputElement.GotFocusEvent.AddClassHandler<Control>(OnGotFocus, RoutingStrategies.Bubble);

    private static void OnGotFocus(Control control, FocusChangedEventArgs e)
    {
        if (!ReferenceEquals(control, e.Source) || control is TextBox) return;
        if (control.TemplatedParent is not TextBox field || !field.IsEffectivelyEnabled || !field.Focusable) return;
        var method = e.NavigationMethod;
        // Not from inside the focus change that is still being raised.
        Dispatcher.UIThread.Post(() =>
        {
            if (control.IsFocused) field.Focus(method);
        }, DispatcherPriority.Input);
    }
}
