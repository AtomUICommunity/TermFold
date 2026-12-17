<div align="center">

<img src="src/TermFold.Desktop/Assets/app.png" width="104" height="104" alt="TermFold" />

# TermFold

**A cross-platform, multi-agent terminal workspace where every pane is an isolated persistent session.**

Part of the [AtomUICommunity](https://github.com/AtomUICommunity) ecosystem · Built with **.NET 10**, **Avalonia 12**, **AtomUI 6.3.5** (Ant Design tokens, zero FluentTheme), and an isolated PTY session host.

[![Validate](https://github.com/AtomUICommunity/TermFold/actions/workflows/ci.yml/badge.svg)](https://github.com/AtomUICommunity/TermFold/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/AtomUICommunity/TermFold?label=release)](https://github.com/AtomUICommunity/TermFold/releases/latest)
[![License](https://img.shields.io/badge/license-LGPL--3.0--or--later-blue)](LICENSE)

**[English](#english) · [简体中文](#简体中文)**

</div>

<p align="center">
  <img src="docs/images/app-dark.png" width="49%" alt="TermFold dark theme workspace (English)" />
  <img src="docs/images/app-light.png" width="49%" alt="TermFold light theme workspace (Simplified Chinese)" />
</p>

<p align="center">
  <sub>Dark (English) &amp; Light (简体中文) presets · AtomUI native chrome · Recursive split panes · Attention inbox · Live Git status bar · <code>termfold</code> CLI control plane</sub>
</p>

---

## English

### Overview

**TermFold** is a desktop terminal workspace engineered for parallel shell workflows and AI coding agents. Unlike traditional tab-only terminals, TermFold decouples the UI from live PTY processes via a persistent background host (`TermFold.SessionHost`), tracks per-pane shell/agent state through standard OSC escape sequences, and exposes a scriptable CLI control plane (`termfold`) for automation without screen-scraping.

### Key Features

- **Sessions Outlive the UI**  
  Choose **Quit UI** to close the window while builds, dev servers, shells, and AI agents keep running in `TermFold.SessionHost`. Reopen TermFold at any time to reattach with bounded output replay (configurable or disableable). Choose **Quit TermFold** when you want to stop the host and all background PTYs.
- **Per-Pane Identity & Attention Inbox**  
  Tracks `OSC 0/2` dynamic titles, `OSC 7` working directories, `OSC 133/633` command boundaries and exit codes, `OSC 9/99/777/1337` notifications and `OSC 7501` agent status. Sessions waiting for input or reporting failed commands surface in the sidebar **Needs Attention** inbox (with the agent's own question), each project shows how many terminals wait for you, and `Ctrl+Shift+J` jumps to the next one. Background terminals raise system notifications on Windows, macOS and Linux; clicking one opens that terminal, and the taskbar button flashes when an agent needs an answer. A usage limit an agent prints (Claude Code, Codex) shows on its pane with the time it resets.
- **Programmable CLI Control Plane (`termfold`)**  
  Every spawned session receives `TERMFOLD_SESSION_ID` and `TERMFOLD_PIPE`. Scripts and agents can drive or observe panes over Protocol v2 using `termfold list`, `new [--split <id> --dir right|down]`, `send`, `read`, `notify`, `stop`, `restart [--resume]`, `wait`, `events`, `state`, `explain`, and `integration install [pwsh|bash|claude|codex] [--preview|--uninstall]`. The Claude Code and Codex integrations report each turn (working, needs you, done) together with the agent's conversation id, so **Resume** continues exactly that conversation, also after a reboot.
- **Structured Multi-Pane Workspaces**  
  Organize work by project directory and workspace tabs with recursive vertical/horizontal splits, panes you rearrange by dragging their header, tiling presets (`grid` / `tall` / `fat`), layout templates that keep the whole pane tree with each pane's command and folder (exportable as JSON), resume-on-restart (`ResumeArguments`), terminal output kept across reboots, three-scope command templates, and opt-in workspace broadcast input.
- **Parallel Agents in Git Worktrees**  
  Start a task in its own worktree and branch (`<repo>-worktrees/<name>`, `tf/<name>`) from the project menu or the command palette; ignored files listed in `.worktreeinclude` (such as `.env`) are copied in. Closing its last terminal offers to remove the worktree and says first what would be lost; a branch with commits found nowhere else is kept.
- **Official AtomUI Desktop Experience**  
  Built natively on [AtomUI](https://github.com/AtomUICommunity/AtomUI) with Ant Design design tokens, five colour presets in light/dark compact density, customisable keybindings with Windows Terminal parity, live **English / 简体中文 / 繁體中文** switching, single-instance guard, native Windows system tray (`Shell_NotifyIcon`), and **Native AOT** release builds.
- **Prompt Themes Work Out of the Box**  
  Ships the Nerd Fonts symbol font, so Oh My Posh, Starship and Powerline prompts draw their icons with no font installed. A Nerd Font you install yourself is used first, and every font can be overridden in Settings.

### Installation

Download the latest packages from [GitHub Releases](https://github.com/AtomUICommunity/TermFold/releases/latest) and verify checksums against the matching `.sha256` file (`Get-FileHash` on Windows, `sha256sum` on Linux, `shasum -a 256` on macOS).

| Platform | Package | Notes |
| --- | --- | --- |
| **Windows 10/11 (x64)** | `TermFold-<ver>-win-x64-setup.exe` | Per-user installer (English & Simplified Chinese). The `.zip` asset is used by the built-in self-updater. |
| **Linux (x64)** | `.deb` · `.rpm` · `.pkg.tar.zst` · `.tar.gz` | Native packages for Debian/Ubuntu, Fedora/RHEL, Arch, or portable tarball (`./TermFold`). |
| **macOS 12+ (arm64 / x64)** | `TermFold-<ver>-osx-<arch>.dmg` · `.tar.gz` | Use `osx-arm64` for Apple Silicon or `osx-x64` for Intel. Drag **TermFold** into Applications. |

**Mainland China:** the Windows self-update package and the macOS packages (`.dmg`, `.tar.gz`) are mirrored to [Gitee Releases](https://gitee.com/yuexiaobai/term-fold/releases) shortly after each release. The built-in updater checks Gitee and GitHub together and downloads from Gitee when both have the same version, so updates stay fast without any setting. The Windows installer and the Linux packages are on GitHub.

> **Security note:** Release binaries are currently unsigned; follow your OS security prompt policy. Packages are built with Native AOT and require no separate .NET runtime. Keep `host/`, `cli/`, and native libraries alongside the main executable.

### Quick Start

1. **Create a workspace**: Open TermFold, add a project folder, and start a terminal.
2. **Split & organise**: Use `Alt+Shift++` / `Alt+Shift+-` to split panes, `F2` to rename panes in place, and `Ctrl+Shift+P` for the command palette (type `!` to filter sessions needing attention across all projects).
3. **Connect shell & agent hooks** *(optional)*: Run `termfold integration install pwsh --preview` (or `bash` / `claude` / `codex`) to preview and install OSC 133 / agent state hooks.

```powershell
# Inspect and control live sessions from any shell or AI agent
termfold list
termfold explain <session-id>
termfold send <session-id> "dotnet test" --enter
termfold wait <session-id> --state idle --timeout 120
termfold restart <session-id> --resume
termfold read <session-id> --lines 40          # recent output as plain text
termfold notify "Deploy finished" --attention  # inside a TermFold terminal
termfold new --split . --dir down -- npm run dev
```

### Keyboard Shortcuts

Default Windows / Linux bindings. **Every key is rebindable** in Settings → Customize Shortcuts: a command can have several keys or none, including copy / paste / select-input inside the terminal, the workspace jumps, and the Enter / Ctrl+Enter / Esc keys of an exited pane; every key hint in the interface follows your bindings. Plain `Ctrl+V` / `Ctrl+A` / `Ctrl+X` are desktop defaults on Windows only and stand aside for full-screen programs such as vim. On macOS, use `⇧⌘P` for the command palette, `⌘T` for a new terminal, and `⌘D` / `⇧⌘D` for splits while `⌃C` remains available to the shell — see [macOS Keyboard Guide](docs/macos-keyboard.md) and [Terminal Keyboard Comparison](docs/terminal-keyboard-comparison.md).

| Shortcut | Action |
| --- | --- |
| `Ctrl+Shift+P` | Open Command Palette (type `!` for cross-project attention filter) |
| `Ctrl+Shift+J` | Go to the next terminal waiting for you (`⇧⌘U` on macOS) |
| `Ctrl+Shift+Space` | Pick a tool preset for a new terminal |
| `Ctrl+Shift+T` / `Ctrl+Shift+N` | New terminal in workspace / new workspace |
| `Ctrl+Shift+D` | Duplicate focused pane (same directory & program) |
| `Alt+Shift++` / `Alt+Shift+-` | Split vertically / horizontally |
| `Alt+Arrows` / `Alt+Shift+Arrows` | Move focus between panes / resize split |
| `Ctrl+Tab` / `Ctrl+Alt+1..8` / `Ctrl+Alt+9` | Next workspace / jump to workspace N / last workspace |
| `F2` / `Shift+F2` | Rename pane / workspace inline |
| `Ctrl+Shift+Alt+T` | Reopen last closed terminal |
| `Ctrl` + Numpad `+` / `-` / `0` | Zoom in / out / reset terminal font |
| `Ctrl+Alt+↑` / `↓` / `0` | Step window opacity / reset to opaque |
| `Ctrl+Alt+I` | Toggle workspace broadcast input |
| `F11` / `Alt+Enter` | Toggle full screen |
| `Enter` / `Ctrl+Enter` / `Esc` | On an exited pane: run again / resume the agent session / close |

### Architecture

| Component | Responsibility |
| --- | --- |
| `src/TermFold.Desktop` | Avalonia 12 / AtomUI 6.3.5 desktop UI, standalone controls (`SidebarPanel`, `TerminalPaneView`), view models (CommunityToolkit.Mvvm, compiled bindings), settings, localization, updater |
| `src/TermFold.SessionHost` | Isolated persistent PTY host, bounded replay buffer, OSC parser, event mailbox, optional `ProxyGuard` |
| `src/TermFold.Sessions` | Named-pipe / Unix-socket client, Protocol v2 event subscription, PTY stream adapter |
| `src/TermFold.Protocol` | Versioned (v2) JSON-lines protocol, structured error codes, AOT source-generated JSON context |
| `src/TermFold.Data` | SQLite configuration/layout store, environment inheritance, Git status service, update installer primitives |
| `src/TermFold.Cli` | `termfold` CLI control plane & hook integration installer |
| `tests/TermFold.Tests` | xUnit unit tests: project catalog, sidebar view model, command palette, update sources, session policy, localization and themes |
| `tests/TermFold.Smoke` | End-to-end PTY lifecycle, reconnect, OSC tracking, and protocol regression runner |
| `deploy/gitee-mirror` | Server-side GitHub → Gitee release mirror (systemd timer) |

### Build & Verification

Requires **PowerShell 7** and **.NET 10 SDK** (`10.0.403+` for Native AOT). For local Native AOT builds, install MSVC C++ Desktop tools (Windows), Clang + `zlib` dev headers (Linux), or Xcode Command Line Tools (macOS).

```powershell
# Build & launch
./scripts/run.ps1 -Release

# Build solution & run verification suites
dotnet build TermFold.slnx -c Release
dotnet test tests/TermFold.Tests -c Release
dotnet run --project src/TermFold.Data/Verification/TermFold.Data.Verification.csproj -c Release
dotnet run --project tests/GitChecks -c Release
dotnet run --project tests/ProxyChecks -c Release
dotnet run --project tests/MacShortcutChecks -c Release
dotnet run --project tests/TermFold.Smoke/TermFold.Smoke.csproj -c Release -- "$PWD/src/TermFold.SessionHost/bin/Release/net10.0/TermFold.SessionHost.exe"
./scripts/verify-ui.ps1 -Configuration Release   # add -RealInput to also drive the real mouse and keyboard (hands off meanwhile)

# Native AOT publish & package (Windows x64 example)
./scripts/publish.ps1 -Runtime win-x64 -Aot
./scripts/package.ps1 -Runtime win-x64 -Aot -SkipPublish
```

### Recovery, Limits & Documentation

- **Session recovery**: Reopening the UI reattaches to running sessions. After a reboot or host crash, TermFold restores launch specs and layout geometry, not process memory. Damaged history files are backed up locally as `*.invalid-<id>` before replacement (treat backups as private).
- **Platform notes**: Windows desktop acceptance runs in CI; macOS Command mappings pass automated key-map tests, while physical Mac title bar / gesture verification is tracked in [macOS Keyboard Guide](docs/macos-keyboard.md).
- **Documentation**: [Architecture Review](docs/architecture-review.md) · [AtomUI Migration](docs/atomui-migration.md) · [Optimization Backlog](docs/optimization-backlog.md) · [Roadmap](docs/roadmap.md) · [Proxy Guard](docs/proxy-guard.md) · [i18n Plan](docs/i18n-plan.md) · [Release Process](scripts/RELEASING.md) · [Gitee Mirror](docs/gitee-mirror-plan.md)

---

## 简体中文

### 项目简介

**TermFold** 是 [AtomUICommunity](https://github.com/AtomUICommunity) 生态下的跨平台多 Agent 终端工作台，基于 **.NET 10**、**Avalonia 12** 与官方 **AtomUI 6.3.5**（Ant Design Design Tokens，零 FluentTheme）构建。

与传统标签页终端不同，TermFold 通过独立的后台会话宿主（`TermFold.SessionHost`）将界面与 PTY 进程解耦，借助标准 OSC 转义序列感知每个窗格的命令与 Agent 状态，并提供可编程的 `termfold` CLI 控制面，让脚本与 AI Agent 无需截屏即可观测和编排终端会话。

### 核心特性

- **界面退出，任务不停**  
  选择「退出界面」时，构建任务、开发服务器、Shell 与 AI Agent 继续在 `TermFold.SessionHost` 中运行，再次打开即可无损重连（支持有界输出回放或关闭回放）；需要彻底结束后台会话时可选择「退出 TermFold」。
- **窗格级状态中枢与注意力收件箱**  
  原生解析 `OSC 0/2` 动态标题、`OSC 7` 工作目录、`OSC 133/633` 命令边界与退出码、`OSC 9/99/777/1337` 通知以及 `OSC 7501` Agent 状态。等待输入或命令失败的会话会自动聚合到侧边栏「需要你」收件箱（附带 Agent 的原话），每个项目显示有几个终端在等你，`Ctrl+Shift+J` 直接跳到下一个。后台终端在 Windows、macOS、Linux 上都会发系统通知，点击通知即打开对应终端；Agent 等你回答时任务栏按钮会闪烁。Agent 打印的用量上限（Claude Code、Codex）会显示在窗格上，并注明恢复时间。
- **面向脚本与 Agent 的 CLI 控制面（`termfold`）**  
  每个子进程默认注入 `TERMFOLD_SESSION_ID` 与 `TERMFOLD_PIPE`。通过 Protocol v2 可直接执行 `termfold list`、`new [--split <id> --dir right|down]`、`send`、`read`、`notify`、`stop`、`restart [--resume]`、`wait`、`events`、`state`、`explain` 以及 `integration install [pwsh|bash|claude|codex] [--preview|--uninstall]`。Claude Code 与 Codex 集成会上报每一轮的状态（工作中、需要你、已完成）以及 Agent 自己的会话 ID，「续接会话」因此能精确接上那一段对话，重启电脑后也一样。
- **结构化多窗格工作区**  
  按项目目录与工作区组织会话，支持递归嵌套分屏、拖动窗格标题栏重新排列、平铺预设（`grid` / `tall` / `fat`）、保存整棵分屏树及每个窗格命令与目录的布局模板（可导出为 JSON）、退出续接（`ResumeArguments`）、重启电脑后保留终端输出、三级作用域命令模板以及按需开启的工作区广播输入。
- **多 Agent 并行：Git worktree**  
  在项目右键菜单或命令面板中「在新 worktree 中开始任务」，获得独立目录与分支（`<仓库>-worktrees/<名称>`、`tf/<名称>`）；`.worktreeinclude` 中列出的被忽略文件（如 `.env`）会一并复制。关闭该目录最后一个终端时会询问是否删除，并先说明会丢失什么；含有其他分支没有的提交的分支会保留。
- **原生 AtomUI 桌面体验**  
  采用官方 AtomUI 控件与 5 套 Ant Design Token 配色方案（深色 / 浅色紧凑密度），内置 Windows Terminal 习惯键位与自定义改绑、**简体中文 / 繁体中文 / English** 实时切换、按数据目录单实例唤起、Windows 原生托盘菜单（`Shell_NotifyIcon`）及全平台 **Native AOT** 发布包。
- **提示符主题开箱即用**  
  内置 Nerd Fonts 图标字体，Oh My Posh、Starship、Powerline 提示符无需另装字体即可正常显示图标；已自行安装的 Nerd Font 优先使用，所有字体均可在设置中更换。

### 安装方式

前往 [GitHub Releases](https://github.com/AtomUICommunity/TermFold/releases/latest) 下载对应平台安装包，并使用同名 `.sha256` 文件校验完整性（Windows 使用 `Get-FileHash`，Linux 使用 `sha256sum`，macOS 使用 `shasum -a 256`）。

| 平台 | 安装包 | 说明 |
| --- | --- | --- |
| **Windows 10/11 (x64)** | `TermFold-<ver>-win-x64-setup.exe` | 按当前用户安装（支持简体中文与英语）；`.zip` 包用于内置自更新。 |
| **Linux (x64)** | `.deb` · `.rpm` · `.pkg.tar.zst` · `.tar.gz` | 分别对应 Debian/Ubuntu、Fedora/RHEL、Arch 原生包，或便携解压运行 `./TermFold`。 |
| **macOS 12+ (arm64 / x64)** | `TermFold-<ver>-osx-<arch>.dmg` · `.tar.gz` | Apple Silicon 选 `osx-arm64`，Intel 选 `osx-x64`，拖入「应用程序」即可。 |

**国内用户**：每次发版后不久，Windows 自更新包和 macOS 安装包（`.dmg`、`.tar.gz`）会同步到 [Gitee Releases](https://gitee.com/yuexiaobai/term-fold/releases)。内置更新程序同时检查 Gitee 与 GitHub，版本相同时从 Gitee 下载，无需任何设置。Windows 安装程序和 Linux 安装包请从 GitHub 下载。

> **安全提示**：当前发布包尚未进行系统级代码签名，请按系统安全策略放行。发布包均以 Native AOT 编译，无需额外安装 .NET 运行时，但请保持 `host/`、`cli/` 及原生库与主程序同目录存放。

### 快速上手

1. **创建工作区**：打开 TermFold，添加项目目录并启动终端。
2. **分屏与导航**：使用 `Alt+Shift++` / `Alt+Shift+-` 拆分窗格，`F2` 就地重命名窗格，`Ctrl+Shift+P` 打开命令面板（输入 `!` 可跨项目筛选等待输入或失败的会话）。
3. **接入 Shell / Agent Hook**（可选）：运行 `termfold integration install pwsh --preview`（或 `bash` / `claude` / `codex`）预览并安装 OSC 133 与 Agent 状态钩子。

```powershell
# 在任意终端或 AI Agent 中查看与编排会话
termfold list
termfold explain <session-id>
termfold send <session-id> "dotnet test" --enter
termfold wait <session-id> --state idle --timeout 120
termfold restart <session-id> --resume
termfold read <session-id> --lines 40          # 以纯文本读取最近输出
termfold notify "部署完成" --attention          # 在 TermFold 终端内执行
termfold new --split . --dir down -- npm run dev
```

### 默认快捷键

下表为 Windows / Linux 默认键位。**所有快捷键都可在「设置 → 自定义快捷键」中修改**：一个命令可以绑定多个键，也可以一个都不绑；终端内的复制 / 粘贴 / 选中命令行、工作区跳转、已退出窗格的 Enter / Ctrl+Enter / Esc 都包括在内，界面上所有按键提示都跟随你的设置。单独的 `Ctrl+V` / `Ctrl+A` / `Ctrl+X` 只在 Windows 上默认启用，并在 vim 等全屏程序中让给程序。macOS 默认使用 `⇧⌘P` 命令面板、`⌘T` 新建终端、`⌘D` / `⇧⌘D` 分屏，`⌃C` 完整保留给 Shell，详见 [macOS 键位指南](docs/macos-keyboard.md) 与 [终端键盘对照](docs/terminal-keyboard-comparison.md)。

| 快捷键 | 功能 |
| --- | --- |
| `Ctrl+Shift+P` | 打开命令面板（输入 `!` 跨项目筛选待处理会话） |
| `Ctrl+Shift+J` | 跳到下一个等你的终端（macOS 为 `⇧⌘U`） |
| `Ctrl+Shift+Space` | 选择工具预设新建终端 |
| `Ctrl+Shift+T` / `Ctrl+Shift+N` | 当前工作区新建终端 / 新建工作区 |
| `Ctrl+Shift+D` | 复制当前焦点窗格（同目录、同程序） |
| `Alt+Shift++` / `Alt+Shift+-` | 左右分屏 / 上下分屏 |
| `Alt+方向键` / `Alt+Shift+方向键` | 切换焦点窗格 / 调整分割比例 |
| `Ctrl+Tab` / `Ctrl+Alt+1..8` / `Ctrl+Alt+9` | 下一工作区 / 跳到第 N 个工作区 / 最后一个工作区 |
| `F2` / `Shift+F2` | 就地重命名终端 / 工作区 |
| `Ctrl+Shift+Alt+T` | 重开最近关闭的终端 |
| `Ctrl` + 小键盘 `+` / `-` / `0` | 放大 / 缩小 / 重置终端字号 |
| `Ctrl+Alt+↑` / `↓` / `0` | 调整窗口不透明度 / 重置为不透明 |
| `Ctrl+Alt+I` | 切换当前工作区广播输入 |
| `F11` / `Alt+Enter` | 切换全屏 |
| `Enter` / `Ctrl+Enter` / `Esc` | 已退出的窗格：重新运行 / 续接 Agent 会话 / 关闭 |

### 项目架构

| 模块 | 职责 |
| --- | --- |
| `src/TermFold.Desktop` | Avalonia 12 / AtomUI 6.3.5 桌面主程序、独立控件（`SidebarPanel`、`TerminalPaneView`）、视图模型（CommunityToolkit.Mvvm，编译期绑定）、设置、三语本地化与自更新 |
| `src/TermFold.SessionHost` | 独立持久化 PTY 宿主、有界回放缓冲、OSC 解析、事件队列与可选 `ProxyGuard` |
| `src/TermFold.Sessions` | 命名管道 / Unix Socket 客户端、Protocol v2 事件订阅、PTY 流适配 |
| `src/TermFold.Protocol` | Protocol v2 JSON-lines 协议、结构化错误码与 Native AOT 源生成序列化上下文 |
| `src/TermFold.Data` | SQLite 配置与布局存储、环境变量继承解析、Git 状态服务与更新文件替换原语 |
| `src/TermFold.Cli` | `termfold` CLI 控制面与 Shell / Agent Hook 安装器 |
| `tests/TermFold.Tests` | xUnit 单元测试：项目目录、侧边栏视图模型、命令面板、更新源、会话策略、本地化与主题 |
| `tests/TermFold.Smoke` | 真实 PTY 生命周期、断线重连、OSC 解析与协议回归验证套件 |
| `deploy/gitee-mirror` | 服务器端 GitHub → Gitee 发布包镜像（systemd 定时器） |

### 本地构建与验证

需准备 **PowerShell 7** 与 **.NET 10 SDK**（Native AOT 需 `10.0.403+`）。本地编译 AOT 时，Windows 需 MSVC C++ 桌面开发工具与 Windows SDK，Linux 需 Clang 与 `zlib` 开发包，macOS 需 Xcode 命令行工具。

```powershell
# 构建并启动
./scripts/run.ps1 -Release

# 编译解决方案并运行回归验证
dotnet build TermFold.slnx -c Release
dotnet test tests/TermFold.Tests -c Release
dotnet run --project src/TermFold.Data/Verification/TermFold.Data.Verification.csproj -c Release
dotnet run --project tests/GitChecks -c Release
dotnet run --project tests/ProxyChecks -c Release
dotnet run --project tests/MacShortcutChecks -c Release
dotnet run --project tests/TermFold.Smoke/TermFold.Smoke.csproj -c Release -- "$PWD/src/TermFold.SessionHost/bin/Release/net10.0/TermFold.SessionHost.exe"
./scripts/verify-ui.ps1 -Configuration Release   # 加 -RealInput 会同时用真实鼠标键盘验证（期间请勿操作电脑）

# Native AOT 发布与打包（以 Windows x64 为例）
./scripts/publish.ps1 -Runtime win-x64 -Aot
./scripts/package.ps1 -Runtime win-x64 -Aot -SkipPublish
```

### 故障恢复与相关文档

- **会话恢复与限制**：连接中断时重开界面即可重连运行中的会话；系统重启或宿主异常退出后可恢复启动配置与分屏布局，无法恢复进程内存。若历史文件包含损坏记录，替换前会自动备份为同目录 `*.invalid-<id>`（包含路径/环境信息，请勿公开）。
- **平台验证说明**：Windows 桌面验收已接入 CI；macOS Command 键位已通过自动化映射测试，真机标题栏与手势验收进度见 [macOS 键位指南](docs/macos-keyboard.md)。
- **文档导航**：[架构评审](docs/architecture-review.md) · [AtomUI 迁移](docs/atomui-migration.md) · [优化清单](docs/optimization-backlog.md) · [版本规划](docs/roadmap.md) · [代理预检说明](docs/proxy-guard.md) · [多语言方案](docs/i18n-plan.md) · [发布流程](scripts/RELEASING.md) · [Gitee 镜像](docs/gitee-mirror-plan.md)

---

## License

TermFold is open-source software licensed under **LGPL-3.0-or-later** — see [LICENSE](LICENSE) and [COPYING](COPYING). Third-party notices are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

本项目基于 **LGPL-3.0-or-later** 许可证开源，第三方组件声明见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
