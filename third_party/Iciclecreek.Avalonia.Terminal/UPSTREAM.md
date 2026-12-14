# Upstream Tracking: Iciclecreek.Avalonia.Terminal

- **Repository**: https://github.com/tomlm/Iciclecreek.Avalonia.Terminal
- **License**: MIT (see `LICENSE`)
- **Upstream Commit**: `18304fe6b1fe286e632fafd78d1fb84367e3d07f` (v4.2.1, 2026-12-04)

## Local Patches (keep minimal for easy upstream merges)

1. **`TerminalView.Render.cs` (`DrawTextRuns` / `run.Text` draw)**:
   Align fallback `FormattedText` runs (such as 2-cell CJK glyphs from `Microsoft YaHei`) to the primary font's `_baseline` via `textPosition.Y + (_baseline - run.Text.Baseline)`, matching Windows Terminal baseline alignment across arbitrary Latin + CJK font pairs.
2. **`TerminalView.cs` (Win32 Input Mode `KeyDown`)**:
   Do not set `_win32RecordSentForThisStroke = true` for standalone modifier keys (`LeftShift`/`RightShift`/`LeftCtrl`/`RightCtrl`/`LeftAlt`/`RightAlt`/`LWin`/`RWin`), so IME `TextInput` events arriving immediately after `Shift` (e.g. Rime `Shift + /`) are not swallowed.
3. **`TerminalView.Input.cs` & `TerminalView.cs` (Win32 Input Mode selection parity with Windows Terminal)**:
   Pass `Shift + navigation` (`TryExtendKeyboardSelection`) and `Ctrl+A` through to the shell when `_terminal.Win32InputMode` is active (such as `pwsh` / PSReadLine), so native PSReadLine selection (`Shift+Arrows`, `Ctrl+Shift+Arrows`, `Ctrl+A`, `Ctrl+C`, `Ctrl+X`, overwrite/delete) works identically to Windows Terminal.
4. **`Iciclecreek.Avalonia.Terminal.csproj`**:
   Disabled `GeneratePackageOnBuild` and removed relative `../../README.md` / `../../icon.png` pack entries for in-tree project reference builds.
