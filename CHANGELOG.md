# Changelog

Each version is a `## X.Y.Z - YYYY-MM-DD` heading followed by `- ` items. The app shows the latest
entries on its About page and the release workflow uses the matching section as the GitHub release
notes, so add the new version here (and in CHANGELOG.zh-CN.md / CHANGELOG.zh-TW.md) before tagging.

## 0.3.5-preview.4 - 2026-12-31
- Terminals that already ended are not run again after a restart; only interrupted ones are restored, and damaged state files no longer cost the saved output.
- Updating and uninstalling touch only TermFold's own files. The download is verified and unpacked before any terminal is stopped, and an update that does not start is rolled back. A portable Linux copy is updated in place.
- "Working" and "Needs you" are shown only for known agents and shell integration. Plain terminals no longer look busy, `Permission denied` no longer raises a notification, and the endless animation that kept a CPU core about 10% busy is gone.
- SFTP asks before it overwrites a file of the same name, stays on the host you see, keeps the original name when you edit online, and works with `ssh -l`.
- Git actions stay in the repository you are looking at when you switch panes, long commits are no longer cut off after 10 seconds, and paths are quoted before they reach a terminal.
- Settings no longer overwrite each other between windows. "Reset" now covers only the current page, asks first, can be undone and never touches keys, proxy or environment variables.
- Importing shows what will change before it does, and can be undone. Exports, logs and diagnostics leave out user names and passwords in addresses.
- Installing or removing agent hooks changes only TermFold's own entry and gives the file back unchanged. An existing Codex `notify` program keeps running, now also when you install with `termfold integration install codex`, which used to refuse.
- `termfold list --json`, `events` and `explain --json` no longer print arguments and environment; add `--full` for the previous output. `termfold wait` exits with 0 when the state is reached, 3 when the terminal ended first, 4 when it was removed, 124 on timeout and 2 for a wrong argument. `termfold new --cwd` accepts relative paths.
- `termfold mcp` answers while it waits for a terminal and can cancel a wait.
- When a paste or command cannot be written to a terminal in a broadcast, the message names that terminal.
- The keyboard focus follows the pane you see after zooming, splitting and jumping, and "next terminal waiting for you" reaches every one of them.
- Notices with a button wait for each other instead of being replaced, settings search says when nothing matches, icon buttons have names for screen readers, and side panels no longer squeeze the terminal in a small window.
- Saving the region check no longer clears SSH settings, and the check for Claude is off until you turn it on. Finish your tasks and quit TermFold before upgrading so the background host is replaced.

## 0.3.5-preview.3 - 2026-12-31
- SFTP online editing no longer overwrites a remote file that someone else changed: it tells you, and you can choose Force Upload from the file's right-click menu. Switching panes keeps the edit in sync, and changes that were not uploaded stay in the local copy.
- Failed SFTP transfers are reported as failures instead of successes, and host metrics resume when the SFTP panel is shown again.
- "Fill Terminal" in error diagnosis fills in only the suggested command and never runs it. Keys and passwords in common formats are masked before terminal output goes to the diagnosis tool.
- Sending a Git diff to a terminal now follows the multi-line paste confirmation, so a shell cannot run its lines unasked.
- Fixed the last output and the exit of a terminal getting lost when it is restarted from elsewhere, for example with `termfold restart`. Finish your tasks and quit TermFold before upgrading so the background host is replaced.

## 0.3.5-preview.2 - 2026-12-31
- Upgraded to AtomUI 6.4.2: text, caret and selection stay vertically centered in single-line inputs, and drop-down lists fit the space available instead of covering the input.
- Full configuration exports no longer contain the AI API key, and importing one keeps the key already set on this computer. Files exported by earlier versions may contain the key in plain text: delete them or keep them private.

## 0.3.5-preview.1 - 2026-12-26
- Fixed the whole conversation being cleared and printed again over and over in Antigravity CLI, for example after closing `/usage` with `Esc`: the scrollbar no longer changes the terminal width when it appears or disappears.

