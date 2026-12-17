# 竞品功能矩阵与操作逻辑对比（2026-12-18）

> **口径**：TermFold 一列**按源码核对**（`HEAD` = v0.2.60，文件位置见 §5），不按 README 填；竞品一列按 2026-12-18 当天读取的官方 README / 文档 / Releases 页面填写，读不到的标 ❓，自相矛盾的在脚注说明。
> **与旧文关系**：[competitive-analysis.md](competitive-analysis.md)（12-10）的"可借鉴清单"里 OSC 标题、状态三态、注意力收件箱、CLI、广播、平铺、resume、重开关闭的终端，**我们已全部实现**；本文不再重复，只看现在的差距。
> 图例：✅ 有 ｜ ⚠️ 部分 ｜ ❌ 无 ｜ ❓ 未能核实
> **更新（同日）**：§4 的 17 项建议已在工作区实现，见 §7。下面的矩阵保留撰写时（v0.2.60）的核对结果，只更正了两处当时填错的格子（设置导出、粘贴图片）。

---

## 0. 结论（先看这 6 条）

1. **最大的新威胁是微软自己。** Microsoft 的 *Intelligent Terminal*（Windows Terminal 的实验分支，v0.3.33，2026-12-02）已经有：agent 侧栏 + 实时状态、**OSC 7501** 状态协议、"Resume arguments 自动追加 session ID"、窗口/侧栏状态恢复。它站在我们"对齐 Windows Terminal"这条路的正中间。我们的差异只剩：**关掉界面后进程还活着**（它没有）、项目分组、CLI 控制面、中文与国内更新镜像。
2. **OSC 7501 正在成为 agent 状态的事实标准**：herdr 与微软同时采用。我们只解析 OSC 0/2/7/9/99/133/633/1337，**不认 7501**。这是成本最低、最该马上补的一项。
3. **我们的注意力链路"有信号、断在最后一步"**：检测 ✅ → 侧栏收件箱 ✅ → 系统通知**只有 Windows 托盘气泡**，**点了也不跳转到那个窗格**，macOS/Linux 没有任何系统通知，也**没有"跳到下一个未读"的快捷键**。cmux / wmux / CLI-Manager 这一步都是闭环的。
4. **resume 能用但不好用**：默认工具**不带**恢复参数（源码里有测试专门保证 `default tools never opt into agent resume`），要用户自己填；Claude 的 hook 只装了 `Notification`/`Stop` 两个事件，**不记录 Claude 会话 ID**，所以只能 `--continue`（同目录开两个 Claude 时会续错会话）。CLI-Manager、wmux、cmux、微软都是**按会话 ID 精确续接**。
5. **CLI 控制面缺"读"**：`termfold` 有 list/new/send/stop/restart/wait/events/state/explain，但**没有读取窗格输出**的命令。herdr 的 `pane read`、cmux 的 `notify` 是 agent 互相协作的基础。Host 已有回放缓冲，做 `read` 很便宜。
6. **worktree 要重新评估**：12-10 时把它列为"不做"。现在 Claude Code 桌面版、wmux、CLI-Manager、herdr（API）、Warp 都有。建议做**最小版**（新建终端时可选"在新 worktree 中"+ 关闭时干净检查），不做 diff review。

---

## 1. 对比对象

| 产品 | 形态 / 技术栈 | 平台 | 体量与版本（12-18 读取） | 为什么选它 |
|---|---|---|---|---|
| **TermFold** | .NET 10 + Avalonia + AtomUI，Native AOT，独立 SessionHost | Win / Linux / macOS | v0.2.60 | 本体 |
| **CLI-Manager** | Tauri 2 + React 19 + xterm.js，独立 daemon，AGPL | Win、macOS 完整；Linux 实验 | ★819，V1.5.4（12-04） | 国内、Windows 优先、功能最密，直接对手 |
| **wmux**（openwong2kim） | Electron + React + xterm.js，ConPTY，独立 daemon，MIT | Win 10+、macOS（Apple Silicon） | ★479，v4.20.0，安装包 ~183 MB | Windows 优先的 agent 工作台 |
| **herdr** | Rust TUI（+ 新的 GUI app，基于 herdr-core 服务） | TUI：mac/Linux，Win beta；App：三平台 + iOS/Android | ★55.8k，0.9.5（10-14） | agent 状态检测与 API 的标杆 |
| **cmux** | Swift + libghostty（"NEXT" 版为 Swift + Rust 核心） | **仅 macOS** | ★29.2k | 注意力 UX 的标杆 |
| **Claude Code 桌面版** | 官方闭源 | 三平台（Linux beta） | 4-14 改版 | 用户的"默认选项" |
| **Intelligent Terminal** | 微软官方，Windows Terminal 实验分支 | Windows | v0.3.33（12-02） | 正面挡在我们的定位上 |
| **Wave Terminal** | Electron + Go，Apache-2.0 | 三平台 | ★22.8k，stable v0.14.5（04-16） | 维护模式，参照 |

