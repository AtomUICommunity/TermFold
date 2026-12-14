using System.Text;
using System.Text.Json;
using TermFold.Protocol;
using TermFold.Sessions;

namespace TermFold.Cli;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return 0;
        }

        var pipeName = Environment.GetEnvironmentVariable("TERMFOLD_PIPE") ?? Wire.DefaultPipeName;
        var hostPath = FindHostExecutable();
        using var client = new SessionClient(new SessionClientOptions
        {
            PipeName = pipeName,
            HostExecutablePath = hostPath
        });

        try
        {
            return args[0] switch
            {
                "list" => await ListAsync(client, args[1..]),
                "new" => await NewAsync(client, args[1..]),
                "send" => await SendAsync(client, args[1..]),
                "stop" => await StopAsync(client, args[1..]),
                "restart" => await RestartAsync(client, args[1..]),
                "wait" => await WaitAsync(client, args[1..]),
                "events" => await EventsAsync(client),
                "state" => await SetStateAsync(client, args[1..]),
                "explain" => await ExplainAsync(client, args[1..]),
                "integration" => Integration(args[1..]),
                "hook-snippet" => PrintHookSnippet(args[1..]),
                _ => Unknown(args[0])
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int Unknown(string cmd)
    {
        Console.Error.WriteLine($"Unknown command '{cmd}'.");
        PrintUsage();
        return 2;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            termfold - TermFold CLI control plane

            Usage:
              termfold list [--json]
              termfold new [--name <name>] [--cwd <dir>] [--project <id>] [--] <executable> [args...]
              termfold send <session-id> <text> [--enter]
              termfold stop <session-id>
              termfold restart <session-id> [--resume]
              termfold wait <session-id> [--timeout <seconds>] [--state <idle|blocked|exited>]
              termfold events
              termfold state <session-id> <unknown|idle|working|blocked> [--attention]
              termfold explain <session-id> [--json]
              termfold integration install [pwsh|bash|claude] [--preview] [--uninstall]
              termfold hook-snippet [pwsh|bash|claude]
            """);
    }

    private static async Task<int> ListAsync(SessionClient client, string[] args)
    {
        var json = args.Contains("--json");
        if (!await client.ProbeAsync())
        {
            if (json) { Console.WriteLine("[]"); }
            else { Console.WriteLine("No running TermFold session host."); }
            return 0;
        }
        var sessions = await client.ListAsync();
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(sessions.ToList(), ProtocolJsonContext.Instance.ListSessionInfo));
            return 0;
        }
        foreach (var s in sessions)
        {
            var title = s.TitleSource == "manual" || string.IsNullOrWhiteSpace(s.OscTitle) ? s.Name : s.OscTitle;
            Console.WriteLine($"{s.Id}\t{s.State}\t{s.AgentState}\t{title}\t{s.WorkingDirectory}");
        }
        return 0;
    }

    private static async Task<int> NewAsync(SessionClient client, string[] args)
    {
        string? name = null;
        string? cwd = null;
        string? projectId = null;
        var cmdStart = -1;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--") { cmdStart = i + 1; break; }
            if (args[i] == "--name" && i + 1 < args.Length) { name = args[++i]; }
            else if (args[i] == "--cwd" && i + 1 < args.Length) { cwd = args[++i]; }
            else if (args[i] == "--project" && i + 1 < args.Length) { projectId = args[++i]; }
            else { cmdStart = i; break; }
        }
        if (cmdStart < 0 || cmdStart >= args.Length)
        {
            Console.Error.WriteLine("Missing executable.");
            return 2;
        }
        await client.EnsureHostAsync();
        var exe = args[cmdStart];
        var exeArgs = args[(cmdStart + 1)..];
        var session = await client.CreateAsync(new LaunchSpec
        {
            Name = name ?? Path.GetFileNameWithoutExtension(exe),
            ProjectId = projectId,
            Executable = exe,
            Arguments = exeArgs,
            WorkingDirectory = cwd ?? Environment.CurrentDirectory
        });
        Console.WriteLine(session.Id);
        return 0;
    }

    private static async Task<int> SendAsync(SessionClient client, string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: termfold send <session-id> <text> [--enter]");
            return 2;
        }
        var id = args[0];
        var enter = args.Skip(2).Contains("--enter");
        var text = args[1] + (enter ? "\r" : "");
        using var conn = await client.AttachAsync(id);
        var bytes = Encoding.UTF8.GetBytes(text);
        await conn.WriterStream.WriteAsync(bytes);
        await conn.WriterStream.FlushAsync();
        return 0;
    }

    private static async Task<int> StopAsync(SessionClient client, string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("Usage: termfold stop <session-id>");
            return 2;
        }
        var stopped = await client.StopAsync(args[0]);
        Console.WriteLine($"{stopped.Id}\t{stopped.State}\texit={stopped.ExitCode?.ToString() ?? "-"}");
        return 0;
    }

    private static async Task<int> RestartAsync(SessionClient client, string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("Usage: termfold restart <session-id> [--resume]");
            return 2;
        }
        var resume = args.Skip(1).Contains("--resume");
        var restarted = await client.RestartAsync(args[0], resume ? "resume" : null);
        Console.WriteLine($"{restarted.Id}\t{restarted.State}\tpid={restarted.Pid}");
        return 0;
    }

    private static async Task<int> ExplainAsync(SessionClient client, string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("Usage: termfold explain <session-id> [--json]");
            return 2;
        }
        var id = args[0];
        var json = args.Skip(1).Contains("--json");
        var sessions = await client.ListAsync();
        var session = sessions.FirstOrDefault(s => s.Id == id);
        if (session is null)
        {
            Console.Error.WriteLine($"Session '{id}' was not found.");
            return 1;
        }
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(session, ProtocolJsonContext.Instance.SessionInfo));
            return 0;
        }
        var reason = session.State == "exited"
            ? $"Process exited with code {session.ExitCode?.ToString() ?? "unknown"}."
            : session.AgentState switch
            {
                "blocked" => $"Agent reported blocked/needs-attention via {session.StateSource ?? "osc"}.",
                "working" => $"Agent/shell is actively executing a command (source: {session.StateSource ?? "osc"}).",
                "idle" => $"Prompt/agent is idle (source: {session.StateSource ?? "osc"}, last exit: {session.LastCommandExitCode?.ToString() ?? "none"}).",
                _ => "No OSC 133/633 or hook state signal received yet."
            };
        Console.WriteLine($"Id: {session.Id}");
        Console.WriteLine($"Name: {session.Name} (titleSource={session.TitleSource})");
        Console.WriteLine($"State: {session.State} (pid={session.Pid}, restored={session.RestoredFromState})");
        Console.WriteLine($"AgentState: {session.AgentState} (source={session.StateSource ?? "none"}, attentionAt={session.AttentionAt?.ToString("O") ?? "none"})");
        Console.WriteLine($"WorkingDirectory: {session.WorkingDirectory}");
        Console.WriteLine($"Reason: {reason}");
        return 0;
    }

    private static async Task<int> WaitAsync(SessionClient client, string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("Usage: termfold wait <session-id> [--timeout <seconds>] [--state <idle|blocked|exited>]");
            return 2;
        }
        var id = args[0];
        var timeoutSeconds = 0;
        var targetState = "exited";
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--timeout" && i + 1 < args.Length && int.TryParse(args[++i], out var sec)) { timeoutSeconds = sec; }
            else if (args[i] == "--state" && i + 1 < args.Length) { targetState = args[++i]; }
        }

        using var cts = timeoutSeconds > 0 ? new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds)) : new CancellationTokenSource();
        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        bool Matches(SessionInfo s) => targetState == "exited"
            ? s.State == "exited"
            : s.State == "exited" || string.Equals(s.AgentState, targetState, StringComparison.OrdinalIgnoreCase);

        try
        {
            await client.SubscribeEventsAsync(ev =>
            {
                if (ev.Kind == "snapshot" && ev.Sessions is not null)
                {
                    var found = ev.Sessions.FirstOrDefault(s => s.Id == id);
                    if (found is null) { done.TrySetResult(1); cts.Cancel(); }
                    else if (Matches(found)) { done.TrySetResult(0); cts.Cancel(); }
                }
                else if (ev.Kind == "upsert" && ev.Session is { } s && s.Id == id && Matches(s))
                {
                    done.TrySetResult(0);
                    cts.Cancel();
                }
                else if (ev.Kind == "removed" && ev.SessionId == id)
                {
                    done.TrySetResult(targetState == "exited" ? 0 : 1);
                    cts.Cancel();
                }
                return Task.CompletedTask;
            }, cts.Token);
        }
        catch (OperationCanceledException) when (done.Task.IsCompleted) { }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Timed out waiting for session.");
            return 124;
        }
        return done.Task.IsCompleted ? await done.Task : 1;
    }

    private static async Task<int> EventsAsync(SessionClient client)
    {
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        try
        {
            await client.SubscribeEventsAsync(ev =>
            {
                Console.WriteLine(JsonSerializer.Serialize(ev, ProtocolJsonContext.Instance.SessionEvent));
                return Task.CompletedTask;
            }, cts.Token);
        }
        catch (OperationCanceledException) { }
        return 0;
    }

    private static async Task<int> SetStateAsync(SessionClient client, string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: termfold state <session-id> <unknown|idle|working|blocked> [--attention]");
            return 2;
        }
        var attention = args.Skip(2).Contains("--attention") ? DateTimeOffset.UtcNow : (DateTimeOffset?)null;
        var updated = await client.SetStateAsync(args[0], args[1], "hook", attention);
        Console.WriteLine($"{updated.Id}\t{updated.AgentState}");
        return 0;
    }

    private static int Integration(string[] args)
    {
        if (args.Length == 0 || args[0] != "install")
        {
            Console.Error.WriteLine("Usage: termfold integration install [pwsh|bash|claude] [--preview] [--uninstall]");
            return 2;
        }
        var rest = args[1..];
        var preview = rest.Contains("--preview");
        var uninstall = rest.Contains("--uninstall");
        var kind = rest.FirstOrDefault(a => !a.StartsWith('-'))?.ToLowerInvariant()
            ?? (OperatingSystem.IsWindows() ? "pwsh" : "bash");
        if (kind is not ("pwsh" or "bash" or "claude"))
        {
            Console.Error.WriteLine("Supported targets: pwsh, bash, claude");
            return 2;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var target = kind switch
        {
            "pwsh" => OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PowerShell", "Microsoft.PowerShell_profile.ps1")
                : Path.Combine(home, ".config", "powershell", "Microsoft.PowerShell_profile.ps1"),
            "bash" => Path.Combine(home, ".bashrc"),
            _ => Path.Combine(home, ".claude", "settings.json")
        };

        if (kind == "claude") return InstallClaudeHook(target, preview, uninstall);
        return InstallShellBlock(target, kind, preview, uninstall);
    }

    private static int InstallShellBlock(string path, string kind, bool preview, bool uninstall)
    {
        const string begin = "# >>> termfold integration >>>";
        const string end = "# <<< termfold integration <<<";
        var snippet = kind == "pwsh" ? PwshSnippet() : BashSnippet();
        var block = $"{begin}\n{snippet}\n{end}";
        var existing = File.Exists(path) ? File.ReadAllText(path) : "";
        string updated;
        var startIdx = existing.IndexOf(begin, StringComparison.Ordinal);
        var endIdx = startIdx >= 0 ? existing.IndexOf(end, startIdx, StringComparison.Ordinal) : -1;
        if (uninstall)
        {
            if (startIdx < 0 || endIdx < 0)
            {
                Console.WriteLine($"No TermFold integration block found in {path}.");
                return 0;
            }
            var after = endIdx + end.Length;
            while (after < existing.Length && (existing[after] == '\r' || existing[after] == '\n')) after++;
            updated = existing[..startIdx] + existing[after..];
        }
        else if (startIdx >= 0 && endIdx >= 0)
        {
            updated = existing[..startIdx] + block + existing[(endIdx + end.Length)..];
        }
        else
        {
            var sep = existing.Length == 0 || existing.EndsWith('\n') ? "" : "\n";
            updated = existing + sep + block + "\n";
        }

        if (preview)
        {
            Console.WriteLine($"Target: {path}");
            Console.WriteLine(uninstall ? "(uninstall preview)" : block);
            return 0;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, updated, new UTF8Encoding(false));
        Console.WriteLine($"{(uninstall ? "Removed" : "Installed")} {kind} integration in {path}");
        return 0;
    }

    private static int InstallClaudeHook(string path, bool preview, bool uninstall)
    {
        var root = File.Exists(path)
            ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))?.AsObject() ?? new System.Text.Json.Nodes.JsonObject()
            : new System.Text.Json.Nodes.JsonObject();
        var hooks = root["hooks"]?.AsObject() ?? new System.Text.Json.Nodes.JsonObject();
        if (!uninstall) root["hooks"] = hooks;

        foreach (var (eventName, command) in new[]
        {
            ("Notification", "termfold state \"$TERMFOLD_SESSION_ID\" blocked --attention"),
            ("Stop", "termfold state \"$TERMFOLD_SESSION_ID\" idle")
        })
        {
            var arr = hooks[eventName]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray();
            for (var i = arr.Count - 1; i >= 0; i--)
            {
                if (arr[i]?.ToJsonString().Contains("termfold state", StringComparison.Ordinal) == true)
                    arr.RemoveAt(i);
            }
            if (!uninstall)
            {
                arr.Add((System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject
                {
                    ["hooks"] = new System.Text.Json.Nodes.JsonArray(
                        new System.Text.Json.Nodes.JsonObject { ["type"] = "command", ["command"] = command })
                });
                hooks[eventName] = arr;
            }
            else if (arr.Count == 0) hooks.Remove(eventName);
        }
        if (uninstall && hooks.Count == 0) root.Remove("hooks");

        var json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        if (preview)
        {
            Console.WriteLine($"Target: {path}");
            Console.WriteLine(json);
            return 0;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json + "\n", new UTF8Encoding(false));
        Console.WriteLine($"{(uninstall ? "Removed" : "Installed")} Claude hooks in {path}");
        return 0;
    }

    private static string PwshSnippet() => """
        # Add to PowerShell $PROFILE for OSC 133 command boundaries:
        function prompt {
            $loc = $executionContext.SessionState.Path.CurrentLocation
            $code = if ($?) { 0 } else { 1 }
            $esc = [char]27
            "${esc}]133;D;${code}${esc}\${esc}]133;A${esc}\PS $loc> ${esc}]133;B${esc}\"
        }
        """;

    private static string BashSnippet() => """
        # Add to ~/.bashrc for OSC 133 command boundaries:
        __termfold_precmd() { local ec=$?; printf '\e]133;D;%s\a\e]133;A\a' "$ec"; }
        PROMPT_COMMAND="__termfold_precmd${PROMPT_COMMAND:+;$PROMPT_COMMAND}"
        PS0='\[\e]133;C\a\]'
        """;

    private static int PrintHookSnippet(string[] args)
    {
        var kind = args.FirstOrDefault()?.ToLowerInvariant() ?? "pwsh";
        switch (kind)
        {
            case "pwsh":
                Console.WriteLine(PwshSnippet());
                return 0;
            case "bash":
                Console.WriteLine(BashSnippet());
                return 0;
            case "claude":
                Console.WriteLine("""
                    {
                      "hooks": {
                        "Notification": [{ "hooks": [{ "type": "command", "command": "termfold state \"$TERMFOLD_SESSION_ID\" blocked --attention" }] }],
                        "Stop": [{ "hooks": [{ "type": "command", "command": "termfold state \"$TERMFOLD_SESSION_ID\" idle" }] }]
                      }
                    }
                    """);
                return 0;
            default:
                Console.Error.WriteLine("Supported snippets: pwsh, bash, claude");
                return 2;
        }
    }

    private static string? FindHostExecutable()
    {
        var name = OperatingSystem.IsWindows() ? "TermFold.SessionHost.exe" : "TermFold.SessionHost";
        var sibling = Path.Combine(AppContext.BaseDirectory, "host", name);
        if (File.Exists(sibling)) return sibling;
        var sameDir = Path.Combine(AppContext.BaseDirectory, name);
        return File.Exists(sameDir) ? sameDir : null;
    }
}
