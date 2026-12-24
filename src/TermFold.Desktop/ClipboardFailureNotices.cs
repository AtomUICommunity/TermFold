using Iciclecreek.Terminal;

namespace TermFold.Desktop;

/// <summary>Decides which clipboard failures the user is told about.</summary>
internal sealed class ClipboardFailureNotices(TimeProvider time)
{
    internal static readonly TimeSpan AutomaticInterval = TimeSpan.FromSeconds(30);
    private long? _lastAutomatic;

    /// <param name="operation">What failed.</param>
    /// <param name="automatic">True for copy-on-select, which the user did not ask for each time.</param>
    public bool ShouldShow(ClipboardOperation operation, bool automatic)
    {
        // A program's own clipboard request (OSC 52, 5522) is nothing the user just did.
        if (operation is ClipboardOperation.ProgramRead or ClipboardOperation.ProgramWrite) return false;
        if (!automatic) return true;
        if (_lastAutomatic is { } last && time.GetElapsedTime(last) < AutomaticInterval) return false;
        _lastAutomatic = time.GetTimestamp();
        return true;
    }
}
