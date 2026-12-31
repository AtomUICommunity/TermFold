namespace TermFold.Protocol;

/// <summary>Shell integration that both the host (automatic) and the CLI (into a profile) install.</summary>
public static class ShellScripts
{
    /// <summary>
    /// Wraps the prompt that is already there, so Oh My Posh and Starship keep theirs, and reads <c>$?</c> before
    /// anything else runs. Loading it twice, from the profile and from the host, does nothing the second time.
    /// </summary>
    public const string PowerShell = """
        if (-not $global:__termfoldPromptHooked) {
            $global:__termfoldPromptHooked = $true
            $global:__termfoldOrigPrompt = $function:prompt
            function global:prompt {
                $lastExit = if ($?) { 0 } elseif ($LASTEXITCODE) { [int]$LASTEXITCODE } else { 1 }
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
        """;
}
