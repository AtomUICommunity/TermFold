namespace TermFold.Desktop;

/// <summary>One message of the notice bar. The text is built when shown, so it follows a language change.</summary>
internal sealed class NoticeItem(Func<string> text, bool error = false, Func<string>? actionLabel = null, Func<Task>? action = null, bool persist = false)
{
    public Func<string> Text { get; } = text;
    public bool Error { get; } = error;
    public Func<string>? ActionLabel { get; } = actionLabel;
    public Func<Task>? Action { get; } = action;
    /// <summary>Errors and offers wait their turn; a plain message never takes their place.</summary>
    public bool Important => Error || Action is not null;
    public bool Expires => !Error && !persist;
}

/// <summary>What the notice bar shows: the newest important notice, with a passing message below it.</summary>
internal sealed class NoticeQueue
{
    private const int Limit = 20;
    private readonly List<NoticeItem> _important = [];
    private NoticeItem? _message;

    public NoticeItem? Current => _important.Count > 0 ? _important[^1] : _message;
    public int Count => _important.Count;

    public string Text => _important.Count > 0 && _message is not null
        ? $"{_important[^1].Text()}\n{_message.Text()}" : Current?.Text() ?? "";

    public void Add(NoticeItem item)
    {
        if (!item.Important)
        {
            _message = item;
            return;
        }
        var text = item.Text();
        _important.RemoveAll(other => other.Text() == text);
        _important.Add(item);
        if (_important.Count > Limit)
        {
            _important.RemoveAt(0);
        }
    }

    public void Remove(NoticeItem item)
    {
        _important.Remove(item);
        if (_message == item)
        {
            _message = null;
        }
    }
}