> Windows Terminal 本体：1.25 stable，1.26 Preview 官方博客未找到发布文章，相关报道称其方向是"设置页、工作区、通知"，**未核实**，所以下表不单列。

---

## 2. 功能矩阵

### 2.1 会话与持久化

| 功能 | TermFold | CLI-Manager | wmux | herdr | cmux | Claude 桌面 | Intelligent Terminal |
|---|:-:|:-:|:-:|:-:|:-:|:-:|:-:|
| 关掉界面，进程继续跑 | ✅ Host | ✅ daemon | ✅ daemon | ✅ server | ⚠️¹ | ✅ 仅云端会话 | ❌ |
| "只退界面 / 全部退出"两种退出 | ✅ | ✅ | ✅ 托盘 | ✅ detach | ⚠️¹ | — | ❌ |
| 重开后回放输出 | ✅ 有上限 | ✅ 有序回放 | ✅ 最多 999K 行 | ✅ | ✅ 尽力而为 | — | ❓ |
| **重启电脑后恢复滚动内容** | ❌ 只恢复布局与启动参数 | ⚠️ 普通 shell 贴回历史画面 | ✅ | ⚠️ 回到同目录的 shell | ✅ 尽力而为 | — | ❓ |
| 重启后恢复 agent 对话 | ⚠️ 需手填 ResumeArguments，`--resume` | ✅ 按会话 ID | ✅ 按会话 ID | ⚠️² | ✅ 按原生会话 ID | ✅ | ✅ 自动追加会话 ID |
| 重开最近关闭的终端 | ✅ | ❓ | ❓ | ❓ | ✅ 重开上次会话 | — | ❓ |
| UI 崩溃自愈 | ⚠️ Host 存活，UI 需手动重开 | ✅ WebView2 崩溃自动重载 | ❓ | ✅ | ❓ | — | ❓ |

¹ cmux 经典版：退出不保留进程，可选 `local-tmux`；NEXT 版文档称退出/更新时进程保留。两份文档互相矛盾。
² herdr TUI 文档说装了集成后 agent 会续接，App 的 FAQ 又说"不会恢复进行中的工作"，互相矛盾。

### 2.2 agent 状态与注意力（我们最该补的一组）

