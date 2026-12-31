using TermFold.Sessions;

namespace TermFold.Desktop;

internal sealed class ApplicationShutdown
{
    internal bool Pending { get; private set; }

    internal async Task RunAsync(SessionClient client, Func<Task<string?>> stopHost, Action closeWindows, Action<string> failed)
    {
        if (Pending)
        {
            return;
        }
        Pending = true;
        var stopped = false;
        try
        {
            await client.SuspendStartupAsync();
            if (await stopHost() is { } error)
            {
                failed(error);
                return;
            }
            stopped = true;
            closeWindows();
        }
        finally
        {
            if (!stopped)
            {
                client.ResumeStartup();
                Pending = false;
            }
        }
    }
}
