# 竞品分析

> **最后更新**：2026-12-10
> **维护方式**：每发现一个新竞品，在「§1 全景图」加一行，在「§6 可借鉴清单」加一条，在「§9 更新日志」记一笔。
> **判断口径**：只记录**开源或可公开获取**的产品；商业闭源产品单独标注。
> **深度版**：[competitive-deep-dive.md](competitive-deep-dive.md) —— 2026-12-10 独立重做的页面级核验（20 个竞品），修正了本文 6 处事实错误，并把可借鉴清单落成带代码位置、验收标准与成本估算的 P0/P1/P2 优化项。**两份文档冲突时以深度版为准。**

---

## 0. 我们的定位

> **给 Windows Terminal 的分屏，加上每个窗格的标题。**

一句话展开：

- Windows Terminal 的分屏很好用，但**分屏之后每个窗格没有标题**
- 不开分屏，标签页一排放不下；项目一多，就不知道哪一格在跑什么
- TermFold 用「**项目分组树 + 每格标题栏 + 标题持久化**」解决这个问题
- 并且**快捷键尽量对齐 Windows Terminal**，降低学习成本
  - ⚠️ 2026-12-10 核对：目前**不是 1:1**。`Ctrl+Shift+N` 在 WT 中是"新窗口"，在我们这里是新建会话；WT 的 `Ctrl+Shift+D`（复制标签页）、`Alt+Shift+D`（复制窗格）、`Ctrl+Alt+1..9`（跳转到第 N 个标签页）尚未实现。补齐之前，对外宣传请用"对齐"而不是"1:1"。

**技术护城河**（四元组，目前无人同时占住）：

```
.NET 10 + Avalonia 原生
        ×
Windows ConPTY 一等公民
        ×
快捷键 1:1 对齐 Windows Terminal
        ×
自研双进程隔离协议（UI 关了进程还在）
```

---

## 1. 竞品全景（五层）

| 层 | 代表 | 与本项目关系 |
|---|---|---|
| **① 项目感知终端管理器** | shelldeck、Termul/Troupe、Terry、**CLI-Manager**、**DPlex**、Terminay、Cosmos Terminal | 🔴 **直接竞品**，功能重合 80–90% |
| **② AI 集成终端 / 多路复用器** | Wave Terminal、Zellij、**herdr** | 🟠 解决同一问题，形态不同 |
| **③ AI Agent 编排台** | hive、ccmanager、workmux、Roost、Warren、Tessera、Stoa、TermDeck、Cleat、Agent Deck、Mullion、Conductor、Crystal、Superset | 🟡 功能更重，定位不同 |
| **④ 传统终端模拟器** | Windows Terminal、Warp、Tabby、Ghostty、WezTerm、Kitty、Alacritty | ⚪ 参照系，非竞品 |
| **⑤ 移动端终端** | AnotherTerm、Termdock（另有一个**同名 "TermFold"** 的移动端终端，⚠️ 需核查商标/搜索结果冲突） | ⚪ 不同平台 |

> **2026-12-10 核验说明**：粗体项与 §2.6 均已逐一打开 GitHub 页面核实；Termul 页面抓取失败，内容仍待核实；§3 中 Crystal / Superset 的链接指向第三方 PR，不是项目主页，需替换。

---

## 2. 核心竞品详表

### 2.1 🔴 `shelldeck` — 重合度最高（~90%）

