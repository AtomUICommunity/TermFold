<div align="center">

<img src="src/TermFold.Desktop/Assets/app.png" width="104" height="104" alt="TermFold" />

# TermFold

**A multi-agent terminal workspace where every pane is its own persistent session.**

.NET 10 · Avalonia 12 · official AtomUI 6.3.3 (Ant Design tokens, zero FluentTheme) · isolated PTY host

[![Validate](https://github.com/AtomUICommunity/TermFold/actions/workflows/ci.yml/badge.svg)](https://github.com/AtomUICommunity/TermFold/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/AtomUICommunity/TermFold?label=release)](https://github.com/AtomUICommunity/TermFold/releases/latest)
[![License](https://img.shields.io/badge/license-LGPL--3.0--or--later-blue)](LICENSE)

**[English](#english) · [简体中文](#简体中文)**

</div>

<p align="center">
  <img src="docs/images/app-dark.png" width="49%" alt="TermFold main window, dark preset" />
  <img src="docs/images/app-light.png" width="49%" alt="TermFold main window, light preset" />
</p>

<p align="center">
  <img src="docs/images/tray-menu.png" width="42%" alt="Native tray menu" />
  <img src="docs/images/app-translucent.png" width="49%" alt="Translucent window" />
</p>

<p align="center"><sub>Dark / light presets · native tray menu (right-click) · translucent window with a DWM backdrop</sub></p>

---

## English

### What's new in 0.2.9

- **Workspace, connection & resource fixes**: fixed `AttachSessionToWorkspace` preserving newly split panes, guarded `TerminalControl` against duplicate `AttachedToVisualTree` attachments and async close races, assigned client-side IDs before `CreateAsync` retry deduplication, prevented `DuplicateSessionAsync` and `SendTextToActivePaneAsync` edge-case attachment/layout errors, prevented `termfold wait` from hanging on clean host EOF, eliminated stale `"exited"` event broadcasts on `restart`, and disposed `WindowsTrayIcon` `HICON` and `SessionClient` host process handles.

### What's new in 0.2.8

- **Updater payload-mismatch fix**: `UpdateCoordinator.CheckAsync` and `UpdateState.HasVerifiedPayload` now verify that a cached payload's filename matches the new manifest before reusing it, preventing a newer check from accidentally installing an older downloaded zip.

### What's new in 0.2.7

- **Self-update single-instance fix**: the `--apply-update` updater helper no longer acquires the desktop `SingleInstance` mutex, and newly launched builds wait for any legacy updater in `Updates/` to finish its 8-second health check instead of signalling it and exiting (which previously caused `UpdateRunner` to roll back).

### What's new in 0.2.6

- **Control-plane & CLI parity**: `termfold` now includes `stop`, `restart [--resume]`, `explain [--json]`, and `integration install [pwsh|bash|claude] [--preview] [--uninstall]` alongside `hook-snippet`.
- **Session host reliability & ProxyGuard**: `TermFold.SessionHost` keeps a standby pipe listener to prevent Unix socket unlink races between rapid connects, `SubscribeEventsAsync` retries transient connection loss, and the experimental single-port `ProxyGuard` is integrated with per-configuration in-flight request coalescing.
- **Desktop & release pipeline**: extracted `Controls/TerminalPaneView.cs`, added automated `TextInputMethodClient` IME readiness verification, and wired ECDSA channel manifest signing in `create-channel-manifest.ps1` / `release.yml` when `UPDATE_SIGNING_PRIVATE_KEY` is provided.

### What's new in 0.2.5

- Overlapping Git refreshes for the same project and directory share one query. Switching projects cancels stale queries.
- Each session event subscriber queues at most 128 pending changes. Slow subscribers receive a fresh snapshot after overflow; the desktop waits for each UI update before consuming the next event. This does not change terminal output replay.
- History saves now stream JSON to a temporary file. The [macOS guide](docs/macos-keyboard.md) explains how AtomUI handles the title bar; physical Mac verification is still pending.

### What's new in 0.2.4

- Enter `!` in the command palette to find sessions waiting for input or reporting failed commands across projects. Add words to narrow the results.
- New shortcuts include choosing a terminal tool and switching to the last workspace. macOS Command mappings passed automated key-map tests on Windows. The native title bar is unchanged; keyboard events and window buttons have not been verified on a Mac.
- Git status ignores incomplete paths and refreshes after switching repositories. Session history preserves damaged originals before replacement. The release workflow now builds the desktop, host and CLI with Native AOT.

### Why TermFold

- **Sessions outlive the UI.** Choose **Quit UI** to leave builds, agents and shells running in `TermFold.SessionHost`. Reopen TermFold to reattach. Replay is bounded and can be disabled.
- **Every pane carries its own identity.** `OSC 0/2` titles, `OSC 133/633` command boundaries and exit codes, attention cues from `OSC 9/99/1337`: the sidebar shows a "needs you" inbox that jumps straight to the blocked pane.
- **An agent-friendly control plane.** The `termfold` CLI (`list` / `new` / `send` / `wait` / `events` / `state` / `hook-snippet`) talks to the same host, and spawned processes get `TERMFOLD_SESSION_ID` + `TERMFOLD_PIPE` injected, so scripts and AI agents can drive or observe panes without screen-scraping.
- **One process, one tray icon.** Since 0.2.2 a second launch surfaces the running window instead of starting a rival instance, and the tray menu is a real native menu with both "quit the UI" and "quit everything".

### Windows integration since 0.2.2

- **Native Windows tray**: built on `Shell_NotifyIcon` + `TrackPopupMenuEx` instead of Avalonia's themed popup, so right-click actually opens a menu; it survives Explorer restarts and restores the window on left click.
- **Real "quit the application"**: the tray menu and the command palette now offer *quit everything* (stops the host, ends the PTYs) next to *quit the UI* (keeps background sessions).
- **Single instance per data directory**: a named mutex plus a pipe that brings the existing window forward; verification runs stay isolated because the identity is the data-directory hash.
- **No more silent crashes**: sidebar handlers are guarded and a UI-thread exception handler logs the stack instead of taking the process down.
- **Localized installer**: the Windows setup wizard ships English and Simplified Chinese, follows the Windows UI language and remembers the choice for uninstall.

Everything from 0.2.x is still here: AtomUI-native dialogs and five token-driven colour presets, protocol v2 live event push, resume-on-restart, three-scope command templates, tiling and layout templates, broadcast input, and live zh-CN / zh-TW / en-US switching.

### Install

| Platform | Package |
| --- | --- |
| Windows 10/11 x64 | Choose `*-win-x64-setup.exe` for a per-user install. The ZIP is the update payload. |
| Linux x64 | Choose `.deb` for Ubuntu/Debian, `.rpm` for Fedora, `.pkg.tar.zst` for Arch, or extract the portable `.tar.gz` and run `./TermFold`. |
| macOS 12+ | `.dmg` (arm64 / x64) or portable `.tar.gz` |

Download from [Releases](https://github.com/AtomUICommunity/TermFold/releases/latest). Compare the package hash (`Get-FileHash` on Windows, `sha256sum` on Linux, `shasum -a 256` on macOS) with the matching `.sha256`. On macOS use `osx-arm64` for Apple silicon or `osx-x64` for Intel. Drag TermFold from the disk image to Applications. Builds are unsigned; follow your system's security policy.

### First workspace

1. Open TermFold, create a workspace and choose a project directory. Start a terminal and run your usual shell command. Install any agent CLI separately.
2. Split the pane to run tests alongside the first command. Check that broadcast input is off before typing a command intended for just one pane.
3. In Settings, choose English, Simplified Chinese or Traditional Chinese. The Windows installer has a separate language selection (English or Simplified Chinese).
4. Choose **Quit UI** and reopen to reconnect. **Quit everything** stops the host and its terminals. Save work before installing updates.

### Recovery and limits

If a session appears disconnected, reopen the UI first. After a reboot or host failure, history can restore launch settings, not process memory. Review the command before restarting: repeating a build or deployment may have side effects. If history contains invalid entries, TermFold keeps valid records where possible and backs up the original as `*.invalid-<id>` before replacing it. Treat backups as private; they may contain paths and environment values. A truncated Git status is a partial list: run `git status` in the project for the full result.

### Build and test

Run from the repository root in PowerShell 7 with a compatible .NET 10 SDK (10.0.403 or later for Native AOT). The release workflow publishes the desktop, host and CLI with Native AOT on each target OS. The packages do not need a separate .NET installation. Keep the `host/`, `cli/` and native libraries together. For local AOT builds install MSVC Desktop development with C++ and Windows SDK, Linux Clang and zlib headers, or Xcode command line tools on macOS. The commands below target Windows x64.

```powershell
./scripts/run.ps1 -Release                       # build and launch

dotnet build TermFold.slnx -c Release
dotnet run --project src/TermFold.Data/Verification/TermFold.Data.Verification.csproj -c Release
dotnet run --project tests/GitChecks -c Release   # requires Git
./tests/VerifyHostRecovery.ps1 -HostDll src/TermFold.SessionHost/bin/Release/net10.0/TermFold.SessionHost.dll
dotnet run --project tests/TermFold.Smoke/TermFold.Smoke.csproj -c Release -- "$PWD/src/TermFold.SessionHost/bin/Release/net10.0/TermFold.SessionHost.exe"  # PTY lifecycle
./scripts/verify-ui.ps1 -Configuration Release    # opens a real window

./scripts/publish.ps1 -Runtime win-x64 -SelfContained   # ReadyToRun + TieredPGO
./scripts/publish.ps1 -Runtime win-x64 -Aot             # NativeAOT
dotnet run --project tests/HostRace -c Release --artifacts-path tests/HostRace/obj/race -- artifacts/TermFold-win-x64-aot/host/TermFold.SessionHost.exe
./scripts/package.ps1 -Runtime win-x64 -Aot -SkipPublish  # reuse verified output; requires Inno Setup
```

> If a Debug host locks build output, use a separate Release build. `TermFold.exe --shutdown-host` ends running sessions; save work first.

### Keyboard shortcuts

On macOS use `⇧⌘P` for the palette, `⌘T` for a terminal, and `⌘D` / `⇧⌘D` for splits. `⌃C` remains available to the shell. See [macOS shortcuts](docs/macos-keyboard.md). The table below lists Windows and Linux defaults.

Press `Ctrl+Shift+P` and enter `!` or `！` to find sessions needing attention across projects. Try `! web shell` to match multiple words in a project, workspace or terminal label. Check the project and workspace before selecting a result. If its status changed, reopen the palette. Waiting and command failure indicators depend on the shell or agent reporting its state.

These are defaults. Custom bindings take priority. See the [keyboard comparison](docs/terminal-keyboard-comparison.md). Run `dotnet run --project tests/PaletteChecks -c Release` to check filtering.

| Shortcut | Action |
| --- | --- |
| `Ctrl+Shift+P` | Command palette |
| `Ctrl+Shift+Space` | Choose a tool for a new terminal |
| `Ctrl+Alt+9` | Last workspace in the current project (also supports numpad 9) |
| `Ctrl` + numpad `+` / `-` / `0` | Zoom in / out / reset terminal font |
| `Ctrl+Shift+T` / `Ctrl+Shift+N` | New terminal in workspace / new workspace |
| `Ctrl+Shift+D` | Duplicate the focused pane (same directory, same program) |
| `Alt+Shift++` / `Alt+Shift+-` | Split side by side / top and bottom |
| `Alt+Arrows` / `Alt+Shift+Arrows` | Move focus between panes / resize the split |
| `Ctrl+Tab` / `Ctrl+Alt+1..8` | Next workspace / jump to workspace N |
| `F2` / `Shift+F2` | Rename pane / workspace in place |
| `Ctrl+Shift+Alt+T` | Reopen the last closed terminal |
| `Ctrl+Alt+↑/↓/0` | Step window opacity / reset to opaque |
| `Ctrl+Alt+I` | Toggle broadcast input to the workspace |
| `F11` / `Alt+Enter` | Full screen |

### Components

| Project | Role |
| --- | --- |
| `src/TermFold.Desktop` | Avalonia/AtomUI workspace, terminal views, navigation, settings, localization |
| `src/TermFold.Cli` | `termfold` control plane |
| `src/TermFold.Data` | SQLite configuration store, environment resolution, Git status |
| `src/TermFold.Sessions` | Pipe client, event subscription, PTY adapter |
| `src/TermFold.SessionHost` | Persistent isolated PTY/session host with OSC tracking |
| `src/TermFold.Protocol` | Versioned (v2) JSON-lines protocol, events, error codes |
| `tests/TermFold.Smoke` | Real PTY lifecycle, reconnect, OSC and protocol regression |

### Docs

[Architecture review](docs/architecture-review.md) · [AtomUI migration](docs/atomui-migration.md) · [i18n plan](docs/i18n-plan.md) · [Optimization backlog](docs/optimization-backlog.md) · [Roadmap](docs/roadmap.md) · [Release process](scripts/RELEASING.md) · [Third-party notices](THIRD-PARTY-NOTICES.md)

---

## 简体中文

### 0.2.9 更新说明

- **工作区、会话连接与句柄稳定性修复**：修复 `AttachSessionToWorkspace` 分屏被覆写、窗格重排重复挂载 `TerminalControl` 与并发关闭泄漏连接、`CreateAsync` `Id == null` 断线重试重复创建、`DuplicateSessionAsync` / `SendTextToActivePaneAsync` 异常与占锁、`termfold wait` 宿主正常退出挂死、`restart` 晚到退出事件覆盖状态，以及托盘 `HICON` 与 `SessionClient` 进程句柄未释放等问题。

### 0.2.8 更新说明

- **修复跨版本更新复用旧包的问题**：`UpdateCoordinator.CheckAsync` 与 `UpdateState.HasVerifiedPayload` 现在会在复用本地缓存包前核对文件名与新版本清单一致，避免新版本检查误把之前下载的旧版本 zip 当成新版本直接安装。

### 0.2.7 更新说明

- **彻底修复自更新回滚问题**：`--apply-update` 更新器进程不再抢占桌面 `SingleInstance` 单实例锁与 `.show` 管道；同时新版本启动若检测到 `Updates/` 目录下仍有旧版更新器运行，会等待其完成 8 秒健康检查并退出后再接管单实例锁，避免新版本误判已有实例运行而主动退出导致回滚。

### 0.2.6 更新说明

- **CLI 控制面补齐**：`termfold` 新增 `stop`、`restart [--resume]`、`explain [--json]` 与 `integration install [pwsh|bash|claude] [--preview] [--uninstall]`，兼顾已有 `hook-snippet`。
- **宿主连接稳定性与 ProxyGuard**：`TermFold.SessionHost` 保留备用管道监听以消除 Unix 并发建连时的监听断层，`SubscribeEventsAsync` 支持建连重试，并合入带同配置在途请求合并的实验性 `ProxyGuard`。
- **桌面控件解耦与更新签名**：抽离独立控件 `Controls/TerminalPaneView.cs`，补充终端 `TextInputMethodClient` 自动化验收，并在 `create-channel-manifest.ps1` 与 `release.yml` 接入 `UPDATE_SIGNING_PRIVATE_KEY` 通道清单 ECDSA 签名支持。

### 0.2.5 更新说明

- 同一项目、同一目录的并发 Git 刷新共用一次查询，切换项目时取消过期查询。
- 每个会话事件订阅者最多排队 128 条变更。积压超限后，慢订阅者会收到最新快照。桌面端等待界面更新完成再消费下一条事件，不改变终端输出回放。
- 历史记录改为流式写入临时文件。[macOS 指南](docs/macos-keyboard.md) 补充了 AtomUI 标题栏的实现依据，尚未在 Mac 实机验证。

### 0.2.4 更新说明

- 在命令面板输入 `!`，跨项目查看等待输入或报告命令失败的会话。追加关键词可缩小范围。
- 新增选择终端工具、切换到最后一个工作区等快捷键。macOS Command 键映射已在 Windows 上通过自动化测试。原生标题栏未改动，实际按键和窗口按钮尚未在 Mac 上验证。
- Git 状态过滤截断的路径，切换仓库后重新刷新。历史文件损坏时，替换前先备份原件。发布流水线现使用 Native AOT 构建桌面端、宿主和 CLI。

### 为什么是 TermFold

- **界面退出，任务不停。** 选择「退出界面」，构建、Agent 和 Shell 会继续在 `TermFold.SessionHost` 中运行。再次打开即可重连。回放缓冲有大小上限，也可关闭。
- **每个窗格都有自己的身份。** 解析 `OSC 0/2` 标题、`OSC 133/633` 命令边界与退出码、`OSC 9/99/1337` 注意力信号；侧栏「需要你」收件箱可一键跳到卡住的那个窗格。
- **给 Agent 用的控制面。** `termfold` CLI（`list` / `new` / `send` / `wait` / `events` / `state` / `hook-snippet`）直连同一个 host，子进程自动注入 `TERMFOLD_SESSION_ID` 与 `TERMFOLD_PIPE`，脚本与 AI Agent 不必去截屏。
- **一个进程、一个托盘图标。** 0.2.2 起重复启动只会把已有窗口拉到前面；托盘是原生 Win32 菜单，同时提供「退出界面」和「退出程序」。

### 自 0.2.2 起提供的 Windows 集成

- **原生 Windows 托盘**：改用 `Shell_NotifyIcon` + `TrackPopupMenuEx`，右键真正能弹出菜单；资源管理器重启后自动重新注册，左键单击把窗口恢复出来。
- **真正的「退出程序」**：托盘菜单与命令面板新增 *退出 TermFold（结束后台会话）*，与「退出界面（后台会话继续）」并列。
- **按数据目录单实例**：命名互斥 + 管道唤起已有窗口；因为身份取自数据目录哈希，`verify-ui` 之类隔离运行互不影响。
- **不再无声闪退**：侧栏事件处理器加 `Guard`，UI 线程异常统一记录堆栈并保持进程存活。
- **安装向导多语言**：Windows 安装程序提供英语与简体中文，跟随系统 UI 语言，卸载沿用上次选择。

0.2.x 既有能力保持不变：AtomUI 原生对话框与 5 套 Token 主题、协议 v2 实时事件推送、重启续接、三级命令模板、平铺与命名布局、广播输入，以及简中 / 繁中 / 英文实时切换。

### 安装

| 平台 | 安装包 |
| --- | --- |
| Windows 10/11 x64 | 首次安装选 `*-win-x64-setup.exe`，按当前用户安装。ZIP 用于自更新。 |
| Linux x64 | Ubuntu/Debian 选 `.deb`，Fedora 选 `.rpm`，Arch 选 `.pkg.tar.zst`。也可解压 `.tar.gz`，运行 `./TermFold`。 |
| macOS 12+ | `.dmg`（arm64 / x64）或便携 `.tar.gz` |

从 [Releases](https://github.com/AtomUICommunity/TermFold/releases/latest) 下载，用 Windows 的 `Get-FileHash`、Linux 的 `sha256sum` 或 macOS 的 `shasum -a 256` 与同名 `.sha256` 核对。Apple 芯片选 `osx-arm64`，Intel 选 `osx-x64`，打开磁盘映像后把应用拖到「应用程序」。macOS 包未签名，请遵循系统安全策略。

### 第一个工作区

1. 打开 TermFold，新建工作区并选择项目目录。启动终端，运行常用命令。需要的 Agent CLI 请另行安装。
2. 拆分窗格，在另一侧运行测试。只想向一个窗格输入时，先确认广播输入已关闭。
3. 在设置里切换简体中文、繁体中文或英语。Windows 安装器的语言单独选择，支持简体中文和英语。
4. 选择「退出界面」，重新打开即可重连。「退出程序」会终止宿主和后台会话，更新前请先保存工作。

### 故障恢复与限制

连接断开时先重开界面。重启电脑或宿主异常退出后，历史记录能恢复启动配置，不能恢复进程内存。重新启动前请确认原命令可以重复执行，尤其是部署任务。历史文件有坏记录时，程序会尽量保留可用条目，替换原件前先备份到同目录的 `*.invalid-<id>`。备份可能含路径和环境变量，请勿直接公开。Git 状态提示截断时，只显示部分完整记录，请在项目目录运行 `git status` 查看全部变更。

### 快捷键

macOS 使用 `⇧⌘P` 打开面板、`⌘T` 新建终端、`⌘D` / `⇧⌘D` 分屏。`⌃C` 保留给 Shell。详见 [macOS 键位](docs/macos-keyboard.md)。下表为 Windows 和 Linux 默认键位。

按 `Ctrl+Shift+P`，输入 `!` 或 `！`，跨项目查看等待输入或命令失败的会话。试试 `! web shell`：多个词可分别匹配项目名、工作区名和终端标题。选择结果前核对所属项目和工作区；状态变化时请重新打开面板。等待与失败提示依赖 Shell 或 Agent 上报状态。

下表为默认键位，自定义绑定优先。详见[终端键盘对照](docs/terminal-keyboard-comparison.md)。运行 `dotnet run --project tests/PaletteChecks -c Release` 可验证筛选逻辑。

| 快捷键 | 功能 |
|---|---|
| `Ctrl+Shift+P` | 打开命令面板（也可点右上角放大镜图标） |
| `Ctrl+Shift+Space` | 选择工具新建终端 |
| `Ctrl+Alt+9` | 当前项目最后一个工作区，也支持小键盘 9 |
| `Ctrl` + 小键盘 `+` / `-` / `0` | 放大、缩小、重置终端字号 |
| `Ctrl+Shift+T` / `Ctrl+Shift+N` | 当前工作区新建终端 / 新建工作区 |
| `Ctrl+Shift+D` | 在同目录同程序复制当前终端窗格 |
| `Alt+Shift++` / `Alt+Shift+-` | 左右分屏 / 上下分屏（支持递归嵌套） |
| `Alt+方向键` / `Alt+Shift+方向键` | 切换焦点窗格 / 调整分割大小 |
| `Ctrl+Tab` / `Ctrl+Alt+1..8` | 切换工作区 / 跳到第 N 个工作区 |
| `F2` / `Shift+F2` | 就地重命名终端 / 工作区 |
| `Ctrl+Shift+Alt+T` | 重开最近关闭的终端 |
| `Ctrl+Alt+↑/↓/0` | 调整整窗透明度 / 重置为不透明 |
| `Ctrl+Alt+I` | 切换工作区广播输入 |
| `F11` / `Alt+Enter` | 切换全屏 |

### 构建与验证

在仓库根目录使用 PowerShell 7 和兼容的 .NET 10 SDK，Native AOT 要求 10.0.403 或更新的 10.x SDK。发布流水线在各目标系统分别原生编译桌面端、宿主和 CLI。安装包无需单独安装 .NET，但需保留 `host/`、`cli/` 和原生依赖库。自行编译 AOT 时，Windows 需要 MSVC 的「使用 C++ 的桌面开发」和 Windows SDK，Linux 需要 Clang 和 zlib 开发包，macOS 需要 Xcode 命令行工具。以下以 Windows x64 为例。

```powershell
./scripts/run.ps1 -Release                        # 构建并启动

dotnet build TermFold.slnx -c Release
dotnet run --project src/TermFold.Data/Verification/TermFold.Data.Verification.csproj -c Release
dotnet run --project tests/GitChecks -c Release   # 需要 Git
./tests/VerifyHostRecovery.ps1 -HostDll src/TermFold.SessionHost/bin/Release/net10.0/TermFold.SessionHost.dll
dotnet run --project tests/TermFold.Smoke/TermFold.Smoke.csproj -c Release -- "$PWD/src/TermFold.SessionHost/bin/Release/net10.0/TermFold.SessionHost.exe"  # PTY 生命周期
./scripts/verify-ui.ps1 -Configuration Release     # 打开真实窗口

./scripts/publish.ps1 -Runtime win-x64 -SelfContained   # ReadyToRun + TieredPGO
./scripts/publish.ps1 -Runtime win-x64 -Aot             # NativeAOT
dotnet run --project tests/HostRace -c Release --artifacts-path tests/HostRace/obj/race -- artifacts/TermFold-win-x64-aot/host/TermFold.SessionHost.exe
./scripts/package.ps1 -Runtime win-x64 -Aot -SkipPublish  # 复用验证过的产物，需 Inno Setup
```

> 若调试版宿主占用编译文件，建议改用独立的 Release 构建。`TermFold.exe --shutdown-host` 会结束后台会话，执行前请先保存工作。

### 文档

[架构评审](docs/architecture-review.md) · [AtomUI 迁移](docs/atomui-migration.md) · [多语言方案](docs/i18n-plan.md) · [优化清单](docs/optimization-backlog.md) · [版本规划](docs/roadmap.md) · [发布流程](scripts/RELEASING.md) · [第三方声明](THIRD-PARTY-NOTICES.md)

---

## License

TermFold is licensed under **LGPL-3.0-or-later** — see [LICENSE](LICENSE) and [COPYING](COPYING); third-party notices in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
本项目基于 **LGPL-3.0-or-later** 开源。
