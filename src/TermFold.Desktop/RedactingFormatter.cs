using Serilog.Events;
using Serilog.Formatting;
using Serilog.Formatting.Display;

namespace TermFold.Desktop;

/// <summary>Writes log lines without the credentials an address in a message or an exception may carry.</summary>
internal sealed class RedactingFormatter : ITextFormatter
{
    private readonly MessageTemplateTextFormatter _inner =
        new("{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}", null);

    public void Format(LogEvent logEvent, TextWriter output)
    {
        using var text = new StringWriter();
        _inner.Format(logEvent, text);
        output.Write(TermFold.Data.AddressRedactor.Redact(text.ToString()));
    }
}