| 功能 | TermFold | CLI-Manager | wmux | herdr | cmux | Claude 桌面 | Intelligent Terminal |
|---|:-:|:-:|:-:|:-:|:-:|:-:|:-:|
| 状态集合 | working / blocked / idle + exited，未读区分 blocked / done | 运行中 / 待审批 / 已完成 / 异常 | Needs you / Ready to review / Running / Idle | idle / working / blocked / **done（看过才消失）** | 通知环，无明确状态机 | 状态筛选 | 实时状态，waiting/error 保持到清除 |
| 状态来源：OSC 133/633 | ✅ | ✅ | ❓ | — | — | — | ✅ |
| 状态来源：OSC 9/99/777/1337 | ✅ 9/99/1337，**无 777** | ❓ | ❓ | — | ✅ 9/99/777 | — | ❓ |
| **状态来源：OSC 7501** | ❌ | ❌ | ❓ | ✅ | ❌ | — | ✅ |
| 状态来源：agent hook | ⚠️ 仅 Claude：Notification→blocked，Stop→idle | ✅ Claude / Codex / agy，含会话绑定 | ✅ 10+ 种 agent | ✅ 23 种 agent | ✅ Claude / Codex / OpenCode | 原生 | ✅ ACP |
| 状态来源：读屏 | ❌ | ❌ | ⚠️ 仅 agy | ✅ 按 TOML 清单打分 | ❌ | — | ❓ |
| 状态排查 | ✅ `termfold explain` | ❌ | `wmux doctor` | ✅ `agent explain` | ❌ | — | ❓ |
| 跨项目注意力列表 | ✅ 侧栏收件箱 + 面板 `!` | ✅ 信息栏"待确认"可点 | ✅ Fleet `Ctrl+Shift+A`，按需要你/待审/运行分区 | ✅ Goto 选择器按状态过滤 | ✅ 通知面板 `⌘I` | ✅ 侧栏 | ✅ 侧栏 |
| **跳到下一个未读** | ❌ | ❓ | ❓ | ⚠️ 选择器 | ✅ `⌘⇧U` | `Ctrl+Tab` | ❓ |
| 状态汇总到上级（窗格→标签→项目） | ⚠️ 项目有 Git 角标，无状态汇总 | ❓ | ✅ | ✅ | ✅ 侧栏未读数 / Dock 角标 | ✅ | ❓ |
| 显示 agent 的提问 / 最后一条通知 | ❌ | ❓ | ✅ 显示提问原文 | ⚠️ 终端标题 | ✅ 侧栏显示最新通知文本 | ✅ | ❓ |
| **系统通知** | ⚠️ **仅 Windows 托盘气泡** | ✅ Toast + 任务栏闪烁 + 钉钉/飞书/Bark | ✅ | ✅ 可选 herdr / 终端 / 系统 | ✅ 横幅 | ✅ | ❓ |
| **点通知跳到对应窗格** | ❌ | ✅ | ❓ | ❓ | ✅ | ✅ | ❓ |
| 任务栏闪烁 / Dock 角标 | ❌ | ✅ | ❓ | ❓ | ✅ | ❓ | ❓ |
| 提示音 | ❌ | ❓ | ❓ | ✅ done / request | ❓ | ❓ | ❓ |
| 用量上限检测 / 费用统计 | ❌ | ✅ token + 费用 + 看板 | ✅ 显示重置时间，可到点自动继续 | ❌ | ❌ | ✅ | ❓ |

### 2.3 布局与工作区

| 功能 | TermFold | CLI-Manager | wmux | herdr | cmux | Claude 桌面 |
|---|:-:|:-:|:-:|:-:|:-:|:-:|
| 项目分组树 | ✅ | ✅ 多层分组 | ✅ 工作区 | ✅ Space | ✅ 竖向标签 | ✅ 按项目分组 |
| 递归分屏 + 拖动比例 | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ 面板 |
| 每格标题 + 动态标题 | ✅ | ✅ | ✅ | ✅ | ✅ | — |
| 平铺预设 | ✅ grid / tall / fat | ❌ | ❌ | ❓ | ❌ | — |
| 布局模板 | ⚠️ 只存"预设名 + 窗格数" | ✅ Workspan | ✅ `wmux.json` 声明式 | ✅ 完整 JSON 树导出/应用 | ❓ | — |
| 窗格放大 | ✅ | ✅ 全屏 | ❓ | ✅ | ❓ | — |
| 拖动标签换位 / 拖成分屏 | ❌ | ✅ | ❓ | ✅ 鼠标优先 | ❓ | ✅ |
| 浮动窗格 / 弹出成独立窗口 | ❌ | ❌ | ✅ 浮动 | ✅ 浮动 | ✅ 浮动列 | ✅ 弹出 |
| 广播输入 | ✅ | ❌ | ❌ | ❌ | ❌ | — |
| 布局锁定 | ❌ | ✅ | ❓ | ❓ | ❓ | — |
| 全局热键（Quake 式） | ✅ Windows | ❓ | ✅ | ❌ | ❓ | — |

### 2.4 可编程性（CLI / API）