## 0.3.4 - 2026-12-24
- Recently used workspaces stay loaded, so switching back shows their terminals at once. Set how many to keep in Settings > Terminal; each one uses more memory.
- Fixed a terminal that could stop updating for good after a lot of output, and `Ctrl+Enter` / `Shift+Enter` in Claude Code, Codex and Gemini CLI on Windows. Finish your tasks and quit TermFold before upgrading so the background host is replaced.
- Pasted text has control characters removed, and "don't ask again" covers only the current process. File paths and screenshots are pasted only into the pane you paste in, with a warning when that pane is remote. Failed copies and pastes are reported.
- `Ctrl+C` copies a selection once; release it and press again to interrupt the program.
- File paths and file links in terminal output can be clicked. Programs and scripts are shown in their folder instead of being run.
- Panes show progress bars (`OSC 9;4`), and clicking a Windows notification opens its terminal.
- Added `termfold mcp`, a local MCP server for controlling sessions, plus Gemini CLI and zsh integrations. SSH started inside a shell is now also detected on macOS and Linux.
- Downloaded updates can be installed straight from the download window.
- Upgraded to AtomUI 6.4.0 and Avalonia 12.2.2. Interface animations now stop when Windows or macOS asks for reduced motion.

## 0.3.4-preview.4 - 2026-12-22
- Fixed `Ctrl+Enter` and `Shift+Enter` in Windows terminals running Kitty-aware agents (Claude Code, Codex, Gemini CLI): modified `Enter` now sends Kitty CSI-u sequences instead of Win32 input records that ConPTY turned into newline/plain Enter.
- Upgraded AtomUI to `6.4.0-preview.2` (compact input/form layout fixes, editable ComboBox caret and dropdown toggle fixes, macOS multi-monitor resize smoothness).

## 0.3.4-preview.3 - 2026-12-22
- Recently used workspaces stay loaded, so switching back shows their terminals at once. Set how many to keep in Settings > Terminal (default 2, 0 releases them as before); each one uses more memory.
- Fixed a terminal that could stop updating for good after a program printed a lot of output at once. Restart the background host after upgrading.
- File paths and file links in terminal output can be clicked, including those printed by Antigravity CLI. Programs and scripts are shown in their folder instead of being run.
- Pasting reads the clipboard once instead of twice. Copy and paste steps slower than 100 ms are written to the log, without their content.
- Reopening a terminal with long output restores its input modes.

## 0.3.4-preview.2 - 2026-12-21
- Preview builds now show a `PREVIEW` badge next to the title bar brand name, along with `TermFold Preview` in the window title and tray tooltip.
- Aligned edge button tooltips (pane header, title bar, status bar, find bar, SFTP and Git drawers) with `EdgeAligned` placement and `IsPointAtCenter` so tooltip arrows point directly at their buttons.

## 0.3.4-preview.1 - 2026-12-21
- Test build on AtomUI 6.4.0-preview.1 and Avalonia 12.2.2. Report any visual or interaction differences from 0.3.3.
- Once an update is downloaded and verified, install it straight from the download window, or choose Later and install from the status bar.

## 0.3.3 - 2026-12-20
- Windows setup and uninstall now wait for active sessions. Finish your tasks and quit TermFold before upgrading. Setup preserves the directory when display scaling changes.
- Fixed CLI cold start with captured output and Linux working directory recovery. SSH retries follow sessions between windows, and the sidebar filter retains focus.
- Known issue — a self-contained Linux desktop verification build aborted at startup under WSL2/Xvfb. Native Linux desktop behavior remains unverified.

## 0.3.2 - 2026-12-20
- Quit and update check running tasks across windows. Finish tasks and quit the old background host before upgrading from 0.3.1.
- Choose broadcast recipients within one workspace. Failed reopen attempts keep their history entry. SSH retries stop after three rapid failures.
- Deleted presets stay removed. Command history supports cleanup and faster lookup. Use `termfold list --compact` for a shorter list.

## 0.3.1 - 2026-12-19
- Inline AI command bar (`Ctrl+K` / `Cmd+K`): press `Ctrl+K` in any pane to describe a command in natural language and insert the generated single-line command safely at the prompt without auto-executing; supports any OpenAI-compatible HTTP endpoint (DeepSeek, OpenAI, local Ollama, etc.) or falls back to the configured external CLI, with dangerous-command warnings and API key protection
- Search shortcut normalization: `Ctrl+F` now searches the active terminal pane and `Ctrl+Shift+F` filters projects/sessions on Windows and Linux (matching macOS `Cmd+F` / `Shift+Cmd+F` and VS Code); bare `Ctrl+F` and `Ctrl+K` automatically stand aside in alternate-screen programs (Vim, `less`, OpenCode) when the terminal has focus

