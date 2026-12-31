# Working on TermFold

Guide for coding agents and new contributors. User documentation is in [README.md](README.md).

TermFold is a .NET 10 desktop terminal workspace built on Avalonia 12 and AtomUI 6.4, published as Native AOT for
Windows, Linux and macOS. Terminals run in a separate background host, so they survive closing the window.

## Projects

| Project | Role | May reference |
| --- | --- | --- |
| `src/TermFold.Protocol` | Messages and JSON metadata shared with the host | nothing |
| `src/TermFold.Data` | Settings, projects and layouts in SQLite; Git, SSH, AI and import/export logic | Protocol |
| `src/TermFold.Sessions` | Client that connects to the host over a named pipe | Protocol |
| `src/TermFold.SessionHost` | Background process that owns every PTY | Protocol |
| `src/TermFold.Cli` | `termfold` command and MCP server | Protocol, Sessions, Data |
| `src/TermFold.Desktop` | The app | Data, Sessions, vendored terminal; SessionHost and Cli for build order only |
| `src/TermFold.Setup` | Self-extracting installer that carries the app as its payload | nothing |
| `third_party/Iciclecreek.Avalonia.Terminal` | Vendored terminal control with local patches | - |

The submodules (`third_party/AtomUI`, `PortaReference`, `TerminalReference`) are reference sources only. They are not
built, and `third_party/AtomUI` may be older than the AtomUI package in use.

## Rules checked by tests

`tests/TermFold.Tests/ArchitectureTests.cs` fails when one of these is broken. If a change to a rule is intended, update
the test and this file together.

- Project and package references match the table above. Avalonia and AtomUI packages stay in `TermFold.Desktop`.
- Only `TermFold.SessionHost` starts a PTY.
- `JsonSerializer` calls in `src/` pass source-generated metadata (`DataJsonContext`, `ProtocolJsonContext`,
  `DesktopJsonContext`, `UpdateJsonContext`). Reflection-based JSON breaks only in the AOT build. Register a new type
  with `[JsonSerializable]` on the context of its project.
- No FluentTheme or SimpleTheme.

`LocalizationTests` and `ChangelogTests` also require the same keys, placeholders and versions in all three languages,
and release notes for the version in `version.json`.

## Rules to follow by hand

- **UI**: use AtomUI controls and design tokens. `GlobalUsings.cs` maps `Button`, `TextBlock` and others to AtomUI; a
  stock Avalonia templated control has no theme here and renders nothing.
- **Shortcuts**: every shortcut can be rebound. Add it to `ShortcutMap` in `Shortcuts.cs`, never as a literal key check
  in a handler, and name it in UI text with a `{key:command-id}` token. Only field-editing keys (Enter, Esc) and mouse
  wheel gestures are fixed.
- **Text**: user-visible strings go in `Localization/Strings.cs` in `zh-CN`, `zh-TW` and `en-US`.
- **Secrets**: keep credentials out of logs and exports. The AI API key is removed from configuration exports.
- **Host compatibility**: an updated app or CLI can meet an older host that is still running. Keep protocol changes
  backward compatible. Raising `ProtocolVersion` makes clients refuse every running older host, so ask first.
- **Vendored terminal**: record every change in `third_party/Iciclecreek.Avalonia.Terminal/PATCHES.md`. When a bug comes
  from a dependency, say so and propose an upstream issue or PR; a local workaround names the version it targets.
- **Third-party code**: add its license and attribution to `THIRD-PARTY-NOTICES.md`.
- **Control flow**: new code puts braces around control-flow bodies. Comments explain why, not what.

## Build and test

The SDK version is pinned in `global.json`.

```powershell
dotnet build TermFold.slnx -c Release
dotnet test tests/TermFold.Tests -c Release
dotnet run --project src/TermFold.Data/Verification/TermFold.Data.Verification.csproj -c Release
```

Also run the suite for the area you changed:

| Changed | Run |
| --- | --- |
| Host, protocol, sessions, CLI | `dotnet run --project tests/TermFold.Smoke -c Release -- <path to the built TermFold.SessionHost executable>` |
| UI (Windows, needs a desktop session) | `./scripts/verify-ui.ps1 -Configuration Release` |
| Git status | `dotnet run --project tests/GitChecks -c Release` |
| Proxy guard | `dotnet run --project tests/ProxyChecks -c Release` |
| Host state files, event queue | `dotnet run --project tests/HostRecovery -c Release` and `dotnet run --project tests/EventPressure -c Release` |
| macOS key mapping | `dotnet run --project tests/MacShortcutChecks -c Release` |

- `verify-ui.ps1 -RealInput` takes over the real mouse and keyboard. Ask the user before using it.
- `./scripts/run.ps1` builds and starts the app. A running build locks its output files; close only the copy under this
  repository's `bin/`, never an installed TermFold.
- Say which suites you did not run.

## Changes and releases

- Commit subjects follow `type(scope): summary`, for example `fix(terminal): ...`. Commit, push or tag only when asked.
- `version.json` is the only place for the version. For a release, add the entry to `CHANGELOG.md`,
  `CHANGELOG.zh-CN.md` and `CHANGELOG.zh-TW.md`. Pushing a `v*` tag publishes the release; see
  [scripts/RELEASING.md](scripts/RELEASING.md).
- Some files check out with CRLF line endings and some have a UTF-8 BOM. Keep what the file already has.