| 能力 | TermFold `termfold` | herdr | cmux | wmux |
|---|:-:|:-:|:-:|:-:|
| 列出 / 新建 / 发送 / 停止 / 重启 | ✅ | ✅ | ✅ | ✅ |
| 等待状态 | ✅ `wait --state` | ✅ `agent wait --until done` | ❓ | ✅ 空闲时才发送定时提示 |
| 事件订阅 | ✅ `events` | ✅ `events.subscribe` | ✅ | ✅ |
| agent 自报状态 | ✅ `state` | ✅ `pane.report_agent` / OSC 7501 | ✅ `notify` / `attention request` | ✅ hooks |
| **读取窗格输出** | ❌ | ✅ `pane read --lines 50` | ✅ | ✅ MCP |
| **从 CLI 分屏 / 改布局** | ❌ `new` 只开新会话 | ✅ `pane split` / `layout.apply` | ✅ | ✅ |
| **从 CLI 发通知** | ❌ | ✅ `notification show` | ✅ `notify` | ✅ |
| MCP 服务 | ❌ | ❌ | ✅ 808 个工具 | ✅ 81 个工具 |
| hook 一键安装 | ⚠️ pwsh / bash / claude | ✅ 23 种 | ✅ claude / codex / opencode | ✅ `setup-hooks` |

### 2.5 Git / worktree / 审阅

| 功能 | TermFold | CLI-Manager | wmux | herdr | cmux | Claude 桌面 |
|---|:-:|:-:|:-:|:-:|:-:|:-:|
| 分支 / 脏文件 / 领先落后 | ✅ 状态栏 + 项目角标 | ✅ | ✅ | ⚠️ | ✅ 侧栏 + PR 状态 | ✅ |
| worktree | ❌ | ✅ 完整向导（建→提交→合并→清理） | ✅ 一个提示拆成最多 8 个 worktree | ✅ API | ❌ | ✅ 开关 + `.worktreeinclude` |
| diff 审阅 | ❌ | ✅ 按行回滚 | ✅ 按块挑选再合入 | ❌ | ⚠️ 浏览器 diff | ✅ 行内评论 |
| PR / CI | ❌ | ❌ | ✅ | ❌ | ✅ PR 状态 | ✅ 自动修复、就绪即合并 |

### 2.6 终端基础与周边

| 功能 | TermFold | CLI-Manager | wmux | cmux |
|---|:-:|:-:|:-:|:-:|
| 终端内查找 | ✅ 查找栏 | ✅ | ✅ | ✅ |
| 拖文件进终端（插入路径） | ✅ | ✅ | ❓ | ✅ 远程走 scp |
| **粘贴图片** | ✅ 存为临时 PNG 并粘贴路径（撰写时漏看，`TrySaveClipboardImageAsync`） | ✅ 最大 20 MiB | ❓ | ✅ |
| OSC 52 剪贴板 | ❓ 自研代码里没有，要看终端控件库 | ✅ | ❓ | ✅ ghostty |
| 资源管理器右键"在此打开" | ✅ | ✅ | ❓ | — |
| WSL / SSH 配置文件自动发现 | ✅ 读 `~/.ssh/config`、注册表 | ✅ 完整 SSH 管理 | ❓ | ✅ `cmux ssh` |
| 代理注入 | ✅ ProxyGuard | ✅ 项目 > agent > 全局三层 | ❓ | — |
| 设置导出 / 同步 | ⚠️ 设置 → 导入导出 JSON 快照（撰写时漏看，`TermFoldSnapshot`）；无云同步 | ✅ WebDAV 快照 | ❓ | ✅ JSON 配置 |
| 手机 / 远程 | ❌ | ✅ Web + 配对 | ✅ iOS 应用 | ✅ iOS 应用 |
| 内置浏览器 / 编辑器 | ❌ | ✅ Monaco 编辑器 | ✅ 浏览器 | ✅ 浏览器 |
| 界面语言 | 简 / 繁 / 英 | 中 / 英 | 23 种 | 英 |
| 自更新 | ✅ zip 自替换 + Gitee 镜像 + 签名清单 | ✅ 资产带签名 | ✅ | ✅ Sparkle |
| 非 Electron / WebView | ✅ Native AOT | ❌ WebView2 | ❌ Electron 183 MB | ✅ 原生 |

---

## 3. 操作逻辑对比（同一件事，各家怎么走）

### 3.1 "后台有个 agent 在等我"

