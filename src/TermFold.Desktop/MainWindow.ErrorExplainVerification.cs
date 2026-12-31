#if TERMFOLD_VERIFY
using Avalonia.Controls;
using Avalonia.Interactivity;
using TermFold.Data;
using TermFold.Protocol;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    /// <summary>Runs a diagnosis with a fake tool that answers with two commands, then fills the answer in.</summary>
    private async Task VerifyErrorExplainFillAsync(ProjectProfile project, string shell, List<string> created)
    {
        var windows = OperatingSystem.IsWindows();
        var folder = Directory.CreateTempSubdirectory("termfold-explain-").FullName;
        var promptFile = Path.Combine(folder, "prompt.txt");
        var script = Path.Combine(folder, windows ? "tool.ps1" : "tool.sh");
        // The commands print a word that their own text does not contain, so finding it proves that they ran.
        await File.WriteAllTextAsync(script, windows
            ? "[IO.File]::WriteAllText($args[0], [Console]::In.ReadToEnd())\n\"echo ('WB1_' + 'RAN')\"\n\"echo ('WB2_' + 'RAN')\"\n"
            : "cat > \"$1\"\necho \"printf '%s%s\\\\n' WB1_ RAN\"\necho \"printf '%s%s\\\\n' WB2_ RAN\"\n");
        var previousCommand = _settings.ErrorExplainCommand;
        var session = await _client.CreateAsync(new LaunchSpec
        {
            Name = "错误诊断填入验证", ProjectId = project.Id, Executable = shell,
            Arguments = windows ? ["-NoLogo", "-NoProfile"] : [], WorkingDirectory = project.Directory
        });
        created.Add(session.Id);
        try
        {
            _sessions = await ListWindowSessionsAsync();
            await SelectSessionAsync(session);
            var terminal = _terminals[session.Id];
            await terminal.SendInputAsync(windows
                ? "function prompt { '> ' }; echo ('WB_PASS' + 'WORD=hun' + 'ter2')\r"
                : "PS1='> '; printf '%s%s%s\\n' WB_PASS WORD=hun ter2\r");
            await UntilAsync(async () => await terminal.FindInBufferAsync("WB_PASSWORD=hunter2") > 0);

            _settings.ErrorExplainCommand = windows
                ? $"pwsh.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File '{script}' '{promptFile}'"
                : $"/bin/bash '{script}' '{promptFile}'";
            await ExplainLastErrorAsync(session.Id);
            var prompt = await File.ReadAllTextAsync(promptFile);
            if (prompt.Contains("hunter2", StringComparison.Ordinal) || !prompt.Contains("WB_PASSWORD=" + SecretRedactor.Mask, StringComparison.Ordinal))
            {
                throw new Exception("The diagnosis prompt was not masked as expected: " + prompt);
            }

            NoticeActionClick(C<AtomUI.Desktop.Controls.Button>("NoticeActionButton"), new RoutedEventArgs());
            await UntilAsync(async () => await terminal.FindInBufferAsync("WB1_") > 0);
            await Task.Delay(1000);
            if (await terminal.FindInBufferAsync("WB1_RAN") > 0 || await terminal.FindInBufferAsync("WB2_") > 0)
            {
                throw new Exception("Filling in the suggestion ran it or typed more than one line.");
            }
            await terminal.SendInputAsync("\r");
            await UntilAsync(async () => await terminal.FindInBufferAsync("WB1_RAN") > 0);
        }
        finally
        {
            _settings.ErrorExplainCommand = previousCommand;
            Directory.Delete(folder, recursive: true);
        }
        await CloseSessionAsync(session.Id);
    }

    /// <summary>Uses a separate panel and a closed local port, so no host is contacted.</summary>
    private static void VerifySftpMetricsResume()
    {
        const string host = "-p 1 127.0.0.1";
        var panel = new Controls.SftpSidebarPanel();
        try
        {
            panel.Open(host);
            if (panel.MetricsRunning)
            {
                throw new Exception("Host metrics started without being turned on.");
            }
            panel.FindControl<AtomUI.Desktop.Controls.CheckBox>("MetricsCheck")!.IsChecked = true;
            if (!panel.MetricsRunning)
            {
                throw new Exception("Turning host metrics on did not start them.");
            }
            panel.HidePanel();
            if (panel.MetricsRunning)
            {
                throw new Exception("Hiding the SFTP panel left its metrics running.");
            }
            panel.IsVisible = true;
            panel.Open(host);
            if (!panel.MetricsRunning)
            {
                throw new Exception("Showing the SFTP panel again did not resume its metrics.");
            }
        }
        finally
        {
            panel.HidePanel();
        }
    }
}
#endif
