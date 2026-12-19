using System.Globalization;
using System.Text;

namespace TermFold.SessionHost;

/// <summary>
/// Injects non-intrusive OSC 7 / OSC 9;9 shell integration for interactive shells
/// (PowerShell, Bash / Git Bash, Zsh) without modifying user profile files.
/// </summary>
internal static class ShellIntegration
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private static string IntegrationDir =>
        Path.Combine(Path.GetTempPath(), "termfold-shell-integration");

    public static (string[] CommandLine, Dictionary<string, string> Environment) Prepare(
        string executable, string[] originalArgs, Dictionary<string, string> env)
    {
        if (env.TryGetValue("TERMFOLD_SHELL_INTEGRATION", out var opt)
            && string.Equals(opt, "0", StringComparison.OrdinalIgnoreCase))
        {
            return (originalArgs, env);
        }

        var name = Path.GetFileNameWithoutExtension(executable).ToLowerInvariant();
        try
        {
            return name switch
            {
                "pwsh" or "powershell" => PreparePowerShell(originalArgs, env),
                "bash" => PrepareBash(originalArgs, env),
                "zsh" => PrepareZsh(originalArgs, env),
                _ => (originalArgs, env)
            };
        }
        catch
        {
            return (originalArgs, env);
        }
    }

    private static (string[] CommandLine, Dictionary<string, string> Environment) PreparePowerShell(
        string[] args, Dictionary<string, string> env)
    {
        foreach (var a in args)
        {
            if (a.Equals("-NoLogo", StringComparison.OrdinalIgnoreCase)
                || a.Equals("-NoExit", StringComparison.OrdinalIgnoreCase)
                || a.Equals("-STA", StringComparison.OrdinalIgnoreCase)
                || a.Equals("-MTA", StringComparison.OrdinalIgnoreCase))
                continue;
            return (args, env);
        }

        var scriptPath = EnsureFile("termfold-pwsh.ps1", """
            if (-not $global:__termfoldPromptHooked) {
                $global:__termfoldPromptHooked = $true
                $global:__termfoldOrigPrompt = $function:prompt
                function global:prompt {
                    $lastExit = if ($?) { 0 } elseif ($null -ne $LASTEXITCODE) { [int]$LASTEXITCODE } else { 1 }
                    [Console]::Write("$([char]27)]133;D;$lastExit$([char]7)$([char]27)]133;A$([char]7)")
                    # Back at the prompt: drop keyboard encodings (Kitty keys, modifyOtherKeys) that a program
                    # such as an agent turned on and did not turn off, or PowerShell receives keys it cannot read.
                    [Console]::Write("$([char]27)[=0;1u$([char]27)[<99u$([char]27)[>4m")
                    if ($PWD.Provider.Name -eq 'FileSystem') {
                        [Console]::Write("$([char]27)]9;9;$($PWD.ProviderPath)$([char]7)")
                    }
                    $text = if ($global:__termfoldOrigPrompt) {
                        & $global:__termfoldOrigPrompt
                    } else {
                        "PS $($executionContext.SessionState.Path.CurrentLocation)> "
                    }
                    return "$text$([char]27)]133;B$([char]7)"
                }
                try {
                    if (Get-Command Set-PSReadLineKeyHandler -ErrorAction SilentlyContinue) {
                        Set-PSReadLineKeyHandler -Key Enter -ScriptBlock {
                            [Console]::Write("$([char]27)]133;C$([char]7)")
                            [Microsoft.PowerShell.PSConsoleReadLine]::AcceptLine()
                        }
                    }
                } catch { }
            }
            """);

        var nextArgs = new List<string>(args.Length + 3);
        var hasNoExit = false;
        foreach (var a in args)
        {
            if (a.Equals("-NoExit", StringComparison.OrdinalIgnoreCase)) hasNoExit = true;
            nextArgs.Add(a);
        }
        if (!hasNoExit) nextArgs.Add("-NoExit");
        nextArgs.Add("-Command");
        nextArgs.Add($". '{scriptPath.Replace("'", "''")}'");
        return (nextArgs.ToArray(), env);
    }

    internal static (string[] CommandLine, Dictionary<string, string> Environment) PrepareBash(
        string[] args, Dictionary<string, string> env, CultureInfo? uiCulture = null)
    {
        var isLogin = false;
        foreach (var a in args)
        {
            if (a is "-l" or "--login") { isLogin = true; continue; }
            if (a is "-i" or "--interactive") continue;
            return (args, env);
        }

        var fallbackLang = (uiCulture ?? CultureInfo.CurrentUICulture).Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
            ? "zh_CN.UTF-8"
            : "en_US.UTF-8";
        var scriptPath = EnsureFile("termfold-bash.sh", $$"""
            if [ "${TERMFOLD_BASH_LOGIN:-0}" = "1" ]; then
              [ -r /etc/profile ] && . /etc/profile
              if [ -r ~/.bash_profile ]; then . ~/.bash_profile
              elif [ -r ~/.bash_login ]; then . ~/.bash_login
              elif [ -r ~/.profile ]; then . ~/.profile
              fi
            else
              export LANG="${LANG:-{{fallbackLang}}}"
              [ -r /etc/bash.bashrc ] && . /etc/bash.bashrc
              [ -r ~/.bashrc ] && . ~/.bashrc
            fi
            __termfold_osc7() {
              local ec=$?
              printf '\033]133;D;%s\007\033]133;A\007' "$ec"
              # Back at the prompt: drop keyboard encodings a program left on (Kitty keys, modifyOtherKeys).
              printf '\033[=0;1u\033[<99u\033[>4m'
              local p="$PWD"
              if [[ "$p" =~ ^/([a-zA-Z])(/.*)?$ ]]; then
                local d="${BASH_REMATCH[1]^^}"
                p="${d}:${BASH_REMATCH[2]:-/}"
                printf '\033]7;file://localhost/%s\007' "$p"
              elif command -v cygpath >/dev/null 2>&1; then
                p="$(cygpath -m "$PWD" 2>/dev/null || printf '%s' "$PWD")"
                printf '\033]7;file://localhost/%s\007' "${p#/}"
              else
                printf '\033]7;file://%s%s\007' "${HOSTNAME:-localhost}" "$p"
              fi
            }
            case ";${PROMPT_COMMAND:-};" in
              *";__termfold_osc7;"*) ;;
              *) PROMPT_COMMAND="__termfold_osc7${PROMPT_COMMAND:+;$PROMPT_COMMAND}" ;;
            esac
            case "${PS1:-}" in
              *'133;B'*) ;;
              *) PS1="${PS1-}\[\033]133;B\007\]" ;;
            esac
            case "${PS0:-}" in
              *'133;C'*) ;;
              *) PS0="${PS0-}\[\033]133;C\007\]" ;;
            esac
            """);

        if (isLogin) env["TERMFOLD_BASH_LOGIN"] = "1";
        var bashScript = scriptPath.Replace('\\', '/');
        return (["--init-file", bashScript, "-i"], env);
    }

    private static (string[] CommandLine, Dictionary<string, string> Environment) PrepareZsh(
        string[] args, Dictionary<string, string> env)
    {
        foreach (var a in args)
        {
            if (a is "-l" or "--login" or "-i" or "--interactive") continue;
            return (args, env);
        }

        var zshDir = Path.Combine(IntegrationDir, "zsh");
        Directory.CreateDirectory(zshDir);

        if (env.TryGetValue("ZDOTDIR", out var origZdot) && !string.IsNullOrWhiteSpace(origZdot))
            env["TERMFOLD_ORIG_ZDOTDIR"] = origZdot;
        else if (System.Environment.GetEnvironmentVariable("ZDOTDIR") is { Length: > 0 } sysZdot)
            env["TERMFOLD_ORIG_ZDOTDIR"] = sysZdot;

        env["ZDOTDIR"] = zshDir;

        EnsureFile(Path.Combine("zsh", ".zshenv"), """
            _tf_z="${TERMFOLD_ORIG_ZDOTDIR:-$HOME}"
            [ -r "$_tf_z/.zshenv" ] && ZDOTDIR="$_tf_z" . "$_tf_z/.zshenv"
            """);
        EnsureFile(Path.Combine("zsh", ".zprofile"), """
            _tf_z="${TERMFOLD_ORIG_ZDOTDIR:-$HOME}"
            [ -r "$_tf_z/.zprofile" ] && ZDOTDIR="$_tf_z" . "$_tf_z/.zprofile"
            """);
        EnsureFile(Path.Combine("zsh", ".zshrc"), """
            _tf_z="${TERMFOLD_ORIG_ZDOTDIR:-$HOME}"
            [ -r "$_tf_z/.zshrc" ] && ZDOTDIR="$_tf_z" . "$_tf_z/.zshrc"
            __termfold_osc7() {
              local ec=$?
              printf '\033]133;D;%s\007\033]133;A\007' "$ec"
              # Back at the prompt: drop keyboard encodings a program left on (Kitty keys, modifyOtherKeys).
              printf '\033[=0;1u\033[<99u\033[>4m'
              printf '\033]7;file://%s%s\007' "${HOST:-localhost}" "$PWD"
            }
            __termfold_preexec() {
              printf '\033]133;C\007'
            }
            typeset -ga precmd_functions preexec_functions
            (( ${precmd_functions[(Ie)__termfold_osc7]} )) || precmd_functions+=(__termfold_osc7)
            (( ${preexec_functions[(Ie)__termfold_preexec]} )) || preexec_functions+=(__termfold_preexec)
            case "${PS1-}" in
              *']133;B'*) ;;
              *) PS1="${PS1-}"$'%{\e]133;B\a%}' ;;
            esac
            """);
        EnsureFile(Path.Combine("zsh", ".zlogin"), """
            _tf_z="${TERMFOLD_ORIG_ZDOTDIR:-$HOME}"
            [ -r "$_tf_z/.zlogin" ] && ZDOTDIR="$_tf_z" . "$_tf_z/.zlogin"
            """);

        return (args, env);
    }

    private static string EnsureFile(string relativePath, string content)
    {
        var full = Path.Combine(IntegrationDir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var normalized = content.Replace("\r\n", "\n");
        if (File.Exists(full))
        {
            try
            {
                if (string.Equals(File.ReadAllText(full, Utf8NoBom), normalized, StringComparison.Ordinal))
                    return full;
            }
            catch { }
        }
        File.WriteAllText(full, normalized, Utf8NoBom);
        return full;
    }
}