| 步骤 | TermFold（源码实际行为） | cmux | wmux | CLI-Manager |
|---|---|---|---|---|
| ① 发现 | OSC / Claude hook → `blocked` | OSC / hook / `cmux notify` | hook | hook |
| ② 窗格内提示 | 标题状态点 + 未读标记 | 窗格**蓝色光环** | 窗格头 | 标签状态点 |
| ③ 窗口外提示 | 窗口不在前台时**仅 Windows**弹托盘气泡 | 系统横幅 + Dock 角标 | 系统通知 + 手机推送 | Toast + 任务栏闪烁 + IM 推送 |
| ④ 跳过去 | 打开侧栏收件箱，或 `Ctrl+Shift+P` 输入 `!`；**点气泡不跳** | `⌘⇧U` 直达最新未读 / 点横幅 | Fleet 列表点一下 | 点通知 / 点信息栏"待确认" |
| ⑤ 清除 | 选中后清除 | 可配置：点击 / 打字 / 看一眼 / 从不 | ❓ | ❓ |

**差距**：①② 已对齐；③④ 少一个"一键直达"：气泡没有点击跳转，没有快捷键，macOS/Linux 收不到通知。

### 3.2 重启电脑之后

| | TermFold | wmux | cmux | Intelligent Terminal |
|---|---|---|---|---|
| 布局 | ✅ 恢复 | ✅ | ✅ | ✅ 含窗口位置 |
| 滚动内容 | ❌ 空白 | ✅ | ✅ 尽力而为 | ❓ |
| agent | 每个窗格要手动 `restart --resume`，而且要先手填 ResumeArguments | 恢复的窗格上有 **Resume** 按钮，按会话 ID 续接 | 默认自动续接（`autoResumeAgentSessions`） | 按 profile 自动续接 |

**差距**：同样是"恢复"，竞品的用户什么都不用配；我们要先进设置填参数，再一个个窗格操作。

### 3.3 并行跑几个 agent 干同一件事

- **wmux**：输入一个提示 → 拆成最多 8 条任务 → 每条一个 worktree + 一个 agent 窗格 → 在 Fleet 的"待审阅"里并排看 → 按块挑选改动，一次性合入 → 干净检查后再删 worktree。
- **CLI-Manager**：检测到同项目有并行任务时提醒，或自动隔离到 `wt/<任务名>` → 完成向导：审阅 → 提交 → 合并回主工作区，冲突时安全中止 → 清理。
- **Claude 桌面**：新会话前打开 Worktree 开关 → `.worktreeinclude` 复制 `.env` → 归档时有未提交改动会拦一下。
- **TermFold**：开几个窗格，在同一个目录里各跑各的，**互相踩文件**。广播输入只能把同一句话发到每个窗格。

### 3.4 退出

TermFold 的"只退界面 / 退出 TermFold"，和 wmux 的托盘"关闭 wmux（结束所有会话）"、cmux NEXT 的 `quit-keep-sessions / quit-end-sessions` 是同一种设计，**已经对齐**，不用改。

---

## 4. 建议（按投入产出排序）

### P0：小改动，补齐注意力与恢复的闭环（每项约 0.5–2 天）

| # | 做什么 | 参照 | 落点 | 验收 |
|---|---|---|---|---|
| 1 | **点通知跳到窗格**：处理托盘气泡点击消息（`NIN_BALLOONUSERCLICK`），记住最后一条通知对应的会话 ID | cmux / CLI-Manager | `WindowsTrayIcon.cs` 的 `ShowBalloon`、`MainWindow.axaml.cs:584` 的 `NotifyBackground` | 点气泡后窗口到前台，并选中该窗格 |
| 2 | **"跳到下一个未读"快捷键**（如 `Ctrl+Shift+U`），blocked 优先，再按时间 | cmux `⌘⇧U` | `_unreadSessions` 已有，加一个命令 + 默认按键 | 3 个后台未读时，连按三次依次到达 |
| 3 | **支持 OSC 7501**（`state=working\|blocked\|idle\|done`） | herdr、微软 | `OscDirectoryTracker.cs:106` 附近再加一个前缀分支，`StateSource = "osc7501"` | 用 printf 发 7501，状态点立即变化 |
| 4 | **Windows 任务栏闪烁**（blocked 且窗口不在前台时调用 `FlashWindowEx`） | CLI-Manager | `NotifyBackground` | 后台 blocked 时任务栏图标闪烁 |
| 5 | **macOS / Linux 系统通知**（Linux 用 `notify-send`，macOS 用 `UNUserNotificationCenter` 或 `osascript`） | 全部竞品 | `NotifyBackground` 目前只处理 Windows | 两个平台都能收到"agent 在等你" |
| 6 | **Claude hook 补全**：加 `UserPromptSubmit`→working、`SessionStart`→记录会话 ID；新增 `integration install codex` | CLI-Manager 的 SessionStart 绑定 | `TermFold.Cli/Program.cs:385` 的 hook 表 | `explain` 能显示 Claude 会话 ID；Codex 也有状态 |

