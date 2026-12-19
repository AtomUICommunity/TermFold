# Local patches to Iciclecreek.Avalonia.Terminal

Vendored from <https://github.com/tomlm/Iciclecreek.Avalonia.Terminal> at **4.2.1** (imported in
`7f6c2fc`, release v0.2.22). Every change TermFold makes on top of upstream is listed here, so an
upgrade can re-apply them on purpose and a fix that upstream has since made can be dropped.

When you change a file in this folder, add a row. Prefer a change upstream would accept and send it there
too; keep TermFold-only behaviour behind an option the host sets rather than a hard-coded difference.

| Commit / release | Files | Change | Upstreamable |
| --- | --- | --- | --- |
| uncommitted (2026-12) | `TerminalView.Input.cs` | `TryHandleKeyboardSelection` stands aside when `_terminal.KittyKeyboardActive` is set so main-buffer AI agents (Claude Code, Codex, Gemini CLI) receive `Shift+Arrow` key sequences instead of having them intercepted as terminal selection | Yes |
| uncommitted (2026-12) | `TerminalView.Viewport.cs`, `TerminalControl.cs` | `BufferRowAtY`: exposes the absolute buffer row under a viewport Y coordinate so the host can find the OSC 133 command block under a right-click | Yes |
| uncommitted (2026-12) | `TerminalHighlightRule.cs` (new), `TerminalView.cs`, `TerminalView.Render.cs`, `TerminalControl.cs`, `TerminalControlTheme.axaml` | Trigger highlights: `HighlightRules` property, viewport-only cached regex matching with 20 ms timeout, semantic/hex colour resolution and translucent rounded background spans | Option |
| uncommitted (2026-12) | `TerminalView.cs`, `TerminalView.Render.cs`, `TerminalControl.cs`, `TerminalControlTheme.axaml`, `Skia/PictureLayer.cs` | `EnableImages` switch: Sixel/Kitty pictures are not drawn or uploaded when the host disables terminal images | Yes (option) |
| `c923123` v0.2.27 | `TerminalControlTheme.axaml` | Edge-to-edge terminal padding for the pane quick-action toolbar | Option |
| `4af6f80` v0.2.36 | `TerminalView.Pty.cs` | PTY output no longer raises IME surrounding-text notifications that cleared an active composition (Rime) | Yes |
| `9027ca4` v0.2.40 | `TerminalView.Viewport.cs` | Invalidate and re-sync the terminal size after the hosting workspace switches | Yes |
| `d8d65bd` v0.2.41 | `TerminalControl.cs`, `TerminalControlTheme.axaml`, `TerminalView.cs`, `TerminalView.Render.cs`, `TerminalView.Viewport.cs` | Symbol / Nerd Font fallback chain: cells the primary font lacks are drawn from the fallback font, fitted to the cell | Yes |
| `0a20594` v0.2.46 | `TerminalView.Mouse.cs`, `TerminalView.cs` | Right-click copy/paste suppresses the context menu | Option |
| uncommitted (2026-12) | `TerminalView.cs`, `TerminalView.Render.cs` | A private-use (Nerd Font / Powerline) icon followed by a blank of the same attributes takes that blank too and is fitted to two cells, as Windows Terminal draws it (`IsPrivateUseCodePoint`, `TryBuildFallbackGlyphRun(..., cellCount, ...)`) | Yes |
| uncommitted (2026-12) | `TerminalView.Render.cs` | `TerminalView.RegisterBundledFont`: a font the app ships can be named in the fallback chain (TermFold bundles Symbols Nerd Font Mono, so prompt icons draw with no Nerd Font installed) | Yes |
| uncommitted (2026-12) | `TerminalGestureTable.cs` (new), `TerminalView.cs`, `TerminalControl.cs`, `TerminalControlTheme.axaml` | `Gestures` property: the view's copy / paste / cut / select-input / zoom / scrollback keys come from a replaceable `TerminalGestureTable` (default `ForMode(ShortcutMode)`, the old fixed behaviour), so a host can let users rebind or remove them. The safety rules stay in the view: copy and cut need a selection, plain Ctrl+letter chords stand aside on the alternate screen | Yes (option) |
| uncommitted (2026-12) | `TerminalView.Mouse.cs` | A right-click forwarded to a mouse-reporting program (Claude Code copies / pastes on it) no longer also opens the host's context menu, as in Windows Terminal; the release check from v0.2.46 read its flag after clearing it and never ran | Yes |
| uncommitted (2026-12) | `BlockGlyphs.cs`, `TerminalView.Render.cs`, `TerminalView.cs` | Powerline half-circle caps (`U+E0B4..E0B7`) drawn as pixel-snapped vector arcs; non-separator PUA icons in the primary font fitted via `TryBuildFallbackGlyphRun`; two-cell PUA icons reserve a right-side gap before the next character | Yes |
| uncommitted (2026-12) | `TerminalView.cs`, `TerminalView.Render.cs` | Declared OSC 8 hyperlinks without an explicit SGR underline draw a subtle dotted underline (via `DrawUnderline`, keeping the `GlyphRun` fast path) | Yes |
| uncommitted (2026-12) | `TerminalView.Mouse.cs`, `TerminalView.cs` | A single click no longer starts a selection until the pointer leaves the pressed cell and moves past `DragThreshold` (4 px): a pixel of slip while clicking to focus left an invisible one-cell selection, so the next right-click copied a blank instead of pasting (and overwrote the clipboard). A right-click over a whitespace-only selection now clears it and pastes | Yes |
| uncommitted (2026-12) | `TerminalView.ShellState.cs` | Keyboard encodings a program asked for (Kitty flags, xterm modifyOtherKeys) are turned off when a new session is installed and when an OSC 133 prompt arrives with Kitty still on: an agent that ended without undoing them left the shell receiving keys it could not read (no typing, Esc ignored). TermFold's shell hooks also emit the reset at every prompt | Yes |
| uncommitted (2026-12) | `TerminalView.cs`, `TerminalView.Input.cs` | Escape goes as a win32 INPUT_RECORD only while ConPTY has asked for win32-input-mode. The control sent it that way on every Windows host, so under a ConPTY that never asks (the Windows 10 system one) programs got the text `ESC[27;0;27;1;32;1_` and Escape did nothing (Gemini CLI, Claude Code `/usage`) | Yes |
| uncommitted (2026-12) | `TerminalView.Mouse.cs` | Alternate Scroll: when on the alternate screen without mouse tracking (and Shift is not held), mouse wheel notches translate to Up/Down arrow key sequences via `GenerateKeyInput`, matching Windows Terminal so TUI apps (`opencode`, `less`, `git log`) scroll with the wheel | Yes |
| uncommitted (2026-12) | `TerminalView.Render.cs`, `BufferCellExtensions.cs` | Backported from upstream 4.3.0+ (`f7016ae`, `f589136`): dispose fallback glyph probe `GlyphRun` (`using var probe`) and stop forcing `FontWeight.Thin` on dim/faint SGR 2 text | Yes (upstream) |
| uncommitted (2026-12) | `TerminalRenderThrottle.cs` | Inspired by `avalonia-terminal` & `devolutions-terminal`: replace per-frame `Task.Delay` async allocations with a reusable `DispatcherTimer` and post flushes at `DispatcherPriority.Input` so sustained PTY floods do not starve Ctrl+C/input | Yes |

Earlier fixes folded into the initial import (`7f6c2fc`): CJK baseline alignment, Win32 pwsh keyboard
selection, Rime IME Shift+symbol, tray replay DA1 leak. Diff the import against upstream 4.2.1 to see them.
