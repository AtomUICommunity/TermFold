# AtomUI 生态项目收录稿：TermFold

## 申请表内容

| 字段          | 内容                                          |
| ------------- | --------------------------------------------- |
| 项目名称      | TermFold                                      |
| 归属分类      | 应用                                          |
| 支持平台      | Windows、macOS、Linux                         |
| 仓库地址      | https://github.com/AtomUICommunity/TermFold   |
| 官网/演示地址 | 留空                                          |
| 公司名称      | 留空                                          |
| 申请人        | yuechangyue                                   |
| 联系方式      |                                               |
| 项目简介      | 粘贴下方「项目简介」分隔线之后的全部 Markdown |

**留言**

> 您好，申请收录 TermFold。项目已在 AtomUICommunity 组织下开源，界面使用 AtomUI 6.4.0，当前版本 0.3.4。
> 建议标签：终端、AI Agent、MCP、SSH、Avalonia、AtomUI、NativeAOT。
> 封面图（1600×900）：https://cdn.jsdelivr.net/gh/AtomUICommunity/TermFold@main/docs/atomui-ecosystem/images/cover.png
> 繁体中文与英文正文：https://github.com/AtomUICommunity/TermFold/tree/main/docs/atomui-ecosystem（termfold.zh-TW.md、termfold.en.md，均配对应语言截图）
> 简介中的截图以外链引用，原图在仓库 docs/atomui-ecosystem/images 目录，可直接转存。感谢审核！

## 项目简介

---

基于 Avalonia 与 AtomUI 构建的跨平台多 Agent 终端工作台，关闭界面后会话继续运行，把分屏、待处理提醒、Git 审阅与 SSH/SFTP 收进同一个窗口，并可用 CLI 与 MCP 编排。

TermFold 是一个为并行任务和 AI 编程 Agent 设计的桌面终端工作台。同时开着几个 Agent、一个开发服务器和一串构建任务时，它帮你解决两件事：哪个窗格在等你，以及关掉窗口后任务还在不在。

它把界面和终端进程分开。所有会话都运行在独立的后台宿主里，退出界面后，构建、开发服务器和 Agent 照常工作，再次打开就能接着看。界面基于 .NET 10、Avalonia 12 与 AtomUI 6.4 构建，发布包以 Native AOT 编译，不需要另装 .NET 运行时。

## 核心能力

- **界面退出，任务不停**：选择「退出界面」只关闭窗口，会话留在后台宿主中继续运行；重新打开后自动重连并回放最近的输出。
- **「需要你」收件箱**：等待输入或执行失败的会话会集中到侧边栏，`Ctrl+Shift+J` 直达下一个；后台终端可发送系统通知，在 Windows 上点击即可跳到对应窗格。
- **面向 AI Agent**：内置 Claude Code、Codex、Gemini CLI、OpenCode、Aider 与 Copilot CLI 预设。前三者安装集成后会上报每轮状态和会话 ID，重启电脑后仍能续接原来的对话。
- **可编程的 CLI 与 MCP**：用 `termfold` 命令列出、新建、读取、写入和等待会话；`termfold mcp` 把会话工具提供给支持 MCP 的 Agent。
- **工作区与分屏**：按项目目录组织工作区，支持嵌套分屏、拖动重排、单窗格放大、广播输入和多窗口。
- **Git 审阅与 Worktree**：在侧滑抽屉里查看 Diff、暂存和提交，也能把 Diff 直接发给 Agent；并行任务可放进独立 worktree，完成后合并或创建 PR。
- **SSH 与 SFTP**：自动读取 `~/.ssh/config`，在终端旁打开 SFTP 文件栏，支持拖拽上传、本地编辑后自动回传和断线重连；Windows 上同时支持 WSL 与 Git Bash。

## 功能演示

下图是一个日常开发工作区：左侧跑测试并用 `termfold list` 查看会话，右上是开发服务器，右下的发布脚本停在部署确认处。脚本用一条 `termfold notify --attention` 发出提醒，侧边栏的「需要你」随即出现它的入口。