### P1：把"恢复"做到不用配置（约 1 周）

| # | 做什么 | 参照 | 说明 |
|---|---|---|---|
| 7 | **按会话 ID 续接**：有 #6 记录的 ID 时，恢复用 `claude --resume <id>`；Claude/Codex 预设自带恢复模板，替代"默认不带"的现状 | wmux、cmux、微软 | 需要改掉 `LifecycleVerification.cs:14` 那条"默认工具不带 resume"的断言。当初的顾虑是 `--continue` 会续错会话，有 ID 之后就不存在了 |
| 8 | **重启后窗格上直接放一个"恢复"按钮**，并提供"全部恢复" | wmux | 不再要求用户敲 `termfold restart --resume` |
| 9 | **重启电脑后也能看到上次的滚动内容**：Host 退出时把回放缓冲落盘（加大小上限），恢复后以灰色只读形式显示在新 shell 上方 | cmux、wmux | 回放缓冲已有，主要是落盘和隐私开关 |
| 10 | **CLI 补三个命令**：`termfold read <id> --lines N`、`termfold notify <id> "<文字>"`、`termfold new --split <id> --dir right` | herdr、cmux | 让 agent 能读别的窗格的输出、能主动提醒你、能自己开窗格 |
| 11 | **状态汇总到项目**：项目行显示"有 N 个在等你"，收件箱每行显示 agent 的最后一条通知文字 | herdr、cmux、wmux | 侧栏 ViewModel 已有未读数据 |

### P2：中等投入，按需选做

| # | 做什么 | 判断 |
|---|---|---|
| 12 | **最小版 worktree**：新建终端对话框加"在新 worktree 中"（分支名 `tf/<名字>`，支持 `.worktreeinclude`）；关闭窗格时检查是否干净，再决定删不删 | 5 家竞品都有，已从"不做"变成"缺了会被比下去"。**只做隔离，不做 diff 审阅和合并向导** |
| 13 | **布局模板存完整窗格树**（含每格的命令和目录），并支持导出 JSON | 现在只存"预设名 + 窗格数"，恢复不出真正的工作区 |
| 14 | **粘贴图片**：剪贴板里是图片时，存成临时 PNG，把路径粘进终端 | Claude Code / Codex 用户高频操作，CLI-Manager 与 cmux 都有 |
| 15 | **用量上限检测**：识别 Claude 的"limit reached"提示，在窗格头显示重置时间 | wmux 有；比做完整的 token 统计便宜得多 |
| 16 | **拖动标签换位 / 拖成分屏** | 鼠标用户的基本预期 |
| 17 | **OSC 777 通知** | 补全 cmux 支持的那一种，成本极低 |

### 明确不做

内置浏览器、内置编辑器、diff 审阅 / PR 面板、手机端、MCP 服务、IM 推送（钉钉/飞书）、token 费用看板。理由：这些是"agent 编排台"的功能，Claude Code 桌面版与 wmux 已经做得很重，跟它们比功能数量赢不了，也会拖慢我们"原生、轻量、关窗不丢进程"的长处。

### 定位建议

"对齐 Windows Terminal"已经不足以区分：微软自己做了带 agent 侧栏的 WT 分支。建议对外改成：

> **Windows 上唯一不靠 Electron/WebView、关掉窗口 agent 也照跑、并且能一键跳到"谁在等你"的多 agent 终端。**

P0 的 1–5 项正是兑现这句话后半句所缺的部分。

