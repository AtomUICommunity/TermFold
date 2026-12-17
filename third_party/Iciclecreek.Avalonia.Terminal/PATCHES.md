# Local patches to Iciclecreek.Avalonia.Terminal

Vendored from <https://github.com/tomlm/Iciclecreek.Avalonia.Terminal> at **4.2.1** (imported in
`7f6c2fc`, release v0.2.22). Every change TermFold makes on top of upstream is listed here, so an
upgrade can re-apply them on purpose and a fix that upstream has since made can be dropped.

When you change a file in this folder, add a row. Prefer a change upstream would accept and send it there
too; keep TermFold-only behaviour behind an option the host sets rather than a hard-coded difference.

| Commit / release | Files | Change | Upstreamable |
| --- | --- | --- | --- |
| `c923123` v0.2.27 | `TerminalControlTheme.axaml` | Edge-to-edge terminal padding for the pane quick-action toolbar | Option |
| `4af6f80` v0.2.36 | `TerminalView.Pty.cs` | PTY output no longer raises IME surrounding-text notifications that cleared an active composition (Rime) | Yes |
| `9027ca4` v0.2.40 | `TerminalView.Viewport.cs` | Invalidate and re-sync the terminal size after the hosting workspace switches | Yes |
| `d8d65bd` v0.2.41 | `TerminalControl.cs`, `TerminalControlTheme.axaml`, `TerminalView.cs`, `TerminalView.Render.cs`, `TerminalView.Viewport.cs` | Symbol / Nerd Font fallback chain: cells the primary font lacks are drawn from the fallback font, fitted to the cell | Yes |
| `0a20594` v0.2.46 | `TerminalView.Mouse.cs`, `TerminalView.cs` | Right-click copy/paste suppresses the context menu | Option |
| uncommitted (2026-12) | `TerminalView.cs`, `TerminalView.Render.cs` | A private-use (Nerd Font / Powerline) icon followed by a blank of the same attributes takes that blank too and is fitted to two cells, as Windows Terminal draws it (`IsPrivateUseCodePoint`, `TryBuildFallbackGlyphRun(..., cellCount, ...)`) | Yes |
| uncommitted (2026-12) | `TerminalView.Render.cs` | `TerminalView.RegisterBundledFont`: a font the app ships can be named in the fallback chain (TermFold bundles Symbols Nerd Font Mono, so prompt icons draw with no Nerd Font installed) | Yes |

Earlier fixes folded into the initial import (`7f6c2fc`): CJK baseline alignment, Win32 pwsh keyboard
selection, Rime IME Shift+symbol, tray replay DA1 leak. Diff the import against upstream 4.2.1 to see them.