![TermFold 工作区](https://cdn.jsdelivr.net/gh/AtomUICommunity/TermFold@main/docs/atomui-ecosystem/images/01-workspace.png)

_图 1：三个会话并排运行，等待确认的发布脚本出现在侧边栏「需要你」中。_

工作区多了以后，按住 `Ctrl` 再按 `Tab` 会弹出切换卡片，最近用过的排在前面。每张卡片画出该工作区的分屏布局，列出其中的终端，等待处理的会话用橙色标记；松开 `Ctrl` 即切换，按 `↑` / `↓` 还能换到其他项目。

![工作区切换卡片](https://cdn.jsdelivr.net/gh/AtomUICommunity/TermFold@main/docs/atomui-ecosystem/images/05-workspace-switcher.png)

_图 2：按住 `Ctrl+Tab` 预览每个工作区的布局与状态，不用逐个切过去找。_

点击状态栏的分支名，右侧滑出 Git 审阅抽屉。看完改动可以直接暂存、提交，或把 Diff 发给正在运行的 Agent。

![Git Diff 审阅](https://cdn.jsdelivr.net/gh/AtomUICommunity/TermFold@main/docs/atomui-ecosystem/images/02-git-review.png)

_图 3：不离开终端就能查看 Diff、暂存和提交。_

常用操作都在命令面板里。输入 `!` 查看待处理会话，`#` 查找命令模板，`>` 搜索历史命令。

键位贴近 Windows Terminal 的习惯：`Ctrl+Shift+P` 打开命令面板，`Alt+Shift++` / `Alt+Shift+-` 分屏，`Ctrl+K` 用自然语言生成命令。所有快捷键都可以自定义，macOS 使用对应的 `⌘` 键位，完整列表见仓库 README。

![命令面板](https://cdn.jsdelivr.net/gh/AtomUICommunity/TermFold@main/docs/atomui-ecosystem/images/03-command-palette.png)

_图 4：命令面板集中了分屏、新建终端、搜索和会话操作。_

界面提供 5 套配色，深色与浅色随时切换，终端配色会一起变化。

![浅色主题](https://cdn.jsdelivr.net/gh/AtomUICommunity/TermFold@main/docs/atomui-ecosystem/images/04-light-theme.png)

_图 5：同一工作区在浅色主题下的显示。_

## 工作方式

```text
TermFold.Desktop（Avalonia + AtomUI） ──┐
termfold CLI / MCP（脚本与 Agent）    ──┼──▶ TermFold.SessionHost ──▶ Shell / Agent / SSH
                                        │     独立后台进程，持有全部 PTY
        命名管道（Windows）/ Unix Socket ┘
```

界面和 CLI 通过同一套本地协议访问会话宿主，因此脚本写入终端时不会和界面抢占连接。宿主解析标准 OSC 序列，从中得到工作目录、命令边界、退出码、进度和 Agent 状态，不需要截屏或猜测屏幕内容。

## 快速开始

从 [Releases](https://github.com/AtomUICommunity/TermFold/releases) 下载安装包，添加一个项目目录即可新建终端。需要让 Agent 上报状态时，先预览再安装集成：

```powershell
termfold integration install claude --preview
termfold integration install claude
```

在脚本或另一个 Agent 中操作会话：

```powershell
termfold list --compact
termfold new --split . --dir right -- npm run dev
termfold send <session-id> "dotnet test" --enter
termfold wait <session-id> --state idle --timeout 120
termfold read <session-id> --lines 40
```

从源码构建需要 .NET 10 SDK 与 PowerShell 7：

```powershell
dotnet build TermFold.slnx -c Release
```

## 适用场景

- **同时运行多个 AI 编程 Agent**：不用逐个窗口查看，谁在等确认一眼可见。
- **长时间任务**：构建、测试和开发服务器不再随窗口关闭而中断。
- **让脚本或 Agent 操作终端**：通过 CLI 或 MCP 新建、写入、等待和读取会话。
- **本地与远程混合开发**：PowerShell、WSL、Git Bash 和 SSH 放在同一个工作区。

## 限制与说明

- TermFold 仍在快速迭代，Windows 10/11 x64 是目前验证最充分的平台。
- Linux 提供 x64 的 deb、rpm、Arch 包和 tar.gz，原生桌面环境仍在补充实机验证。
- macOS 目前仅提供 Apple Silicon 包，尚未完成实机验证；最近一个含 macOS 包的版本是 0.3.3。
- 发布包尚未做代码签名，首次运行可能出现系统安全提示。
- 后台会话可以跨界面重启保留，但不能跨系统重启保留进程；重启后由 TermFold 重新打开终端，受支持的 Agent 可续接原对话。
- 项目采用 LGPL-3.0-or-later 许可证。