| 项 | 内容 |
|---|---|
| **仓库** | [codejunction/shelldeck](https://github.com/codejunction/shelldeck) |
| **技术栈** | Python 3.12+（uv、FastAPI、SQLite、pywinpty/ConPTY）+ 浏览器 xterm.js，MIT；核验时 ★2、22 commits、v0.0.12，**体量很小** |
| **核验补充** | 终端 agent 互操作命令 `sd spawn / handoff / peek / tell`；侧栏可管理 SSH / RDP 机器；每项目上下文文件；Git 图 |
| **平台** | **Windows 优先**（PowerShell 安装脚本），Linux 可用 |
| **自述** | *"Your terminals, **organised by project**. In the browser, on your own machine. Real shells (PowerShell, cmd, Git Bash, WSL, bash, zsh, fish) **grouped by project**, in **split or free-floating panes that survive restarts**."* |

**功能对照**

| 功能 | shelldeck | 我们 |
|---|:---:|:---:|
| 项目分组 | ✅ | ✅ |
| 分屏 | ✅ | ✅ |
| 自由浮动窗格 | ✅ | ❌ |
| 重启后会话存活 | ✅ | ✅ |
| 多 Shell（PS/cmd/WSL/bash/zsh/fish） | ✅ | ⚠️ PS/cmd/sh/bash |
| 每格标题 | ❓ | ✅ |
| WT 快捷键 | ❌ | ✅ |
| 原生桌面 | ❌ 浏览器 | ✅ |

**它的软肋**（我们的机会）
- 浏览器形态 → 启动慢、常驻内存高、要开端口
- Python 运行时 → 安装链路长（先装 `uv` 再装包）
- 无 WT 快捷键

**可借鉴**
- 自由浮动窗格（free-floating panes）
- 一键安装脚本（`irm ... | iex`）

**安装方式**（用于实测对比）
```powershell
irm https://raw.githubusercontent.com/codejunction/shelldeck/main/install.ps1 | iex
```

---

### 2.2 🔴 `Termul` / `Troupe` — 功能最全

| 项 | 内容 |
|---|---|
| **仓库** | [gnoviawan/termul](https://github.com/gnoviawan/termul)（⚠️ 2026-12-10 页面抓取失败，下表沿用旧资料，未核实） |
| **技术栈** | Tauri + React |
| **平台** | 跨平台（依赖 WebView2） |
| **自述** | *"**Terminal Ultimate Manager** — cross-platform desktop terminal manager. Organize terminals by workspace with **persistent sessions**, multiple shell, **split panes**, embedded browser tabs, and a built-in code & markdown editor."*<br>*"**Troupe** — A modern, **project-aware** terminal manager. Workspaces as first-class citizens... organize terminals by project with **persistent sessions, snapshots**, and a clean tabbed interface. Each project also gets **ACP agent chats and Git and worktree tools**, plus **SSH sessions and remote access from your phone**."* |

**它比我们多的**
- Git worktree 工具
- ACP agent 聊天
- SSH 会话
- 手机远程访问
- 内置代码 / Markdown 编辑器
- 会话快照（snapshots）
- 嵌入式浏览器标签

**它的软肋**
- Tauri → 强依赖 WebView2，Windows 上装不上就废
- 功能过多 → 复杂度高，启动慢

**可借鉴**（按 ROI 排序）
1. **会话快照**（snapshot）— 保存/恢复整个工作区状态
2. **Git worktree 工具** — 每会话一个 worktree
3. 内置编辑器 — 低优先级

---

### 2.3 🔴 `Terry` — 中文项目，功能密度最高

| 项 | 内容 |
|---|---|
| **仓库** | [bindoffice/terry](https://github.com/bindoffice/terry) |
| **技术栈** | **Rust + GPUI**（Zed 的 GPU UI 框架），GPL-3.0；核验时 ★11、220 commits |
| **平台** | macOS / Linux / Windows x86_64 |
| **自述** | *"**Terry 把终端变成真正的工作区。** 分组管理 Shell、就近浏览文件，AI Agent 随时在侧边待命 —— 为天天泡在命令行的人而生。"* |

**完整功能清单**

| 功能 | 说明 |
|---|---|
| 终端工作区 | 分组管理多个终端，`ctrl-alt-shift-up/down` 切换分组 |
| **自动平铺布局** | `manual / splits / tall / fat / grid / stack / horizontal / vertical`（类似 kitty） |
| **广播输入** | `ctrl-alt-b` 一次键入同时发送到组内所有终端 |
| 标签管理 | `cmd-shift-t` 重新打开最近关闭的终端，**恢复工作目录 / Profile / SSH / tmux 启动方式 / 配色 / 字号** |
| 命令行 | `terry new-tab --cwd ~/src`、`terry send-text "cargo test"`、`terry run`、`terry session save/load` |
| **Shell 集成** | zsh/fish 开箱即用：**OSC 133 / VS Code OSC 633** 提示符标记 + **OSC 7** 工作目录跟踪 |
| 终端配置档 | 命名 Profile 覆盖 Shell / 环境变量 / 工作目录 / 启动后命令 |
| tmux 会话 | 选择器可直接挂载 tmux 会话 |

**它的软肋**（2026-12-10 更正：旧版写的"包装 tmux / 无原生 GUI"有误，它是 GPUI 原生 GUI，tmux 只是可选的集成）
- 进程常驻守护进程（关窗后终端存活）**仅支持 Unix**，在 Windows 上做不到"UI 关了进程还在"，这正是我们的机会
- GPL-3.0，商业集成受限

**核验补充**：重启后恢复分组、布局、cwd 和标题；`terry agents`、`terry wait --state blocked` 可以让脚本等待 agent 进入阻塞状态；OSC 99 桌面通知。

**可借鉴**（全部高 ROI）
1. **OSC 133/633 提示符标记** — 知道"命令运行中/已完成"
2. **OSC 7 工作目录跟踪** — 自动同步当前目录
3. **广播输入** — 一组终端同时执行
4. **自动平铺布局** — 8 种预设
5. **CLI 控制** — `terry send-text` / `session save/load`
6. **标签恢复** — 重开最近关闭的终端

---

### 2.4 🟠 `Zellij` — **已经解决了我们的核心问题**

| 项 | 内容 |
|---|---|
| **仓库** | [zellij-org/zellij](https://github.com/zellij-org/zellij) |
| **技术栈** | Rust TUI |
| **官方博客** | [Use Zellij to manage multiple coding agents across multiple sessions](https://zellij.dev/tutorials/zellij-with-coding-agents/)（2026-11-10） |

**关键引述**

> *"I keep **one zellij session per project**, and most of them have a Claude Code agent running inside. **Four or five at once is normal.** Zellij's built-in session manager... **Claude Code continuously sets the terminal title via an OSC escape, which zellij surfaces as the pane title.** You can read another session's pane titles from outside it."*
> —— [Knowing which Claude is stuck](https://benswift.me/blog/2026/07/10/knowing-which-claude-is-stuck/)

**结论**：Zellij 用户已经在用「**一个项目一个 session + OSC 自动设 pane title**」解决"哪个 Claude 卡住了"。

**它的软肋**：TUI，没有 GUI、没有鼠标拖拽、没有标题栏、没有项目树。

**可借鉴**
1. **OSC 自动标题**（最高优先级，见 §6）
2. Session manager 的**跨 session 标题读取**（`zellij --session X action list-panes`）

---

### 2.5 🟠 `Wave Terminal` — 22.8k star，**维护模式**（⚠️ 2026-12-10 更正：不是"已停更"）

| 项 | 内容 |
|---|---|
| **仓库** | [wavetermdev/waveterm](https://github.com/wavetermdev/waveterm) |
| **技术栈** | Electron + Go，Apache-2.0 |
| **Star** | **22.1k** |
| **自述** | *"An open-source, AI-integrated, cross-platform terminal for macOS, Linux, and Windows. **Block-based UI, durable SSH sessions**, and Wave AI."* |

**停更证据**（来自 2026-08-17 的第三方竞品分析）

> *"Most important new finding: **development has visibly stalled** — no release since v0.14.5 (2026-04-16) and **zero public commits from founder/CEO Mike Sawka anywhere on GitHub since 2026-05-10**."*

> ⚠️ **2026-12-10 页面级复核：上述结论已过期，不要据此写"已死"。** 实测：最新提交 `2c128dd` 为 **2026-12-10T06:19Z**（抓取当天），最新 tag `v0.14.6-beta.5`（同日），beta 链自 12-05 起连续 6 个。但 **stable 仍停在 `v0.14.5`（2026-04-16）**，且同期提交 `#3629` 把 `CONTRIBUTING.md` 改成 "maintenance-mode expectations"、删除 `ROADMAP.md`。
> 准确表述：**活跃提交 + 维护模式 + stable 长期不发版** —— 可挖功能，不必怕紧跟。

**这是市场真空。** 22k star 的用户群没有维护者。

**可借鉴**
- Block-based UI（每个 block 是一个独立组件）
- 拖拽布局
- AI 上下文感知

---

### 2.6 🆕 2026-12-10 新增核验竞品

> 来源：GitHub 页面逐个打开核实。Star 数为抓取当时页面显示的数值；页面未显示最近发布日期。

| 项目 | 技术栈 / 协议 | 平台 | ★ | 与我们的关系 |
|---|---|---|---:|---|
| [dark-hxx/CLI-Manager](https://github.com/dark-hxx/CLI-Manager) | Tauri 2 + React 19 + Rust，AGPL-3.0 | **Windows 完整测试**、macOS；Linux 实验 | 818 | 🔴 **最危险的直接竞品**：同样 Windows 优先、项目分组、守护进程常驻 |
| [herdrdev/herdr](https://github.com/herdrdev/herdr) | Rust 单二进制，Apache-2.0 | macOS / Linux；Windows beta（PS 安装） | **55,076（2026-12-10 复核为真）** | 🟠 agent 运行时 + 多路复用器，标杆级：`working/blocked/idle` + socket API + 18 个 agent 的 resume 对照表 + OSC 0/2 标题 |
| 🆕 [openwong2kim/wmux](https://github.com/openwong2kim/wmux) | TS/Electron + **原生 ConPTY** | Win 10/11、macOS（+iOS 客户端） | 479 | 🔴 **Windows 优先正面撞车**：Fleet 注意力列表（Needs you 置顶）、1 prompt → 8 worktree、手机答权限 |
| 🆕 [yandanp/Connexio](https://github.com/yandanp/Connexio) | Tauri 2 + Rust | 三平台 | 486（⚠️ 第三方同步值 26，星数可采信度低） | 🔴 项目即工作区：每项目独立终端页、会话持久、任务运行器、SSH、移动端 |
| 🆕 [jasonsuhari/gridbash](https://github.com/jasonsuhari/gridbash) | Rust 原生，npm 分发 | 三平台 | 132 | 🔴 终端"网格"跑 agent + `ctl list --json` 控制面 + 可选 worktree |
| 🆕 [dspv/caprock](https://github.com/dspv/caprock) | Go（桌面壳 + 独立 daemon） | 三平台 | 64 | 🔴 跨项目 tabs/分屏 + 花费限额 + 手机审批 |
| 🆕 [empty-user77/agentty](https://github.com/empty-user77/agentty) | Rust + GPUI + alacritty_terminal | 三平台 | 25 | 🔴 原生 GPU 终端 + 卡片式 token/费用 + 插件体系 |
| [Ron537/DPlex](https://github.com/Ron537/DPlex) | Electron 39 + React + node-pty，MIT | 三平台 | 22 | 🔴 形态最像我们：分屏 + 项目分组 + AI 会话 |
| [lucascaro/hive](https://github.com/lucascaro/hive) | Go 守护进程 + Wails GUI，GPL-3.0 | macOS 为主 | 11 | 🟡 架构与我们同构（daemon + GUI） |
| [kbwo/ccmanager](https://github.com/kbwo/ccmanager) | TypeScript CLI，MIT | 跨平台 | 1.3k | 🟡 worktree × 多 agent 会话 |
| [raine/workmux](https://github.com/raine/workmux) | Rust CLI，MIT；后端 tmux / WezTerm / kitty / Zellij | 类 Unix | 3.1k | 🟡 worktree + 窗口布局一键生成 |
| [markwylde/terminay](https://github.com/markwylde/terminay) | Electron + Dockview，AGPL-3.0 | 三平台 + Linux 服务端 | 27 | 🟠 项目标签 + 远程配对 |
| [eddiexux/termgrid](https://github.com/eddiexux/termgrid) | Rust ratatui TUI | macOS | 0 | ⚪ 早期，但"网格预览"值得借鉴 |
| Cosmos Terminal | Tauri v2 + xterm.js | Windows | — | 🔴 Windows 项目 → 标签两级结构（仅见于搜索结果，未核验） |

#### 各家优势提炼（我们该学什么）

| 竞品 | 它做得比我们好的地方 | 对 TermFold 的启示 | 落到 |
|---|---|---|---|
| **CLI-Manager** | ① 守护进程托管任务，关窗后继续运行并可重新附着；② Claude/Codex **hook 通知**（任务完成、等待审批）；③ Claude Code 子 agent **自动开分屏**；④ worktree 隔离 + "完成向导"（提交→合并→清理）；⑤ 每个项目可切换不同的模型服务商 | ①我们已有，要守住；②③是"多 agent 工作台"刚需，且实现成本低（读 hook 或 OSC 即可） | §6 #1、#10；remediation §1.1 |
| **herdr** | ① 机器重启后**恢复布局并 resume agent 会话**（承认原进程不可能存活）；② 窗格状态 working / blocked / idle；③ CLI 与 socket API，**agent 之间可以互相开窗格、发提示、等待对方**；④ 多机器 SSH 视图 | 重启恢复的正确做法是**恢复结构 + 重新执行 resume 命令**，而不是假装进程还活着；我们的 Host 状态文件里已有完整 LaunchSpec，差的只是 UI 这一层 | remediation §1.1 |
| **DPlex** | ① 重启后 AI 会话标签带着分屏、cwd、**resume 命令**一起回来；② 历史会话列表，一键 resume（Claude Code / Copilot CLI）；③ **注意力收件箱**：集中列出所有等待审批或输入的会话 | "注意力收件箱"比给每个窗格加闪烁更适合 5 个以上并发的场景，可以做在侧栏顶部 | §6 #10 |
| **Terry** | 广播输入、8 种自动平铺、重开最近关闭、`wait --state blocked` 脚本化、OSC 7/133/99 | 已在 §2.3 / §6 中列出；新增 `wait` 语义，适合进 CLI 控制（§6 #9） | §6 #5–#9 |
| **hive** | 每个项目一张**网格总览**（⌘G）、跨项目临时网格；会话间消息 `hived msg` / `hived wait`；BEL 触发通知 | "网格总览"能低成本解决"一眼看清所有 agent 状态"的问题，对标我们的工作区标签栏 | 新增 §6 #16 |
| **ccmanager / workmux** | 一条命令完成"建 worktree + 开窗口布局 + 复制 gitignored 配置 + 跑 setup hook"；`.worktreeinclude`；状态变化 hook | 若将来做 worktree（目前在 §6 #11"暂不做"），直接借鉴 `.worktreeinclude` 与"合并即清理"的流程 | §6 #11 |
| **Terminay** | asciicast 会话录制与回放；宏；窗格弹出为独立窗口 | 回放可以复用我们 Host 的 replay 缓冲；弹出窗口对多显示器用户有用 | 0.3.0 候选 |
| **termgrid** | 每个格子自动识别 git 项目、分支、worktree；Claude 完成后显示未读角标 | 窗格标题旁显示**分支名 + 未读角标**，几乎零成本 | §6 #2 增强 |
| **shelldeck** | `sd handoff`：一个终端把任务转交给另一个终端里的 agent | agent 间协作是 2026 年的新方向，先记录，暂不做 | 观察 |

#### 修正后的威胁判断

1. **CLI-Manager 已经占住"Windows 优先 + 守护进程 + Claude/Codex 深度集成"**，818★、2.5k commits，迭代很快。我们 §0 中"四元组目前无人同时占住"的说法需要收窄：差异只剩 **原生 .NET（非 WebView）+ WT 快捷键一致 + 更轻的安装链路**。
2. 竞品的共识已经是"**重启恢复 = 恢复布局 + 重新执行 resume 命令**"，"**状态 = working / blocked / idle 三态**"。这两项我们都还没有，应从"可借鉴"提升为"必须有"（见 [remediation-plan.md](remediation-plan.md) §1.1）。

新增可借鉴项（补入 §6）：

| # | 功能 | 来源 | 说明 | 优先级 |
|---|---|---|---|---|
| 16 | 网格总览 / 注意力收件箱 | hive / DPlex | 列出所有项目中处于 blocked 状态的会话，点击跳转 | 🥈 |
| 17 | Agent resume 模板 | herdr / DPlex / ccmanager | ToolProfile 增加 `ResumeArguments`（如 `claude --continue`），Host 重启后一键恢复 | 🥇 |
| 18 | Claude/Codex hook 接入 | CLI-Manager / ccmanager | 读取 agent hook 事件，作为 OSC 之外的第二个状态来源，比解析屏幕更可靠 | 🥈 |

---

## 3. 次级竞品（AI 编排台）

| 项目 | 技术栈 | 平台 | 核心能力 | 软肋 |
|---|---|---|---|---|
| [Roost](https://github.com/PeterKnego/roost) | Rust | 浏览器 | 持久终端 + live diffs + 单二进制 | 浏览器形态 |
| [Warren](https://pkg.go.dev/github.com/abcdlsj/warren) | Go | 浏览器/PWA/CLI | headless-first workbench + 内嵌编辑器 | 浏览器形态 |
| [Tessera](https://github.com/NRVH/tessera) | Electron | 桌面 | Claude Code + Codex 并排 + Docker sandbox + DB | Electron 重 |
| [Stoa](https://github.com/bainianlaoyao/Stoa) | Electron | 桌面 | 中文，多项目/多 Agent/多 CLI 会话 | Electron 重 |
| [TermDeck](https://github.com/danialfarid/termdeck) | Node | 浏览器 | 持久终端 + 自动恢复 Claude/Codex 会话 | 浏览器形态 |
| [Cleat](https://pypi.org/project/cleat/) | Python | 无头 | OSC 133 解析 + 结构化结果给 agent | 无 GUI |
| [Agent Deck](https://pkg.go.dev/github.com/asheshgoplani/agent-deck) | Go | TUI | 按项目分组 + agent 状态 | TUI |
| [Mullion](https://github.com/s3ntin3l8/mullion-session-manager) | 浏览器 | 浏览器 | tiled + 持久（dtach）+ 瘦客户端 | 浏览器形态 |
| **Conductor** | 闭源 | macOS | worktree 隔离 + diff review + merge | **macOS 专有** |
| [Crystal / Nimbalyst](https://github.com/ParadevAI/Paradev/pull/5683) | 开源 | 跨平台 | worktree 隔离 + diff review + Git ops | 偏 Mac |
| [Superset](https://github.com/superset-sh/superset/pull/5683) | 开源 | 跨平台 | 100+ agent 并行 + worktree + 浏览器 + 自动化 | 功能过重 |

**共同软肋**：**没有一个以 Windows 为一等公民。**

---

## 4. 传统终端（参照系）

| 终端 | 分屏 | 每格标题 | 项目分组 | 持久化 | 备注 |
|---|:---:|:---:|:---:|:---:|---|
| **Windows Terminal** | ✅ | ❌ | ❌ | ❌ | **我们的对标基线** |
| Warp | ✅ | ❌ | ❌ | ❌ | 三平台 + 内置 agent |
| Tabby | ✅ | ❌ | ⚠️ profile | ❌ | Electron + 插件 |
| Ghostty | ✅ | ❌ | ❌ | ❌ | Zig，GPU |
| WezTerm | ✅ | ⚠️ | ❌ | ⚠️ mux server | Rust，Lua 配置 |
| Kitty | ✅ | ⚠️ | ❌ | ⚠️ remote control | 有 8 种平铺布局 |
| Alacritty | ❌ | ❌ | ❌ | ❌ | 极简 GPU |
| **tmux** | ✅ | ✅ | ✅ session | ✅ | **功能最全，但 TUI** |
| Terminator | ✅ | ✅ | ⚠️ layout | ❌ | Python/GTK，老项目 |
| Extraterm | ✅ | ⚠️ | ⚠️ workspace | ❌ | Electron |

---

## 5. 功能矩阵

> ✅ 有 ｜ ❌ 无 ｜ ⚠️ 部分/需插件 ｜ ❓ 未验证

| 功能 | 我们 | shelldeck | Termul | Terry | Zellij | Wave | WT | tmux |
|---|:---:|:---:|:---:|:---:|:---:|:---:|:---:|:---:|
| 项目分组树 | ✅ | ✅ | ✅ | ✅ | ✅ | ⚠️ | ❌ | ✅ |
| 分屏 | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| **每格独立标题** | ✅ | ❓ | ❓ | ✅ | ✅ | ⚠️ | ❌ | ✅ |
| **OSC 自动标题** | ❌ | ❓ | ❓ | ✅ | ✅ | ⚠️ | ❌ | ✅ |
| 标题持久化 | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ❌ | ✅ |
| 会话持久（UI 关了还在） | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ❌ | ✅ |
| **WT 快捷键对齐** | ✅ | ❌ | ❌ | ❌ | ❌ | ❌ | — | ❌ |
| 原生桌面（非 Electron/浏览器） | ✅ | ❌ | ⚠️ | ❌ | ✅ TUI | ❌ | ✅ | ✅ |
| **Windows 一等公民** | ✅ | ✅ | ⚠️ | ⚠️ | ⚠️ | ⚠️ | ✅ | ⚠️ |
| 广播输入 | ❌ | ❓ | ❓ | ✅ | ⚠️ | ❌ | ❌ | ✅ |
| 自动平铺布局 | ❌ | ❓ | ❓ | ✅ | ✅ | ⚠️ | ❌ | ⚠️ |
| 会话快照 | ❌ | ❓ | ✅ | ✅ | ⚠️ | ✅ | ❌ | ✅ |
| Git worktree | ❌ | ❓ | ✅ | ❌ | ❌ | ❌ | ❌ | ❌ |
| Diff review | ❌ | ❓ | ❓ | ❌ | ❌ | ❌ | ❌ | ❌ |
| 内置编辑器 | ❌ | ❓ | ✅ | ❌ | ❌ | ✅ | ❌ | ❌ |
| SSH | ❌ | ❓ | ✅ | ⚠️ | ❌ | ✅ | ❌ | ⚠️ |
| 手机/远程访问 | ❌ | ❓ | ✅ | ❌ | ❌ | ✅ | ❌ | ⚠️ |
| CLI 控制 | ❌ | ❓ | ❓ | ✅ | ✅ | ✅ | ❌ | ✅ |
| 通知/注意力 | ❌ | ❓ | ❓ | ❌ | ✅ | ✅ | ❌ | ✅ |
| 5 套配色 | ✅ | ❓ | ❓ | ⚠️ | ✅ | ✅ | ⚠️ | ⚠️ |
| 环境分层覆盖 | ✅ | ❓ | ❓ | ✅ | ❌ | ❌ | ❌ | ❌ |

**读法**：我们的 ❌ 集中在「协作类」（广播、快照、worktree、diff、远程），✅ 集中在「架构类」（原生、Windows、快捷键、环境分层）。

---

## 6. 可借鉴清单（按 ROI 排序）

> **ROI = 用户价值 ÷ 实现成本**

### 🥇 第一优先（高价值 / 低成本）

| # | 功能 | 来源 | 实现思路 | 成本 |
|---|---|---|---|---|
| 1 | **OSC 自动标题** | Zellij / Terry / Cleat | ⚠️ 成本修正：实测 `Iciclecreek.Avalonia.Terminal 4.2.1` 的 **`TerminalControl` 没有 `TitleChanged` 事件**（只有 `TerminalView` 有）。必须照 `OscDirectoryTracker` 的写法在 **Host 侧**解析 `OSC 0/2`，顺带把 `OSC 133/633` 命令边界一起做（→ 状态点）。成本 ~30 行 → **1.5–2 天**。详见深度版 §7.1 P0-2 | **~30 行** |
| 2 | **标题状态色点** | Conductor | `ToolProfile.Color` 字段已存在但未使用（[Models.cs:19](../src/TermFold.Data/Models.cs#L19)），给每个窗格标题加 4px 色点 | ~10 行 |
| 3 | ~~补 `Alt+Shift+方向键` 调整窗格大小~~ | Windows Terminal | ✅ **已实现**（`OnKeyDown` → `AdjustActiveSplit`，[MainWindow.axaml.cs:519](../src/TermFold.Desktop/MainWindow.axaml.cs#L519)），本条作废 | — |
| 4 | **标签恢复（重开最近关闭）** | Terry | 在 `SessionHost` 里保留最近 N 个已退出会话的 `LaunchSpec`，`Ctrl+Shift+T` 长按/`Ctrl+Shift+Z` 恢复 | ~40 行 |

### 🥈 第二优先（中价值 / 中成本）

| # | 功能 | 来源 | 说明 |
|---|---|---|---|
| 5 | **广播输入** | Terry / tmux | 一组窗格同时接收输入，适合"多项目同时跑同一条命令" |
| 6 | **会话快照** | Termul / Wave | 保存/恢复整个工作区（哪些项目、哪些窗格、各自 cwd） |
| 7 | **自动平铺布局** | Terry / kitty | `grid / tall / fat / stack` 等预设，一键重排 |
| 8 | **OSC 7 工作目录跟踪** | Terry | 窗格标题旁显示当前 cwd，Git 状态自动跟随 |
| 9 | **CLI 控制** | Terry / Wave | `gwb new-tab --cwd X`、`gwb send-text "..."`、`gwb session save/load` |
| 10 | **通知/注意力** | Zellij / Wave | Claude Code 需要审批时闪烁托盘 + 标题高亮 |

### 🥉 第三优先（低价值 / 高成本，暂不做）

| # | 功能 | 来源 | 判断 |
|---|---|---|---|
| 11 | Git worktree 隔离 | Termul / Conductor / Superset | 与"轻量工作台"定位冲突，且需要大量 Git 逻辑 |
| 12 | Diff review | Roost / Conductor | 需要写 diff 渲染器，成本极高 |
| 13 | 内置编辑器 | Termul / Wave | 与"终端工作台"定位冲突 |
| 14 | SSH / 远程 | Termul / Warren | 需要服务端 |
| 15 | 手机访问 | Termul / Roost | 需要服务端 |

---

## 7. 差距分析 → 路线图

### 我们的优势（守住）

1. **原生 .NET/Avalonia** — 竞品全是 Electron / Tauri / 浏览器 / TUI
2. **Windows ConPTY 一等公民** — 竞品基本 macOS 优先
3. **WT 快捷键 1:1** — 零学习成本迁移
4. **自研双进程隔离协议** — 不依赖 tmux/dtach

### 我们的短板（补）

```
v0.x  ── OSC 自动标题 + 状态色点 + Alt+Shift 调整大小
        （把"能改标题"升级成"自动告诉你哪个 agent 在等你"）

v0.y  ── 标签恢复 + 广播输入 + 会话快照
        （把"多窗格"升级成"多窗格协同"）

v0.z  ── OSC 7 目录跟踪 + CLI 控制 + 通知
        （把"工作台"升级成"可编程工作台"）
```

### 不做（明确边界）

worktree 隔离、diff review、内置编辑器、SSH、手机访问 —— **这些是"编排台"的活，不是"工作台"的活。**

---

## 8. 信息来源

| 类型 | 链接 |
|---|---|
| shelldeck | [pypi](https://pypi.org/project/shelldeck/) · [GitHub](https://github.com/codejunction/shelldeck) |
| Termul / Troupe | [GitHub](https://github.com/gnoviawan/termul) |
| Terry | [GitHub](https://github.com/bindoffice/terry) |
| Zellij 多 agent 教程 | [zellij.dev](https://zellij.dev/tutorials/zellij-with-coding-agents/) |
| Zellij 标题实践 | [benswift.me](https://benswift.me/blog/2026/07/10/knowing-which-claude-is-stuck/) |
| Wave Terminal | [GitHub](https://github.com/wavetermdev/waveterm) · [竞品分析](https://github.com/amanthanvi/noctty/blob/main/plans/wayfinder/competitive-analysis/research/wave-terminal.md) |
| Conductor / Crystal / Superset 对比 | [PR #5683](https://github.com/ParadevAI/Paradev/pull/5683) |
| Claude Code 桌面版（官方） | [claude.com](https://claude.com/blog/claude-code-desktop-redesign) |

---

## 9. 性能实测

> 测量环境：Windows 12 核 / NVIDIA GPU / .NET 10.0.402
> 测量方式：`Start-Process` 冷启动 → 轮询 `MainWindowHandle` → 静置 14s → 采样 6–8s
> 测量日期：2026-12-10

### 9.1 本机实测（1 个终端，空闲）

| 指标 | Release（无 R2R） | **Release + R2R + PGO** | 提升 |
|---|---:|---:|---:|
| 冷启动到窗口 | 3597 ms | **1814–1920 ms** | **-48%** |
| UI WorkingSet | 262.6 MB | 264.4 MB | 持平 |
| UI Private | 187.6 MB | 188 MB | 持平 |
| Host WorkingSet | 42.9 MB | 41–44 MB | 持平 |
| Host Private | 14.0 MB | 14 MB | 持平 |
| 空闲 CPU | 0.62% | **0.48–0.50%** | -20% |
| 线程 | 60 (UI) + 16 (Host) | 同 | — |
| 句柄 | 846 (UI) + 325 (Host) | 同 | — |

**完整进程树（R2R）**：5 个进程 / 合计 WorkingSet **≈ 412 MB** / 合计 Private **≈ 239 MB**

```
TermFold (UI)          264.4 MB WS   188 MB Private   60 线程   846 句柄
└─ TermFold.SessionHost  41.4 MB WS    14 MB Private   16 线程   325 句柄
   └─ pwsh               86.7 MB WS  29.5 MB Private
   └─ conhost × 2        19.6 MB WS
```

### 9.2 内存去向（UI 进程 264 MB 拆解）

| 项 | 大小 | 说明 |
|---|---:|---|
| **GPU 专用内存** | **56.4 MB** | D3D/ANGLE 纹理、渲染目标 |
| GC 堆 + 原生分配 | ~135 MB | 托管堆、JIT 代码页、Avalonia 视觉树 |
| 系统 DLL（SHELL32 / windows.storage / d2d1 等） | ~30 MB | 平台依赖 |
| `System.Private.CoreLib` + `coreclr` | 19.8 MB | .NET 运行时 |
| `libSkiaSharp` | 11.1 MB | 2D 渲染 |
| `AtomUI.Desktop.Controls` | 9.9 MB | 控件 + 主题 |
| `av_libGLESv2`（ANGLE） | 5.2 MB | GLES→D3D 转译 |

> 注：`nvwgf2umx.dll` (65.1 MB) 与 `nvgpucomp64.dll` (31.9 MB) 是 **NVIDIA 驱动的映射大小**，不是常驻内存，Windows Terminal 也加载同样的 DLL，不构成差异。

### 9.3 对比 Windows Terminal（本机实测）

| 指标 | **TermFold** | Windows Terminal | 差距 |
|---|---:|---:|---:|
| 冷启动 | 1814 ms | **1157 ms** | **1.57× 慢** |
| 合计 WorkingSet | 412 MB | **213 MB** | **1.93× 重** |
| 合计 Private | 239 MB | **108 MB** | **2.21× 重** |
| 空闲 CPU | 0.5% | **0%** | 略差 |
| 进程数 | 5 | **3** | 多 2 个 |
| 线程（主进程） | 60 | **36** | 多 24 |
| 句柄（主进程） | 846 | **767** | 多 79 |

**WT 进程树**：`WindowsTerminal 90.3 MB` + `OpenConsole 13 MB` + `pwsh 109.6 MB`

### 9.4 结论（诚实版）

> ⚠️ **"轻量"这个卖点目前不成立。** 我们是 Windows Terminal 的 **2 倍内存、1.6 倍启动**。

**但差距有明确来源，且可优化：**

| 成本项 | 是否可消除 | 说明 |
|---|---|---|
| .NET 运行时 + GC | ❌ 固有 | 换来了跨平台、类型安全、源码级 AtomUI |
| GPU 纹理 56 MB | ✅ 可 | 软件渲染回退 |
| JIT 代码页 | ✅ 可 | R2R 已砍一半启动 |
| 第二进程（Host） | ⚠️ 取舍 | 这是"UI 关了进程还在"的代价 |
| AtomUI 主题 | ✅ 可 | 裁剪未使用的控件 |

**对比 Electron 系**（Tessera / Stoa / Conductor / Wave）**应该仍有优势**——它们要多背一个 Chromium（~150–250 MB 基线）。**但没有实测，不能写进 README。**

### 9.5 优化路线

| 优先级 | 措施 | 预期收益 | 成本 | 状态 |
|---|---|---|---:|---|
| **P0** | `PublishReadyToRun=true` + `TieredPGO=true` 进 `publish.ps1` | 启动 **-48%** | 1 行 | ✅ 已验证 |
| P1 | Avalonia 软件渲染回退（低端机 / 远程桌面） | 内存 **-56 MB** | 小 | 待做 |
| P1 | AtomUI 裁剪（只引用实际用到的控件） | 内存 -10~30 MB | 中 | 待做 |
| P2 | `DOTNET_GCConserveMemory=5` | 内存 -10~20% | 1 行 | 待做 |
| P2 | 延迟启动 Host（首个终端才 spawn） | 启动 -200 ms | 小 | 待做 |
| P3 | Native AOT | 启动 -70% / 内存 -40% | 大（AtomUI 可能不兼容） | ✅ 已于 0.2.4 默认发布 |

### 9.6 复现脚本

```powershell
# 冷启动 + 内存 + CPU 采样
$exe = 'artifacts\perf-r2r\TermFold.exe'
$env:TERMFOLD_DATA = "$PWD\artifacts\perf-run"
$sw = [Diagnostics.Stopwatch]::StartNew()
$app = Start-Process $exe -PassThru
while ($app.MainWindowHandle -eq 0 -and $sw.Elapsed.TotalSeconds -lt 90) {
  Start-Sleep -Milliseconds 30; $app.Refresh()
}
"冷启动: $([math]::Round($sw.Elapsed.TotalMilliseconds)) ms"
Start-Sleep -Seconds 14
$app.Refresh()
"UI  WS: $([math]::Round($app.WorkingSet64/1MB,1)) MB"
"UI  Private: $([math]::Round($app.PrivateMemorySize64/1MB,1)) MB"
$c1 = $app.TotalProcessorTime; Start-Sleep -Seconds 6; $app.Refresh()
"UI  CPU: $([math]::Round((($app.TotalProcessorTime-$c1).TotalMilliseconds/6000)*100/[Environment]::ProcessorCount,2))%"
Stop-Process -Id $app.Id -Force
Get-Process TermFold.SessionHost -EA SilentlyContinue | Stop-Process -Force
```

### 9.7 待补测（需要安装竞品）

- **2026-12-14 同机复测（`0.2.7` Release JIT 构建，Windows 本机）**：`TermFold.exe` 首窗口 1339 ms、Desktop WS 290.5 MB + SessionHost WS 45.9 MB（合计 336.4 MB，不含 NativeAOT）；同机运行中 `WindowsTerminal.exe` 单进程 WS 101.5 MB。

| 竞品 | 技术栈 | 预期量级 | 状态 |
|---|---|---|---|
| shelldeck | Python + 浏览器 | 需实测（Python 基线 ~30 MB + 浏览器） | ⬜ |
| Termul / Troupe | Tauri + React | 需实测（WebView2 ~80 MB 基线） | ⬜ |
| Wave Terminal | Electron + Go | 需实测（Chromium ~150–250 MB 基线） | ⬜ |
| Zellij | Rust TUI | 需实测（预期 < 20 MB） | ⬜ |
| tmux | C TUI | 需实测（预期 < 10 MB） | ⬜ |

> **测法**：装好后用 §9.6 的脚本，把 `$exe` 换成目标程序，`MainWindowHandle` 换成对应进程即可。

---

## 10. 更新日志

| 日期 | 变更 |
|---|---|
| 2026-12-10 | 初版。收录 5 个核心竞品 + 11 个次级竞品 + 10 个传统终端；建立功能矩阵与可借鉴清单 |
| 2026-12-10 | 新增 §9 性能实测：本机 Release/R2R 数据、Windows Terminal 对比、内存拆解、优化路线 |
| 2026-12-10 | 核验修订：新增 §2.6（CLI-Manager、herdr、DPlex、hive、ccmanager、workmux、Terminay、termgrid）及"优势提炼"、§6 #16–18；更正 Terry 技术栈与软肋、shelldeck 体量、"WT 快捷键 1:1"、§6 #3（已实现）；标注 Termul 与 §3 中的若干链接待核实 |
| 2026-12-10 | **页面级复核 + 深度版**：新增 [competitive-deep-dive.md](competitive-deep-dive.md)。更正 §2.5 Wave（不是停更，是维护模式）、§2.6 herdr（55,076 复核为真）、§6 #1 OSC 标题成本（`TerminalControl` 无 `TitleChanged`，须在 Host 侧解析，30 行 → 1.5–2 天）；新增 wmux / Connexio / gridbash / caprock / agentty 五个 Windows 对手 |
