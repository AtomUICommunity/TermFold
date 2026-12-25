# AtomUI ecosystem listing: TermFold (English)

Everything below the divider is the body of the detail page and can be pasted as is.

---

A cross-platform terminal workspace for running multiple AI agents, built with Avalonia and AtomUI. Sessions keep running after you close the window, with split panes, attention alerts, Git review, and SSH/SFTP in one place, all scriptable through a CLI and MCP.

TermFold is a desktop terminal workspace designed for parallel work and AI coding agents. When you have several agents, a dev server, and a queue of builds open at once, it answers two questions: which pane is waiting for you, and whether your work is still running after you close the window.

It separates the interface from the terminal processes. Every session runs in a dedicated background host, so builds, dev servers, and agents carry on after you quit the UI, and you can pick up where you left off when you reopen it. The interface is built on .NET 10, Avalonia 12, and AtomUI 6.4. Release packages are compiled with Native AOT and need no separate .NET runtime.

## Capabilities

- **Sessions outlive the UI**: **Quit UI** closes only the window. Sessions stay in the background host, and TermFold reconnects and replays recent output when you reopen it.
- **Needs Attention inbox**: sessions that are waiting for input or have failed are gathered in the sidebar, and `Ctrl+Shift+J` jumps to the next one. Background terminals can send system notifications; on Windows, clicking one takes you to its pane.
- **Made for AI agents**: presets for Claude Code, Codex, Gemini CLI, OpenCode, Aider, and Copilot CLI. With their integrations installed, the first three report the state of each turn and their conversation ID, so you can resume the same conversation even after a reboot.
- **Scriptable CLI and MCP**: list, create, read, write to, and wait for sessions with the `termfold` command. `termfold mcp` offers session tools to any agent that supports MCP.
- **Workspaces and split panes**: organize workspaces by project folder, with nested splits, drag-to-rearrange, single-pane zoom, broadcast input, and multiple windows.
- **Git review and worktrees**: view diffs, stage, and commit in a slide-out drawer, or send a diff straight to an agent. Run parallel tasks in separate worktrees, then merge them or open a PR.
- **SSH and SFTP**: hosts are read from `~/.ssh/config`. An SFTP file panel opens beside the terminal, with drag-and-drop upload, automatic upload of local edits, and reconnection. WSL and Git Bash are supported on Windows.

## Walkthrough

Here is an everyday development workspace. The left pane runs tests and lists sessions with `termfold list`, the dev server is at the top right, and the release script at the bottom right has stopped for deployment approval. The script raised the alert with a single `termfold notify --attention`, which put it in the sidebar's Needs Attention inbox.

![TermFold workspace](https://cdn.jsdelivr.net/gh/AtomUICommunity/TermFold@main/docs/atomui-ecosystem/images/en/01-workspace.png)

*Figure 1: Three sessions side by side, with the release script awaiting approval listed under Needs Attention.*

When you have several workspaces, hold `Ctrl` and press `Tab` to open the switcher, with the most recently used workspaces first. Each card draws the split layout of its workspace and lists its terminals, with an orange mark on sessions that need attention. Release `Ctrl` to switch, or press `↑` / `↓` to move to another project.

![Workspace switcher](https://cdn.jsdelivr.net/gh/AtomUICommunity/TermFold@main/docs/atomui-ecosystem/images/en/05-workspace-switcher.png)

*Figure 2: Hold `Ctrl+Tab` to preview the layout and state of every workspace instead of visiting each one.*

Click the branch name in the status bar to open the Git review drawer. After reading the changes, you can stage and commit them, or send the diff to a running agent.

![Git diff review](https://cdn.jsdelivr.net/gh/AtomUICommunity/TermFold@main/docs/atomui-ecosystem/images/en/02-git-review.png)

*Figure 3: View diffs, stage, and commit without leaving the terminal.*

Common actions live in the command palette. Type `!` for sessions that need attention, `#` for command templates, and `>` for command history.

The default keys follow Windows Terminal conventions: `Ctrl+Shift+P` opens the command palette, `Alt+Shift++` / `Alt+Shift+-` split panes, and `Ctrl+K` turns natural language into a command. Every shortcut can be customized, and macOS uses the matching `⌘` keys. See the repository README for the full list.

![Command palette](https://cdn.jsdelivr.net/gh/AtomUICommunity/TermFold@main/docs/atomui-ecosystem/images/en/03-command-palette.png)

*Figure 4: Splits, new terminals, search, and session actions in the command palette.*

There are five color themes, and you can switch between dark and light at any time. Terminal colors change with the interface.

![Light theme](https://cdn.jsdelivr.net/gh/AtomUICommunity/TermFold@main/docs/atomui-ecosystem/images/en/04-light-theme.png)

*Figure 5: The same workspace in the light theme.*

## How it works

```text
TermFold.Desktop (Avalonia + AtomUI)    ──┐
termfold CLI / MCP (scripts and agents) ──┼──▶ TermFold.SessionHost ──▶ Shell / Agent / SSH
                                          │     background process that owns every PTY
     Named pipe (Windows) / Unix socket ──┘
```

The interface and the CLI reach the session host through the same local protocol, so a script can write to a terminal without taking the connection away from the interface. The host reads the working directory, command boundaries, exit codes, progress, and agent state from standard OSC sequences. It doesn't need screenshots or guesses about what is on screen.

## Quick start

Download a package from [Releases](https://github.com/AtomUICommunity/TermFold/releases), add a project folder, and open a terminal. To have an agent report its state, preview the integration and then install it:

```powershell
termfold integration install claude --preview
termfold integration install claude
```

Control sessions from a script or another agent:

```powershell
termfold list --compact
termfold new --split . --dir right -- npm run dev
termfold send <session-id> "dotnet test" --enter
termfold wait <session-id> --state idle --timeout 120
termfold read <session-id> --lines 40
```

Building from source requires the .NET 10 SDK and PowerShell 7:

```powershell
dotnet build TermFold.slnx -c Release
```

## When to use it

- **Running several AI coding agents at once**: see which one is waiting for approval without checking each window.
- **Long-running work**: builds, tests, and dev servers no longer stop when the window closes.
- **Letting scripts or agents drive terminals**: create, write to, wait for, and read sessions through the CLI or MCP.
- **Mixed local and remote development**: keep PowerShell, WSL, Git Bash, and SSH in one workspace.

## Limitations

- TermFold is evolving quickly. Windows 10/11 x64 is currently the best-tested platform.
- Linux packages are x64 only: deb, rpm, Arch, and tar.gz. Testing on native Linux desktops is still in progress.
- macOS packages are for Apple Silicon only and haven't been verified on real hardware. The latest release with macOS packages is 0.3.3.
- Release packages aren't code-signed yet, so your system may show a security prompt on first launch.
- Background sessions survive restarting the interface, but processes don't survive a system reboot. After a reboot, TermFold reopens the terminals, and supported agents can resume their conversations.
- TermFold is licensed under LGPL-3.0-or-later.