## 0.3.0 - 2026-12-19
- OSC 133 command blocks: right-click or press `Ctrl+Shift+O` to copy the full output of a command block, copy command + output, rerun the command, or inspect long output in a viewer
- Multi-window & tear-off workspaces: open secondary windows (`Ctrl+Shift+Alt+N` / `--new-window`) or open any workspace in a new window while sharing a single persistent `TermFold.SessionHost` with exclusive session claims
- Git Worktree lifecycle closure: merge (with optional `--squash`), rebase onto target branch, and one-click Pull Request creation (GitHub, GitLab, Gitee) directly from the Worktree Manager
- Remote ops & triggers: SFTP local edit-and-sync (watches editor saves with SHA256 debounce and auto-uploads), SSH host groups & favorites, and viewport-cached in-terminal regex trigger highlighting
- Terminal & settings polish: Sixel/Kitty image protocol toggle, portable settings & snippets sync bundle export/import, `Shift+Arrow` passthrough for main-buffer AI agents using Kitty Keyboard Protocol, per-pane anchored `TerminalFindBar` with restored card styling, and wrapped paste confirmation preview

## 0.2.70 - 2026-12-19
- SSH & SFTP sidebar: automatic child `ssh` detection in PowerShell/Bash panes (zero-fork Win32 inspection), docked mutually exclusive right sidebar with live CPU/MEM bars, full keyboard navigation (Up/Down/Left/Right/Enter/Shift+F10/Esc), download progress/speed with Reveal in Explorer, and one-click SSH working directory sync
- Restored PowerShell sessions: fixed cursor row desync where typing appeared at the top line of a restored pane by clearing the visible viewport after moving history into scrollback and triggering a resize nudge for PSReadLine
- UI & UX polish: Git Diff drawer no longer covers the status bar, respects pin state and light/dark theme contrast; TerminalFindBar card styling; Escape closes all drawers/dialogs and returns focus to the active terminal; improved broadcast badge tokens, error-diagnose visibility, Worktree manager empty state, and command palette prefix hints (`!`/`#`/`>`)

## 0.2.69 - 2026-12-19
- Terminal control: added Alternate Scroll (translating mouse wheel to Up/Down arrows on alternate screen), reusable `DispatcherTimer` with `DispatcherPriority.Input` in `TerminalRenderThrottle`, fallback `GlyphRun` disposal, and SGR 2 faint weight fix
- Engine wiring & UX: configurable scrollback (default 10,000 lines), ligatures, cursor style/color, multi-line paste confirmation, hovered URL preview, ClearScreen, project favorites, regex/whole-word find bar, Zoom/Broadcast status badges, and move-pane-to-workspace
- AI Agent & Git workflows: OSC 133 auto-injection with prompt jumping and inline error explain, built-in Git Diff review drawer (including stage/unstage/commit), Worktree lifecycle manager, expanded agent presets & heuristic state tracking, and non-blocking Windows toast notifications
- Remote & Team: non-attaching `termfold send` RPC, SSH `Include` & SFTP sidebar with port/auth forwarding and reconnect, WSL `--cd` & OSC 7 mapping, command history/snippets (`#`/`>`), and project `.termfold.json` manifest & output triggers

## 0.2.68 - 2026-12-19
- Git Bash starts much faster on Windows (especially with endpoint security / DLP software): `--login` is no longer added by default when auto-discovering Git Bash or launching `git-bash.exe` inside the pane
- Git Bash prompt reporting (`__termfold_osc7`) now converts drive paths (`/c/...`, `/d/...`) in pure Bash instead of spawning `cygpath.exe` on every prompt, eliminating ~1s delay per prompt
- Non-login Git Bash sessions fall back `LANG` to UTF-8 when unset to avoid garbled non-ASCII output

## 0.2.67 - 2026-12-18
- Right-click pastes text copied outside TermFold: a tiny pointer move during the click no longer selects a blank cell and overwrites the clipboard
- Esc works again in Claude Code, Gemini CLI and other agents where the system's older ConPTY is in use (Windows 10)
- Keyboard modes an agent turned on and did not turn off (Kitty keys, modifyOtherKeys) are cleared when the shell prompt returns or a session is restored, so a terminal no longer stops accepting typing after an agent was cut off
- Git Bash is found wherever Git is installed (custom folder, scoop, portable Git), and a tool pointing at git-bash.exe now opens inside the pane instead of a separate window
- macOS: worktrees under symlinked folders (such as /var) are matched correctly

