using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices;
using TermFold.Protocol;
using TermFold.Data;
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
        // Hooks run inside an agent's turn: they must answer fast and never fail the agent.
        if (args[0] == "hook") return await AgentHooks.RunAsync(pipeName, args[1..]);
        var profile = HostProfile.Resolve(HostProfile.ResolveDataDirectory());
        using var client = new SessionClient(new SessionClientOptions
        {
            PipeName = profile.PipeName, StatePath = profile.StatePath, LogPath = profile.LogPath,
            ReplayEnabled = profile.ReplayEnabled, LogEnabled = profile.LogEnabled, PersistScrollback = profile.PersistScrollback,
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
                "events" => await EventsAsync(client, args[1..]),
                "state" => await SetStateAsync(client, args[1..]),
                "read" => await ReadAsync(client, args[1..]),
                "notify" => await NotifyAsync(client, args[1..]),
                "explain" => await ExplainAsync(client, args[1..]),
                "integration" => Integration(args[1..]),
                "hook-snippet" => PrintHookSnippet(args[1..]),
                "mcp" => await McpServer.RunAsync(client),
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
              termfold list [--json [--full] | --compact]
              termfold new [--name <name>] [--cwd <dir>] [--project <id>] [--split <session-id> [--dir right|down]] [--] <executable> [args...]
              termfold send <session-id> <text> [--enter]
              termfold read <session-id> [--lines <n>]
              termfold notify [<session-id>] <message> [--attention]
              termfold stop <session-id>
              termfold restart <session-id> [--resume]
              termfold wait <session-id> [--timeout <seconds>] [--state <idle|working|blocked|done|exited>]
              termfold events [--full]
              termfold state <session-id> <unknown|idle|working|blocked|done> [--attention]
              termfold explain <session-id> [--json [--full]]
              termfold integration install [pwsh|bash|zsh|claude|codex|gemini] [--preview] [--uninstall]
              termfold hook <claude|codex|gemini> [<event>] (called by agent hooks; reads the agent's JSON)
              termfold hook-snippet [pwsh|bash|zsh|claude|codex|gemini]
              termfold mcp                                (run stdio MCP server exposing session tools)

            JSON output leaves out arguments and environment, which can hold secrets; --full includes them.
            wait exits with 0 when the state is reached, 3 when the terminal ended first, 4 when it was removed or does
            not exist, 124 on timeout and 2 for wrong arguments.

            Inside a TermFold terminal, <session-id> may be omitted where shown in brackets: $TERMFOLD_SESSION_ID is used.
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
            Console.WriteLine(args.Contains("--full")
                ? JsonSerializer.Serialize(sessions.ToList(), ProtocolJsonContext.Complete.ListSessionInfo)
                : SessionSummary.Json(sessions).ToJsonString());
            return 0;
        }
        var compact = args.Contains("--compact");
        foreach (var line in SessionListFormatter.Lines(sessions, compact)) Console.WriteLine(line);
        return 0;
    }

    private static async Task<int> NewAsync(SessionClient client, string[] args)
    {
        string? name = null;
        string? cwd = null;
        string? projectId = null;
        string? splitOf = null;
        var direction = "right";
        var cmdStart = -1;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--") { cmdStart = i + 1; break; }
            if (args[i] == "--name" && i + 1 < args.Length) { name = args[++i]; }
            else if (args[i] == "--cwd" && i + 1 < args.Length) { cwd = args[++i]; }
            else if (args[i] == "--project" && i + 1 < args.Length) { projectId = args[++i]; }
            else if (args[i] == "--split" && i + 1 < args.Length) { splitOf = args[++i]; }
            else if (args[i] == "--dir" && i + 1 < args.Length) { direction = args[++i].ToLowerInvariant(); }
            else { cmdStart = i; break; }
        }
        if (cmdStart < 0 || cmdStart >= args.Length)
        {
            Console.Error.WriteLine("Missing executable.");
            return 2;
        }
        if (direction is not ("right" or "down"))
        {
            Console.Error.WriteLine("--dir must be right or down.");
            return 2;
        }
        // Windows can inherit the CLI's original pipe handles even when a child
        // redirects its streams. PowerShell then waits for host exit to see EOF.
        if (OperatingSystem.IsWindows())
        {
            foreach (var stream in new[] { -10, -11, -12 })
            {
                var handle = GetStdHandle(stream);
                if (handle != 0 && handle != -1) SetHandleInformation(handle, 1, 0);
            }
        }
        await client.EnsureHostAsync();
        SessionInfo? anchor = null;
        if (splitOf is not null)
        {
            if (splitOf == ".") splitOf = Environment.GetEnvironmentVariable("TERMFOLD_SESSION_ID");
            anchor = (await client.ListAsync()).FirstOrDefault(s => s.Id == splitOf);
            if (anchor is null)
            {
                Console.Error.WriteLine($"Session '{splitOf}' was not found.");
                return 1;
            }
        }
        var exe = args[cmdStart];
        var exeArgs = args[(cmdStart + 1)..];
        var session = await client.CreateAsync(new LaunchSpec
        {
            Name = name ?? Path.GetFileNameWithoutExtension(exe),
            // A split joins the anchor's project and starts in its folder unless told otherwise.
            ProjectId = projectId ?? anchor?.ProjectId,
            Executable = exe,
            Arguments = exeArgs,
            // The host runs in another folder, so a relative path is resolved here, where it was typed.
            WorkingDirectory = (cwd is null ? null : Path.GetFullPath(cwd)) ?? anchor?.WorkingDirectory ?? Environment.CurrentDirectory,
            PlaceNear = anchor?.Id,
            PlaceDirection = anchor is null ? null : direction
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
        var bytes = Encoding.UTF8.GetBytes(text);
        await client.WriteInputAsync(id, bytes);
        return 0;
    }

    private static async Task<int> ReadAsync(SessionClient client, string[] args)
    {
        var lines = 50;
        string? id = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--lines" && i + 1 < args.Length && int.TryParse(args[++i], out var n) && n > 0) lines = n;
            else if (!args[i].StartsWith('-')) id ??= args[i];
        }
        id ??= Environment.GetEnvironmentVariable("TERMFOLD_SESSION_ID");
        if (string.IsNullOrWhiteSpace(id))
        {
            Console.Error.WriteLine("Usage: termfold read <session-id> [--lines <n>]");
            return 2;
        }
        Console.WriteLine(await client.ReadAsync(id, lines));
        return 0;
    }

    private static async Task<int> NotifyAsync(SessionClient client, string[] args)
    {
        var attention = args.Contains("--attention");
        var positional = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
        var (id, message) = positional.Length switch
        {
            >= 2 => (positional[0], string.Join(' ', positional[1..])),
            1 => (Environment.GetEnvironmentVariable("TERMFOLD_SESSION_ID"), positional[0]),
            _ => (null, null)
        };
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(message))
        {
            Console.Error.WriteLine("Usage: termfold notify [<session-id>] <message> [--attention]");
            return 2;
        }
        var updated = await client.NotifyAsync(id, message, attention);
        Console.WriteLine($"{updated.Id}\t{updated.AgentState}");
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
            Console.WriteLine(args.Contains("--full")
                ? JsonSerializer.Serialize(session, ProtocolJsonContext.Complete.SessionInfo)
                : SessionSummary.Json(session).ToJsonString());
            return 0;
        }
        var reason = session.State == "exited"
            ? $"Process exited with code {session.ExitCode?.ToString() ?? "unknown"}."
            : session.AgentState switch
            {
                "blocked" => $"Agent reported blocked/needs-attention via {session.StateSource ?? "osc"}.",
                "done" => $"Agent finished its task and waits for the next one (source: {session.StateSource ?? "osc"}).",
                "working" => $"Agent/shell is actively executing a command (source: {session.StateSource ?? "osc"}).",
                "idle" => $"Prompt/agent is idle (source: {session.StateSource ?? "osc"}, last exit: {session.LastCommandExitCode?.ToString() ?? "none"}).",
                _ => "No OSC 133/633 or hook state signal received yet."
            };
        Console.WriteLine($"Id: {session.Id}");
        Console.WriteLine($"Name: {session.Name} (titleSource={session.TitleSource})");
        Console.WriteLine($"State: {session.State} (pid={session.Pid}, restored={session.RestoredFromState})");
        Console.WriteLine($"AgentState: {session.AgentState} (source={session.StateSource ?? "none"}, attentionAt={session.AttentionAt?.ToString("O") ?? "none"})");
        if (session.AgentSessionId is not null || session.AgentKind is not null)
            Console.WriteLine($"Agent: {session.AgentKind ?? "unknown"} (session={session.AgentSessionId ?? "not reported"})");
        if (session.Notice is not null) Console.WriteLine($"Notice: {session.Notice} (at {session.NoticeAt?.ToString("O") ?? "?"})");
        if (session.UsageLimit is not null) Console.WriteLine($"UsageLimit: resets {session.UsageLimit}");
        Console.WriteLine($"WorkingDirectory: {session.WorkingDirectory}");
        Console.WriteLine($"Reason: {reason}");
        return 0;
    }

    private static async Task<int> WaitAsync(SessionClient client, string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("Usage: termfold wait <session-id> [--timeout <seconds>] [--state <idle|working|blocked|done|exited>]");
            return 2;
        }
        var id = args[0];
        var timeoutSeconds = 0;
        var targetState = "exited";
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--timeout" && i + 1 < args.Length && int.TryParse(args[i + 1], out var sec) && sec >= 0)
            {
                timeoutSeconds = sec;
                i++;
            }
            else if (args[i] == "--state" && i + 1 < args.Length)
            {
                targetState = args[++i].ToLowerInvariant();
            }
            else
            {
                Console.Error.WriteLine($"Unexpected argument '{args[i]}'.");
                return 2;
            }
        }
        if (!SessionWait.States.Contains(targetState))
        {
            Console.Error.WriteLine($"Unknown state '{targetState}'. Use one of: {string.Join(", ", SessionWait.States)}.");
            return 2;
        }
        var result = await client.WaitAsync(id, targetState, timeoutSeconds > 0 ? TimeSpan.FromSeconds(timeoutSeconds) : null);
        if (result.Outcome != WaitOutcome.Reached)
        {
            Console.Error.WriteLine(SessionSummary.Describe(result, id, targetState));
        }
        return SessionSummary.ExitCode(result.Outcome);
    }

    private static async Task<int> EventsAsync(SessionClient client, string[] args)
    {
        var full = args.Contains("--full");
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        try
        {
            await client.SubscribeEventsAsync(ev =>
            {
                Console.WriteLine(full ? JsonSerializer.Serialize(ev, ProtocolJsonContext.Complete.SessionEvent) : SessionSummary.Json(ev).ToJsonString());
                return Task.CompletedTask;
            }, cts.Token, summarySnapshot: !full);
        }
        catch (OperationCanceledException) { }
        return 0;
    }

    private static async Task<int> SetStateAsync(SessionClient client, string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: termfold state <session-id> <unknown|idle|working|blocked|done> [--attention]");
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
            Console.Error.WriteLine("Usage: termfold integration install [pwsh|bash|zsh|claude|codex|gemini] [--preview] [--uninstall]");
            return 2;
        }
        var rest = args[1..];
        var preview = rest.Contains("--preview");
        var uninstall = rest.Contains("--uninstall");
        var kind = rest.FirstOrDefault(a => !a.StartsWith('-'))?.ToLowerInvariant()
            ?? (OperatingSystem.IsWindows() ? "pwsh" : "bash");
        if (kind is not ("pwsh" or "bash" or "zsh" or "claude" or "codex" or "gemini"))
        {
            Console.Error.WriteLine("Supported targets: pwsh, bash, zsh, claude, codex, gemini");
            return 2;
        }

        if (kind is "claude" or "codex" or "gemini")
        {
            return AgentHooks.Install(kind, AgentIntegration.PathOf(kind), preview, uninstall);
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var target = kind switch
        {
            "pwsh" => OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PowerShell", "Microsoft.PowerShell_profile.ps1")
                : Path.Combine(home, ".config", "powershell", "Microsoft.PowerShell_profile.ps1"),
            "zsh" => Path.Combine(home, ".zshrc"),
            _ => Path.Combine(home, ".bashrc")
        };
        return InstallShellBlock(target, kind, preview, uninstall);
    }

    private static int InstallShellBlock(string path, string kind, bool preview, bool uninstall)
    {
        const string begin = "# >>> termfold integration >>>";
        const string end = "# <<< termfold integration <<<";
        var snippet = kind switch
        {
            "pwsh" => PwshSnippet(),
            "zsh" => ZshSnippet(),
            _ => BashSnippet()
        };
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

    private static string PwshSnippet() => ShellScripts.PowerShell;

    private static string BashSnippet() => """
        # Add to ~/.bashrc for OSC 133 command boundaries:
        __termfold_precmd() { local ec=$?; printf '\e]133;D;%s\a\e]133;A\a' "$ec"; }
        PROMPT_COMMAND="__termfold_precmd${PROMPT_COMMAND:+;$PROMPT_COMMAND}"
        PS0='\[\e]133;C\a\]'
        """;

    private static string ZshSnippet() => """
        # Add to ~/.zshrc for OSC 133 command boundaries and OSC 7 directory tracking:
        __termfold_precmd() { local ec=$?; printf '\e]133;D;%s\a\e]133;A\a\e]7;file://%s%s\a' "$ec" "${HOST:-localhost}" "$PWD"; }
        __termfold_preexec() { printf '\e]133;C\a'; }
        autoload -Uz add-zsh-hook
        add-zsh-hook precmd __termfold_precmd
        add-zsh-hook preexec __termfold_preexec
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
            case "zsh":
                Console.WriteLine(ZshSnippet());
                return 0;
            case "claude":
                Console.WriteLine("{\n  \"hooks\": {\n" + string.Join(",\n", AgentHooks.ClaudeEvents.Select(e =>
                    $"    \"{e}\": [{{ \"hooks\": [{{ \"type\": \"command\", \"command\": \"termfold hook claude {e}\" }}] }}]")) + "\n  }\n}");
                return 0;
            case "gemini":
                Console.WriteLine("{\n  \"hooks\": {\n" + string.Join(",\n", AgentHooks.GeminiEvents.Select(e =>
                    $"    \"{e}\": [{{ \"hooks\": [{{ \"type\": \"command\", \"command\": \"termfold hook gemini {e}\" }}] }}]")) + "\n  }\n}");
                return 0;
            case "codex":
                Console.WriteLine("# ~/.codex/config.toml, before any [table]:\n" + AgentHooks.CodexNotifyLine);
                return 0;
            default:
                Console.Error.WriteLine("Supported snippets: pwsh, bash, zsh, claude, codex, gemini");
                return 2;
        }
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int stream);

    [DllImport("kernel32.dll")]
    private static extern int SetHandleInformation(nint handle, uint mask, uint flags);

    private static string? FindHostExecutable()
    {
        var name = OperatingSystem.IsWindows() ? "TermFold.SessionHost.exe" : "TermFold.SessionHost";
        var sibling = Path.Combine(AppContext.BaseDirectory, "host", name);
        if (File.Exists(sibling)) return sibling;
        var sameDir = Path.Combine(AppContext.BaseDirectory, name);
        if (File.Exists(sameDir)) return sameDir;
        // Published packages place cli/ and host/ side by side.
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        if (directory.Name != "cli" || directory.Parent is null) return null;
        var packaged = Path.Combine(directory.Parent.FullName, "host", name);
        return File.Exists(packaged) ? packaged : null;
    }
}
