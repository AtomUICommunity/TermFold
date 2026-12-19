namespace TermFold.SessionHost;

internal sealed class HostLog(string path, bool enabled = true)
{
    public string Path { get; } = path;
    public bool Enabled { get; } = enabled;
    public void Write(string message) { }
}

internal sealed class HostCodedException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}