## 0.2.66 - 2026-12-18
- Codex, Claude Code and other programs that redraw only what changed no longer show a broken screen (numbers without their labels) after a long session is reopened: when the kept output no longer reaches back to the full draw, the terminal is asked to redraw the whole screen
- Output restored after a restart is moved into the scrollback before the new shell starts, so the new prompt is no longer drawn over it; restores with nothing typed in between no longer stack up their markers

## 0.2.65 - 2026-12-18
- Settings are reorganized into eight pages listed down the left side (General, Appearance, Terminal, Workspace, Notifications, Sessions & recovery, Network & environment, Advanced), each split into short groups, with a search box that narrows the pages to matching settings; tools, data, PATH and update entries read as a description with a button
- Restore after restart "Never" now keeps workspaces and split layouts: restored terminals stay as exited panes you can restart instead of being closed, so workspaces no longer disappear after a reboot

## 0.2.64 - 2026-12-18
- Hold Ctrl+Tab for a workspace switcher, as Alt+Tab works: each press moves the pick and releasing Ctrl switches once, so the workspaces in between are no longer opened; a quick tap goes straight back to the previous workspace. Cards draw each workspace's split layout to scale with every terminal's status and folder (shortened, last folder always whole)
- Up/Down in the switcher moves to another project's workspaces, and holding Ctrl+Shift+] / [ lists the projects; settings choose most-recent or sidebar order, include every project, or switch at once without a panel
- With the sidebar hidden, the status bar shows a chip per workspace with its status (working, finished, waiting for you); click one to switch
- While the window is in front, a notice says when a terminal in another workspace finishes or needs you, with a button that goes there
- Project folders show an open or closed folder icon, and OSC 8 links get a subtle dotted underline

## 0.2.63 - 2026-12-18
- Powerline rounded caps (`U+E0B4`..`U+E0B7`) now match the row height cleanly with no top or bottom step, and prompt icons keep a breathing gap instead of overlapping adjacent text
- Dark themes keep original foreground colors on colored prompt segments (such as white text on orange or blue) instead of forcing them to black, while light themes keep minimum contrast protection
- Sidebar and pane right-click menus render dividers as separator lines rather than blank menu items

## 0.2.62 - 2026-12-18
- Launching TermFold from another terminal tab, the app menu or autostart on Linux and macOS now brings the existing window to the front instead of opening a second one

## 0.2.61 - 2026-12-18
- Every shortcut can be changed: a command can have several keys or none, including copy and paste inside the terminal, Ctrl+Alt+1..8, Alt+Enter and the Enter / Ctrl+Enter / Esc keys of an exited pane; key hints across the app follow your bindings, and the shortcut editor adds, removes, filters and resets per row
- Right-clicking in a program that uses the mouse (Claude Code) leaves the click to the program: copy or paste happens there without TermFold's pane menu also opening
- Jump to the next terminal waiting for you with Ctrl+Shift+J (⇧⌘U on macOS); projects show how many terminals wait, and the inbox shows the agent's own question
- Notifications on Windows, macOS and Linux; clicking one opens that terminal, and the taskbar button flashes when an agent needs an answer (both can be turned off in Settings)
- Resume an agent's conversation after it exits or after a restart: Claude Code and Codex panes get a Resume button and Ctrl+Enter
- Terminal output survives a reboot: recent output is restored above the new session (on by default, can be turned off)
- A usage limit an agent prints (Claude Code, Codex) shows on its pane with the time it resets
- `termfold integration install claude` / `codex` reports agent state through hooks; new `termfold read`, `termfold notify` and `termfold new --split`; OSC 777 and OSC 7501 are understood
- New terminal in a Git worktree, with a prompt to clean it up after the last terminal closes; uncommitted files and unmerged commits are kept
- Layout templates keep the whole split tree with each pane's tool and folder, and can be imported and exported
- Drag a pane's title bar to swap panes or split beside another one; drag workspaces in the sidebar to reorder them
- Clicking the update icon downloads the update in the background without a dialog