---

## 5. TermFold 源码核对记录

| 结论 | 依据（HEAD） |
|---|---|
| OSC 只认 0/2、7、9（9;4 进度除外）、9;9、99、133/633、1337 RequestAttention | `src/TermFold.SessionHost/OscDirectoryTracker.cs:106-139` |
| 系统通知只有 Windows 托盘气泡，窗口在前台时不弹 | `src/TermFold.Desktop/MainWindow.axaml.cs:584-588` |
| 托盘气泡无点击处理 | `src/TermFold.Desktop/WindowsTrayIcon.cs` 只有 `ShowBalloon`，没有处理气泡点击的消息分支 |
| 未读分 blocked / done，只在后台时记录 | `MainWindow.axaml.cs:344-357` |
| CLI 动词：list / new / send / stop / restart [--resume] / wait / events / state / explain / integration | `src/TermFold.Cli/Program.cs:28-41` |
| Claude hook 只装 Notification、Stop | `src/TermFold.Cli/Program.cs:385-386` |
| 默认工具不带恢复参数（有测试保证） | `src/TermFold.Data/Verification/LifecycleVerification.cs:14` |
| 布局模板只存预设名与窗格数 | `src/TermFold.Desktop/MainWindow.Panes.cs:85` |
| 已有：窗格放大、查找栏、全局热键、资源管理器右键、拖文件、重开关闭的终端、SSH/WSL 自动发现、项目 Git 角标 | `MainWindow.Panes.cs:289`、`Controls/TerminalFindBar.cs`、`Interop/WindowsGlobalHotkey.cs`、`MainWindow.Settings.cs:376`、`MainWindow.axaml.cs:614`、`:1322`、`TermFold.Data/ShellDiscovery.cs`、`MainWindow.Git.cs` |
| 自研代码中未找到：worktree、diff、图片粘贴、OSC 52、OSC 7501、任务栏闪烁、提示音、设置导出、拖动标签 | `git grep` 无结果 |

## 6. 来源（2026-12-18 读取）

