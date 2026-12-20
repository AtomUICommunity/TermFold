namespace TermFold.Data;

/// <summary>Backoff schedule for reconnecting an SSH session after an abnormal exit.</summary>
public static class SshReconnectPolicy
{
    public const int MaxAttempts = 3;
    public static readonly TimeSpan[] Backoff = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)];

    public static int AttemptsAfterExit(int attempts, TimeSpan lifetime) =>
        lifetime < TimeSpan.FromSeconds(30) ? attempts : 0;

    public static bool ShouldAutoReconnect(string executable, int? exitCode) =>
        exitCode == 255 && IsSshExecutable(executable);

    public static bool IsSshExecutable(string? executable)
    {
        if (string.IsNullOrWhiteSpace(executable)) return false;
        var name = System.IO.Path.GetFileNameWithoutExtension(executable.Trim().Trim('"'));
        return string.Equals(name, "ssh", StringComparison.OrdinalIgnoreCase);
    }

    public static TimeSpan DelayForAttempt(int attemptIndex) => Backoff[Math.Clamp(attemptIndex, 0, Backoff.Length - 1)];
}