## 0.2.60 - 2026-12-17
- Less memory: switching and reopening workspaces no longer makes memory climb; with four terminals it settles about 50 MB lower than before
- Low memory mode (Settings > Appearance, Windows): draws the window without the GPU for about a third less memory, at a little more CPU; applies after reopening TermFold, and window materials are unavailable while it is on
- The background host no longer stops when it starts slowly: a readiness check that gave up at the wrong moment could end the host and its terminals ("Session host did not become ready")
- A terminal created while the session list was refreshing could lose its pane and keep running unseen
- Git status is not polled while the window is minimized and refreshes as soon as it is restored
- The sidebar's tool menu no longer relies on reflection, which the native build could trim

## 0.2.59 - 2026-12-17
- Rename dialogs: clicking into the name field no longer stops the arrow keys, Backspace and Delete from working (project alias, workspace and every other form field)
- Prompt icons (Oh My Posh, Starship, Powerline) show without installing any font: the Nerd Fonts symbol font now ships with TermFold, and a Nerd Font you installed is still used first
- The title bar shows the project's alias, with its folder in the tooltip
- A folder that is already a project cannot be added, moved to or saved again under another project; the message names the project that has it
- Project, workspace and terminal names share one limit of 80 characters
- The sidebar keeps the same project order while running as after a restart (favorites first, then by name), and removing a project from its settings asks only once
- New "Apply Windows Terminal look" button in terminal settings (Cascadia Mono 12pt, Campbell colors, 8px padding), and the terminal padding is now a setting
- Chinese wording: the sidebar section is called Projects (项目 / 專案) throughout

## 0.2.58 - 2026-12-17
- The check-updates and Git icons return upright when their spin stops, instead of staying tilted

## 0.2.57 - 2026-12-17
- Renaming a project (and every other form dialog) puts the caret in the first field, so Backspace, Delete and the arrow keys work again
- Nerd Font icons in prompts such as Oh My Posh show up even when the installed Nerd Font's name does not say so (Maple Mono NF CN and other patched fonts)
- Small status motion: the update and Git icons spin while they work, the host status and a busy pane's dot pulse, and new attention entries flash briefly; all follow the animation setting
- Installer: rounded window corners on Windows 10, a sweeping highlight on the progress bar and a check mark that draws itself when setup finishes

## 0.2.56 - 2026-12-17
- Sidebar context menus also stay open when an agent starts waiting for you and an attention entry appears above them
- macOS packaging retries when the disk image tool is briefly busy

## 0.2.55 - 2026-12-17
- Context menus and hover in the sidebar no longer close while an agent (Claude Code and others) is running: rows that did not change are kept instead of rebuilt
- Updates check GitHub first; the Gitee mirror is used for the download only when it has that exact version

## 0.2.54 - 2026-12-17
- The About page shows release notes in the interface language instead of always English
- Updates no longer see an outdated version on the Gitee mirror: old update manifests are removed and the mirror checks what it serves
- The Gitee mirror carries only the Windows update package, so it finishes in minutes; other packages download from GitHub

## 0.2.53 - 2026-12-17
- New About page: version, system and data folder, recent release notes, and links to GitHub, the Gitee mirror and issues
- After an update, a notice offers to show what changed
- Release notes on GitHub now come from this changelog
- Gitee mirror runs again after each release
- The command palette search box is shown as a proper input field again

## 0.2.52 - 2026-12-17
- Settings apply as you edit them, with no Save button and no stutter
- Interface animations (notices, new panes, exit banner, dialogs) with a setting to turn them off
- 9 more interface themes and 19 terminal colour schemes: Windows Terminal, Ubuntu, GNOME, macOS, Nord, Solarized, Dracula, Catppuccin, Gruvbox and more
- Command palette: search box at the top, frequently used commands first
- Updates jump straight to the newest version, whichever mirror has it
- Linux: typing `exit` closes the terminal again
- Nerd Font icons are drawn at full size, as in Windows Terminal

## 0.2.51 - 2026-12-16
- Faster release pipeline; the Gitee mirror now carries only release packages and resumes interrupted uploads

## 0.2.50 - 2026-12-16
- Settings tabs stay in place while scrolling; removed an empty gap above forms

## 0.2.49 - 2026-12-16
- More reliable Gitee mirror uploads for large packages

## 0.2.48 - 2026-12-16
- Gitee mirror upload fixes and faster CI

## 0.2.47 - 2026-12-16
- Gitee mirror uploads no longer hang on a stalled connection