- CLI-Manager：[README](https://github.com/dark-hxx/CLI-Manager) · [功能清单](https://github.com/dark-hxx/CLI-Manager/blob/master/docs/%E5%8A%9F%E8%83%BD%E6%B8%85%E5%8D%95.md)（正文只逐字读了前约 25%，其余为摘要）· [Releases](https://github.com/dark-hxx/CLI-Manager/releases)
- wmux：[wmux.app](https://www.wmux.app/en) · [GitHub](https://github.com/openwong2kim/wmux)（README 后约 18% 为摘要）
- herdr：[GitHub](https://github.com/herdrdev/herdr) · [herdr.dev](https://herdr.dev/) · [agents](https://herdr.dev/docs/agents/) · [keyboard](https://herdr.dev/docs/keyboard/) · [socket API](https://herdr.dev/docs/socket-api/)
- cmux：[GitHub](https://github.com/manaflow-ai/cmux) · [cmux.com](https://cmux.com/) · [NEXT CLI](https://cmux.com/next/docs/cli) · [NEXT 通知](https://cmux.com/next/docs/notifications)
- Claude Code 桌面：[改版博客](https://claude.com/blog/claude-code-desktop-redesign) · [文档](https://code.claude.com/docs/en/desktop.md)
- Intelligent Terminal：[v0.3.33 博客](https://devblogs.microsoft.com/commandline/intelligent-terminal-v0-3-33-quality-improvements-across-agents-sidebar-and-sessions/)
- Warp：[changelog](https://docs.warp.dev/changelog)（agent 管理界面主要是营销图，未纳入矩阵）
- Wave：[GitHub](https://github.com/wavetermdev/waveterm) · [Releases](https://github.com/wavetermdev/waveterm/releases/latest)

## 7. 落地情况（2026-12-18，未发版）

| # | 项目 | 实现 | 验证 |
|---|---|---|---|
| 1 | 点通知跳到窗格 | `WindowsTrayIcon.BalloonClicked`（`NIN_BALLOONUSERCLICK`）→ `OpenLastNotified` | 需手动：点气泡 |
| 2 | 跳到下一个等你的终端 | 命令 `attention.next`，默认 `Ctrl+Shift+J`（macOS `⇧⌘U`；`Ctrl+Shift+U` 在 Linux 是 Unicode 输入，故未用）；blocked 按等待时长优先，再到未读 | 单测 `NextAttentionOrder` |
| 3 | OSC 7501 | `OscDirectoryTracker.ParseAgentStatus`：`state/status`、`app/agent`、`msg`，接受同义词 | 冒烟（解析 + 真实 Host） |
| 4 | 任务栏闪烁 | `FlashWindowEx`，设置可关 | 需手动 |
| 5 | macOS / Linux 通知 | `osascript`（文字作参数传入，不拼进脚本）/ `notify-send`；设置可关 | 需在对应平台手动 |
| 6 | hook 补全 + Codex | `termfold hook claude <事件>` 读 stdin JSON（SessionStart / UserPromptSubmit / Notification / Stop）；`termfold hook codex`；`integration install codex` 只改顶层 `notify`，不覆盖别人的 notify 程序；hook 永远退出 0 | 冒烟（真实 CLI 进程） |
| 7 | 按会话 ID 续接 | 恢复参数可写 `${agentSessionId}`；Claude/Codex 预设自带，旧库一次性补上且用户清空后不再补；没记录 ID 时按原命令启动，不猜 | 冒烟 + 数据校验 + 单测 |
| 8 | 恢复按钮 / 全部恢复 | 退出页脚加"续接会话"主按钮；"询问"模式的提示带"全部恢复" | 需手动 |
| 9 | 重启电脑后保留输出 | 每个终端最近 256 KB 每 10 秒原子写入 `<state>.scrollback/`，Host 退出时全写；恢复时显示在新输出上方并重置全屏/鼠标模式；关闭终端即删除；设置可关 | 冒烟（Host 关闭再启动） |
| 10 | CLI 三个命令 | `read`、`notify`、`new --split <id\|.> --dir right\|down`；终端内可省略 ID | 冒烟 |
| 11 | 状态汇总到项目 | 项目行"N 个在等你"徽标；收件箱提示显示 agent 原话 | 需手动 |
| 12 | worktree | 新建对话框勾选项、项目右键、命令面板；`.worktreeinclude`（拒绝 `..`、绝对路径、链接，总量 64 MB）；关闭最后一个终端时说明未提交文件数与独有提交数，独有提交的分支保留 | 单测（真实 git） |
| 13 | 布局模板存完整树 | 每格的工具、参数、相对项目的目录；导入/导出 JSON；应用前列出将启动的程序；目录限制在项目内；任一格启动失败则清理已启动的 | 单测 |
| 14 | 粘贴图片 | 已有，见上方更正 | — |
| 15 | 用量上限 | 识别 Claude / Codex 的提示（跨两次读取也能拼上），窗格提示与系统通知显示恢复时间，重新开始工作即清除 | 冒烟 |
| 16 | 拖动换位 / 拖成分屏 | 拖窗格标题栏：中间交换，靠边移到那一侧（有落点预览）；侧栏拖工作区排序 | 单测（树操作与落点）；交互需手动 |
| 17 | OSC 777 | `777;notify;标题;正文` 作为通知 | 冒烟 |
| 18 | 所有快捷键可自定义 | 一个命令可绑多个键或不绑（设置里写 `Ctrl+Shift+V / Shift+Insert` 或 `none`，旧的单键写法照常）；原先写死的键都进了目录：终端内复制 / 粘贴 / 剪切 / 选中命令行、翻页与缩放（经新的 `TerminalGestureTable` 交给终端控件）、`Ctrl+Alt+1..8`、`Alt+Enter`、小键盘别名、已退出窗格的 Enter / Ctrl+Enter / Esc；界面上的按键提示用 `{key:命令}` 占位，跟随当前绑定。快捷键对话框可逐行增删、筛选、单行恢复 | 单测 + 三平台默认键无冲突检查 + UI 自动验证 |

附带：`termfold explain` 显示 agent 类型、会话 ID、最后通知与用量上限；新状态 `done`（已完成、等下一步）有自己的颜色与提示；Host 给每个终端的 `PATH` 补上自带 CLI 目录，便携版里 hook 也能找到 `termfold`。
