# TermFold 优化执行清单

> **这份文档是什么**：TermFold 的**唯一下一步执行清单**。每条都有 ID、证据（代码位置）、验收口径、成本估算和状态列，可以直接开工、可以逐周回看。
> **它不是什么**：不是分析报告。分析过程与竞品核验见 [competitive-deep-dive.md](competitive-deep-dive.md)；历史问题清单见 [remediation-plan.md](remediation-plan.md)；版本节奏见 [roadmap.md](roadmap.md)。
> **建立日期**：2026-12-10　**维护人**：TermFold 本体开发
> **状态口径**：`待开始` / `进行中` / `待验收` / `已完成` / `暂缓`（暂缓必须写明原因与复审条件）

---

## 0. 产品原则（决定取舍，先读这 5 条）

| # | 原则 | 具体含义 | 反面案例 |
|---|---|---|---|
| 1 | **单点穿透** | 宁可把一件事做到竞品做不到，也不做三件只到及格线的事。我们的穿透点是「窗格标题 = agent 状态中枢」——它要求原生窗口 + 每格标题 + 事件驱动三者同时成立 | 去补 worktree 完成向导、11 类会话历史解析、用量看板，那是 CLI-Manager 用 2,526 commits 堆起来的阵地 |
| 2 | **不留死字段、不留假承诺** | 任何 UI 上能填、能勾的配置，必须有代码消费它；没有就删掉，不要写"预留" | `ToolProfile.ResumeArguments` 能填但重启不生效（TF-P0-3） |
| 3 | **状态宁缺勿错** | 无法确定就显示 `unknown`，绝不猜 `blocked`。误报的代价是用户不再相信这个指示器 | herdr 也只敢在严格匹配底部缓冲快照时才标 blocked |
| 4 | **原生优先，能力下沉** | 不引入 WebView / 浏览器内核；新能力先落到 Host 协议层，UI 只做消费 | 把 OSC 解析放在 Avalonia 控件里 → 换控件就全废 |
| 5 | **协议一次到位** | `ProtocolVersion` 从 1 跳到 2 时把事件订阅、状态字段、resume 模式、wait 全带上，preview 阶段不再反复破兼容 | 每次改协议都发一个 preview |

**一句话定位（对外统一口径）**：

> **TermFold：Windows 原生的多 agent 终端工作台。**
> 每个窗格就是一个 agent 会话——自动标题、状态一目了然、关掉窗口任务还在跑、重启后按各自的 resume 命令接回来。键位与 Windows Terminal 一致，装完就能用，不背一个浏览器。

**禁用词**：`轻量`。本机实测 412 MB / 1814 ms，是 Windows Terminal 的 2.0× / 1.6×，这个词目前不成立（见 [competitive-deep-dive.md §8.3](competitive-deep-dive.md)）。内存是一条技术债（TF-P1-6），不是一个卖点。

---

## 1. 总览看板

> 依赖列里的 ID 表示「必须先完成」。成本以「一个熟悉本仓库的开发者」计。

### P0 —— 先做，2 周内可交付（目标版本 `0.1.0-preview.3`）

| ID | 主题 | 依赖 | 成本 | 状态 |
|---|---|---|---:|:---:|
| **TF-P0-1** | 协议 v2：事件推送 + 状态字段 | — | 2–3 天 | 已完成 |
| **TF-P0-2** | 窗格标题变状态中枢（OSC 0/2 + 133 + 三态 + 注意力） | P0-1 | 3–4 天 | 已完成 |
| **TF-P0-3** | 接通 `ResumeArguments`（把死字段变成功能） | P0-1 | 0.5–1 天 | 已完成 |
| **TF-P0-4** | 中文输入法专项验证与修复（**战略级风险**） | — | 2–5 天 | 已验证 `TextInputMethodClient` 暴露；待多 DPI 真机验收 |

### P1 —— 4–6 周（目标版本 `0.1.0-preview.4`）

| ID | 主题 | 依赖 | 成本 | 状态 |
|---|---|---|---:|:---:|
| **TF-P1-1** | CLI 控制面 `termfold`（list / new / send / wait / events） | P0-1 | 2–3 天 | 已完成 |
| **TF-P1-2** | 会话身份注入 + hook 安装器 | P0-1 | 2 天 | 已完成 |
| **TF-P1-3** | 注意力收件箱（侧栏「需要你 · N」） | P0-2 | 1–2 天 | 已完成 |
| **TF-P1-4** | 重开最近关闭 + 历史会话 resume | P0-3 | 2 天 | 已完成 |
| **TF-P1-5** | 命令模板（三级作用域 + 变量替换） | — | 1–2 天 | 已完成 |
| **TF-P1-6** | 内存治理：从 412 MB 收敛到 ≤280 MB | — | 2–4 天 | 已完成 |
| **TF-P1-7** | 路径健康检查 + 资源管理器右键集成 | — | 1 天 | 已完成 |

### P2 —— 季度内（目标版本 `0.2.0` / `0.3.0`）

| ID | 主题 | 依赖 | 成本 | 状态 |
|---|---|---|---:|:---:|
| **TF-P2-1** | 平铺预设（grid / tall / fat / stack） | — | 2–3 天 | 已完成 |
| **TF-P2-2** | 命名布局模板 + 会话快照 | P2-1 | 3 天 | 已完成 |
| **TF-P2-3** | 广播输入 | — | 1 天 | 已完成 |
| **TF-P2-4** | 标题栏内嵌工作区标签条（零额外高度） | — | 2 天 | 已完成 |
| **TF-P2-5** | 快捷键自定义 | — | 2–3 天 | 已完成 |
| **TF-P2-6** | WT 快捷键 1:1 补齐 | P2-5 | 1 天 | 已完成 |

### P3 —— 0.2.0 之后体验与工程强化（明细见 §10）

| ID | 任务 | 依赖 | 预估 | 状态 |
|---|---|---|---|---|
| **TF-P3-1** | `termfold` CLI 随发布包分发与一键 PATH 集成 | TF-P1-1 | 0.5–1 天 | 已完成 |
| **TF-P3-2** | 设置弹窗 AtomUI `TabControl` 分组重构 | — | 0.5–1 天 | 已完成 |
| **TF-P3-3** | 底层异常错误码映射与无障碍标签全面三语化 | — | 0.5 天 | 已完成 |
| **TF-P3-4** | NativeAOT 默认化评估与三平台 CI 验证 | — | 1–2 天 | 已完成（0.2.4） |
| **TF-P3-5** | `MainWindow.*.cs` 界面组件解耦（独立 AtomUI 控件） | — | 2–3 天 | 已完成首阶段（`Controls/TerminalPaneView.cs`） |
| **TF-P0-4（收口）** | 中文 IME 真机候选窗定位验收与 `CaretBounds` 桥接 | — | 0.5–1 天 | 已补充自动化 `TextInputMethodClient` 校验；待多 DPI 真机实测 |
| **TF-Q-8（闭环）** | CI 私钥离线签发清单与内置公钥验签闭环 + 安装包签名 | — | 1–2 天 | 客户端已内置 ECDSA P-256 公钥强制验签，CI 签发链路已就绪（配置 `UPDATE_SIGNING_PRIVATE_KEY` Secret 即可生效；系统代码签名待证书） |

### 工程质量（2026-12-12 代码审查发现，明细见 §9）

| ID | 主题 | 依赖 | 成本 | 状态 |
|---|---|---|---:|:---:|
| **TF-Q-1** | Host 关闭/释放遇到单个会话超时时整体失败 | — | 0.5 天 | 已完成 |
| **TF-Q-2** | UI 线程上同步等待 Host 往返（Resize/Kill/Write） | — | 1 天 | 已完成 |
| **TF-Q-3** | 键盘输入逐块等待 ack，往返延迟叠加 | P0-1 | 1 天 | 已完成 |
| **TF-Q-4** | 错误靠消息文本匹配，协议缺错误码 | P0-1 | 0.5 天 | 已完成 |
| **TF-Q-5** | OSC 标题变化不触发界面刷新 | — | 0.5 小时 | 已完成 |
| **TF-Q-6** | `_pendingExitedPanes` 只写不读（死状态） | — | 0.5 小时 | 已完成 |
| **TF-Q-7** | `ResumeArguments` 仍是死字段，设置页文案仍写"预留" | — | 见 P0-3 | 已完成 |
| **TF-Q-8** | 更新包只有同源 SHA256，安装包/可执行文件未签名 | — | 1–2 天 | 待开始 |
| **TF-Q-9** | 验收代码（855 行）编进正式桌面程序 | — | 0.5 天 | 已完成 |
| **TF-Q-10** | 竞品研究原始材料（约 5.8 MB）入了主仓库 | — | 0.5 小时 | 已完成 |
| **TF-Q-11** | 文档过期：路径仍为 `Workbench.*`、版本映射停在 preview.2/3 | — | 0.5 天 | 已完成 |
| **TF-Q-12** | 零散代码卫生（合并行、重复 Dispose、循环内取环境变量） | — | 1 小时 | 已完成 |

### 明确不做（见 §5，写了理由，避免反复讨论）

worktree 隔离与完成向导 · 多来源会话历史解析 · Diff 回看 · 用量看板 · 内嵌编辑器 · 内嵌浏览器 · SSH / 远程 / 手机 / Web 端 · 多来源屏幕状态推断。

---

## 2. P0 详述

### TF-P0-1 协议 v2：事件推送 + 状态字段

**问题**：UI 每 3 秒 `list` 一次并整块重建侧栏。终端退出最多延迟 3 秒才反映；ToolTip 和右键菜单被重建打断；空闲 CPU 0.5%（Windows Terminal 为 0%）；**状态点因为重绘会闪，等于没法做**。

**证据**：
- 定时器 3 秒：[MainWindow.axaml.cs:35](../src/TermFold.Desktop/MainWindow.axaml.cs#L35)
- 全量拉取：[:108](../src/TermFold.Desktop/MainWindow.axaml.cs#L108)
- 清空重建侧栏：[:146-271](../src/TermFold.Desktop/MainWindow.axaml.cs#L146-L271)
- `SessionInfo` 现有字段没有任何状态：[Messages.cs:22-39](../src/TermFold.Protocol/Messages.cs#L22-L39)

**竞品参照**：terry `/api/events`（SSE，`snapshot` / `agent_state` / `terminal_added` / `terminal_removed`）；herdr `events.subscribe` / `events.wait`；hive 自研 wire protocol（frame + JSON 控制消息）。

**方案**：
1. `Wire.ProtocolVersion` 1 → **2**（[Messages.cs:72](../src/TermFold.Protocol/Messages.cs#L72)），一次到位。
2. `SessionInfo` 增加 5 个字段：`Title`（OSC 0/2 得来）、`TitleSource`（`osc|manual`）、`AgentState`（`unknown|idle|working|blocked`）、`AttentionAt`（最后一次需要人介入的时间）、`StateSource`（`osc|hook|timeout`）。
3. Host 新增 `subscribe-events` 动作：`Server` 维护订阅者集合；`MarkDirty()` 处改为**广播差分**（只推变更的 session 与其字段），首次推一次全量快照。沿用现有 `ServeAttachedAsync` 的写锁模式（[Program.cs:122-206](../src/TermFold.SessionHost/Program.cs#L122-L206)）。
4. UI：`_timer` 从 3s 降级为 **30s 兜底**；新增 `ApplySessionDelta`；`RenderNavigation` 改为按 key 做增删改（**先做"事件驱动 + 全量重渲染"1 天版本，再做增量**，分两步降低风险）。
5. v1 客户端连 v2 Host：`ping` 返回 `ProtocolVersion=2`，客户端版本不匹配时给出**明确文案**而不是解析异常。

**改动文件**：`TermFold.Protocol/Messages.cs`、`ProtocolJsonContext.cs`、`TermFold.SessionHost/Program.cs`、`HostedSession.cs`、`TermFold.Sessions/SessionClient.cs`、`Desktop/MainWindow.axaml.cs`、`tests/TermFold.Smoke/Program.cs`

**验收**：
- [ ] 终端退出 ≤200 ms 反映到侧栏与状态点
- [ ] 空闲 CPU ≤0.1%（同一台机器、同一测量脚本，见 [competitive-analysis.md §9.6](competitive-analysis.md)）
- [ ] 20 个终端、切换 50 次：ToolTip 不打断、右键菜单不消失、无可见闪烁
- [ ] 订阅者断开重连后不丢状态（沿用 `ReplayStart/End` 语义，不引入第二套游标）
- [ ] 旧版客户端连新版 Host 报可读错误

**风险**：`RenderNavigation` 是 130 行的命令式重建，改增量时容易漏掉「折叠状态」「筛选命中」「workspace 归属」三条分支。**对策**：先加一条冒烟测试固定现有渲染结果（项目×工作区×终端的可见性矩阵），再改。

---

### TF-P0-2 窗格标题变状态中枢

**问题**：标题是纯手工字符串，不携带任何状态；而我们对外的主张就是"每格标题"。竞品 20 个里 15 个已经有 agent 三态。

**证据**：
- 标题文本取自 `session.Name`：[MainWindow.Panes.cs:119](../src/TermFold.Desktop/MainWindow.Panes.cs#L119)
- 色点是**工具配色**而非状态色：[:133-134](../src/TermFold.Desktop/MainWindow.Panes.cs#L133-L134)（`ToolProfile.Color`）
- 侧栏只有两字符状态（`●` / `○`）：[MainWindow.axaml.cs:242](../src/TermFold.Desktop/MainWindow.axaml.cs#L242)

**关键技术事实（必须先知道）**：`Iciclecreek.Avalonia.Terminal 4.2.1` 的 **`TerminalControl` 没有 `TitleChanged` 事件**，只有 `TerminalView` 有。我们用的是 `TerminalControl`，所以 **OSC 0/2 标题必须在 Host 侧解析**。可复用的现成实现：[OscDirectoryTracker.cs](../src/TermFold.SessionHost/OscDirectoryTracker.cs)（状态机 + 4096 上限 + 分段边界处理），喂入点在 [HostedSession.cs:144](../src/TermFold.SessionHost/HostedSession.cs#L144)。

**方案**：
1. 把 `OscDirectoryTracker` 泛化/并列出一个 `OscStatusTracker`，在同一处 Feed 调用，解析：
   - `OSC 0` / `OSC 2` → 标题
   - `OSC 133;A|B|C|D[;<exit>]`、`OSC 633;A|B|C|D;exit` → 命令边界与退出码 → 推导 `working` / `idle`
   - `OSC 9` / `OSC 99` / `OSC 1337` → `AttentionAt`
2. 状态推导规则（宁缺勿错）：
   - 收到 `133;A`（提示符就绪）→ `idle`
   - 收到 `133;B`/`C`（命令开始执行）→ `working`
   - 收到 `133;D;<code>` → `idle`，`code≠0` 则记一次失败（供红点/通知）
   - 一条 OSC 都没见过 → `unknown`（**不要默认 idle**）
3. UI：标题栏三段 `[状态色点][标题][git 分支]`；色点四态（灰 unknown / 蓝 working / 琥珀 blocked / 红 failed）。工具配色移到左侧 2px 竖条（保留可辨识度，不占语义位）。
4. 标题覆盖规则（必须写进 tooltip）：`TitleSource=manual` 时**永不覆盖**；`osc` 时随 OSC 更新；用户点「恢复自动标题」即清除 manual 标记。手工重命名入口已有（[Panes.cs:123-131](../src/TermFold.Desktop/MainWindow.Panes.cs#L123-L131)）。
5. 通知：`AttentionAt` 更新且窗口不在前台 → 托盘气泡 + 标题闪烁；提供全局开关（设置页）。

**改动文件**：新增 `TermFold.SessionHost/OscStatusTracker.cs`；`HostedSession.cs`、`Program.cs`、`Messages.cs`、`TermFold.Sessions/PipePtyConnection.cs`（订阅字段）、`Desktop/MainWindow.Panes.cs`、`MainWindow.axaml.cs`、`MainWindow.Settings.cs`、`Dialogs.cs`

**验收**：
- [ ] `pwsh` 里跑 `claude`（或任一设 OSC 标题的 CLI），标题自动变化，无需手改
- [ ] 一条运行 3 秒以上后失败的命令 → 红点 + 托盘通知；成功的长命令不打扰
- [ ] 旧 `cmd.exe`（不发 OSC）→ 显示 `unknown`，**不误报 blocked/idle**
- [ ] 手工标题后，OSC 再变也不覆盖；「恢复自动标题」后恢复跟随
- [ ] Host 重启后，历史窗格标题保留（`SessionInfo.Title` 落进状态文件）

**风险**：OSC 133 需要 shell 侧集成脚本才能发。**只承诺 pwsh 7+ / bash / zsh 三档**，并提供一键注入片段的说明；其余 shell 明确显示 unknown。不要为了覆盖率去做屏幕推断（违反原则 3）。

---

### TF-P0-3 接通 `ResumeArguments`

**问题**：字段存在、持久化、校验、UI 可填，**但没有任何代码消费**。重启永远用原始参数。这是当前唯一一处「说到做不到」。

**证据**：
- 字段：[Models.cs:23](../src/TermFold.Data/Models.cs#L23)
- 校验：[TermFoldStore.cs:269](../src/TermFold.Data/TermFoldStore.cs#L269)
- UI（含"预留模板……重启仍使用原启动参数"）：[MainWindow.Settings.cs:116](../src/TermFold.Desktop/MainWindow.Settings.cs#L116)
- 重启走原始 Launch：[SessionHost/Program.cs:262](../src/TermFold.SessionHost/Program.cs#L262)

**方案**：
1. `LaunchSpec` 增加 `IReadOnlyList<string> ResumeArguments`，随 `create` 一起下发并落状态文件。
2. Host `restart` 增加 `mode`：`original`（默认）| `resume`。`resume` 时用 `ResumeArguments` 替换 `Arguments`，**executable / cwd / env 一律不变**。
3. UI 双动作：窗格底部退出提示（[Panes.cs:149](../src/TermFold.Desktop/MainWindow.Panes.cs#L149)）改为 `Enter 重跑原命令` / `Ctrl+Enter 续接会话`；命令面板加「续接当前会话」。
4. `RestoreOnHostRestart=auto` 时：**只对配了 resume 的会话**用 resume，其余仍跑原命令。
5. 删除设置页那行"预留模板"文案，改为说明真实行为。

**验收**：
- [ ] 给 `claude` 预设配 `["--continue"]` → 关窗 → 重启 Host → 该窗格以 `claude --continue` 恢复
- [ ] 同一工作区里未配 resume 的窗格仍跑原命令，互不影响
- [ ] `mode=resume` 但 `ResumeArguments` 为空时，回退到 `original` 并在 UI 上说明（不静默）
- [ ] 状态文件里能读到 resume 参数（`session-host.log` 不含参数值，保持现有"不记录输入/环境"的约束）

---

### TF-P0-4 中文输入法专项验证与修复

**问题**：中文优先产品，但终端控件是第三方、输入框来自 AtomUI，**候选框定位/上屏/重绘漂移全部未验证**。这是唯一一条"如果不成立，产品不能卖给中文用户"的风险项。

**竞品参照**：CLI-Manager 把这件事做成卖点——"中文输入法完美支持：候选框锚点冻结 / 流式重绘免疫"，并额外处理了 macOS TUI 鼠标上报下的 Option 拖选。**没有任何其他竞品提到 IME，这是我们可以反超的位置。**

**做法**：
1. 建验证矩阵（5 场景 × 4 维度）：
   - 场景：`pwsh` / `bash`(WSL) / `vim` 插入模式 / `claude` 提示框 / 我们的重命名与命令面板输入框
   - 维度：候选框是否锚在光标处、连续上屏是否乱序、宽字符换行是否破格、`Ctrl+Space` 是否被终端吞掉
2. 若候选框漂移：优先在 `TerminalControl` 外包固定锚点（`Popup` + `CaretBounds`），其次评估切到 `TerminalView`。
3. 把矩阵写进 [scripts/verify-ui.ps1](../scripts/verify-ui.ps1) 成为回归项（至少覆盖"连续上屏"与"候选框位置"两项可自动判定的部分）。

**验收**：
- [ ] 上述 5 场景各输入中文 10 次，无错字、无乱序
- [ ] 候选框始终锚定在终端光标处（含滚动后）
- [ ] 全角标点与 emoji 不破格
- [ ] `Ctrl+Space` 在终端内仍能被 shell/编辑器收到（不被我们的快捷键层截走）

**风险**：如果是控件层缺陷，成本可能从 2 天涨到 5+ 天，并可能需要自己写 IME 桥接。**若确认是控件缺陷，本项优先级升到 P0-1 之前**，因为其它功能做得再好也没用。

---

## 3. P1 详述

| ID | 问题与证据 | 方案要点 | 验收口径 |
|---|---|---|---|
| **TF-P1-1** CLI 控制面 | 协议已有 6 个动词（[Program.cs:208-275](../src/TermFold.SessionHost/Program.cs#L208-L275)），但没有对外入口，agent 和脚本都无法驱动工作台 | 新增 `termfold` 子命令：`list --json` / `new --cwd X --tool claude` / `send <id> "text"` / `wait <id> --state blocked --timeout 10m` / `events --json` / `stop` / `restart --resume`。全部复用现有命名管道，**不加新服务、不开端口** | 命令与 GUI 状态一致；`wait` 在目标已 blocked 时立即返回；超时返回非零退出码与原因；`--json` 输出稳定可脚本化 |
| **TF-P1-2** 会话身份 + hook | `EnvironmentResolver` 不注入任何变量（[EnvironmentResolver.cs](../src/TermFold.Data/EnvironmentResolver.cs)），agent 无法自证身份 → 状态只能靠 OSC | 子进程环境注入 `TERMFOLD_SESSION_ID` / `TERMFOLD_PIPE` / `TERMFOLD_TOKEN`；提供 `termfold integration install --agent claude`，**只增删自己的 hook 段落**，支持 `--preview` 与 `--uninstall` | 装 hook 后可读到 `StateSource=hook`；卸载后不留残余条目；安装前能预览将被修改的文件与指纹 |
| **TF-P1-3** 注意力收件箱 | 无 | 侧栏顶部固定「需要你 · N」分组，聚合所有项目里 blocked 的会话；点击跳转并清除；可关闭；`AttentionAt` 超 30 分钟未处理标为"陈旧" | 5 个会话同时 blocked 时一眼看全；跳转后该条消失；重启后未处理的仍在 |
| **TF-P1-4** 重开最近关闭 / 历史 resume | `SessionMetadata` 只被验证程序使用（[Models.cs:94-106](../src/TermFold.Data/Models.cs#L94-L106)） | `Ctrl+Shift+Z` 重开最近关闭（区分"重跑原命令/续接会话"）；历史列表按项目分组，显示退出码、时长、最后 cwd | 关闭 5 个后连续重开顺序正确；历史项点击即以正确 cwd 与 resume 参数启动 |
| **TF-P1-5** 命令模板 | 只有静态 argv 的工具预设 | 三级作用域（全局/项目/会话）+ 变量 `${projectPath}` `${projectName}` `${sessionTitle}`；命令面板可搜索；**回车才执行，不自动跑** | 同一模板在不同项目替换出正确路径；含空格的路径不需要用户自己加引号 |
| **TF-P1-6** 内存治理 | 412 MB vs WT 213 MB（[competitive-analysis.md §9.3](competitive-analysis.md)） | ① 非当前工作区的终端控件延迟释放（现有 `ReleaseTerminal` 已按可见性释放，改为延迟 + LRU）；② `DOTNET_GCConserveMemory=5`；③ 软件渲染回退开关（低端机/远程桌面）；④ AtomUI 只引用实际用到的控件 | 合计 WorkingSet ≤280 MB；冷启动 ≤1400 ms；切换工作区不出现白屏或回放重放卡顿 |
| **TF-P1-7** 健康检查 + 集成 | 目录失效只在启动会话时报错 | 侧栏对失效目录显示警告 + 「重新定位」；安装器写入文件夹右键「在此处打开 TermFold」，冷启动/复用已有窗口两种路径都要 | 删除被引用目录后 5 秒内出现警告；右键菜单在 Win10/11 均生效；卸载后注册表清理干净 |

---

## 4. P2 详述（摘要）

| ID | 说明 | 关键点 |
|---|---|---|
| **TF-P2-1** 平铺预设 | 赛道里只有 terry 完整实现（8 种），不是入场券，但让 BSP 树更好用 | 由 N 个叶节点生成 BSP 树：`grid(4) = vertical(h(a,b), h(c,d))`；预设只重排**当前工作区**；保留每个窗格的 session 绑定 |
| **TF-P2-2** 命名布局模板 / 快照 | terry `session save/load` 是赛道唯一完整实现 | 复用 `ProjectLaunchPlan` + `SavedLayout`；模板**不含凭据**（环境变量值导出前提示）；区分"自动持久化"与"用户保存的模板" |
| **TF-P2-3** 广播输入 | terry 唯一实现（`ctrl-alt-b`） | 默认关闭；开启时标题栏显示明显标识；只对当前工作区内窗格生效；Esc 退出广播 |
| **TF-P2-4** 标题栏内嵌标签条 | 我们为省高度取消了第二排标签栏，但 WT 迁移用户的心智模型是标签栏 | 在 56px 标题栏中段（现 `ProjectTitle / WorkspaceTitleButton`，[MainWindow.axaml:9-14](../src/TermFold.Desktop/MainWindow.axaml#L9-L14)）放可横向滚动的紧凑标签条，**零额外高度** |
| **TF-P2-5** 快捷键自定义 | 键位写死在 [MainWindow.axaml.cs:619-639](../src/TermFold.Desktop/MainWindow.axaml.cs#L619-L639) | 抽出 `KeyBindingTable`；冲突检测；恢复默认；导入/导出键位 |
| **TF-P2-6** WT 键位补齐 | 缺 `Ctrl+Shift+D`（复制标签）、`Alt+Shift+D`（复制窗格）、`Ctrl+Alt+1..9`（跳第 N 个工作区）、`Ctrl+Shift+1..9`（移动标签） | 依赖 TF-P2-5（先有键位表才谈 1:1）；补齐后对外可以说"1:1"，否则只能说"对齐" |

---

## 5. 明确不做（写下来，避免反复讨论）

| 不做 | 理由 | 复审条件 |
|---|---|---|
| Git worktree 隔离 + 完成向导 | 10/20 有，但它是"编排台"的数据模型（一任务 = 一 worktree + 分支 + PR）。CLI-Manager 用 2,526 commits 才成型，正面撞必输 | 只有当用户明确要求"一个 prompt 扇出到 N 个隔离实验"且现有工作区模型无法表达时 |
| 多来源会话历史解析（11 类）/ Diff 回看 / 用量看板 | CLI-Manager 的护城河。我们只做**本产品自己的**会话历史 + resume | 如果 TermFold 自己的历史列表被用户认为不够用 |
| 内嵌编辑器 / 内嵌浏览器 | 与"终端工作台"定位冲突，且要写渲染器 | 不做 |
| SSH / 远程 / 手机 / Web 端 | 需要服务端与多端工程，20 个项目里做得好的都是专项产品 | 若未来定位转向"编排台" |
| 多来源屏幕状态推断（屏读兜底） | 误报代价高，违反原则 3。我们优先 hook + OSC | 只在 hook 与 OSC 都不可用、且用户显式开启"实验性推断"时 |
| 讲"轻量" | 实测数据不支持（2.0× WT） | TF-P1-6 达标且实测优于 Tauri/Electron 对照组 |

---

## 6. 迭代节奏与完成定义

### 6.1 每周节奏

| 时间 | 动作 |
|---|---|
| 周一 | 回看本文件：更新状态列，挑出本周 1–2 条，写清"本周验收哪几行" |
| 周三 | 中途检查：如果一条 P0 超过估算 2 倍，就地拆分或移出本周，**不硬扛** |
| 周五 | ① 跑 `tests/TermFold.Smoke` + `scripts/verify-ui.ps1`；② 更新状态列；③ 有事实变化就同步 [competitive-deep-dive.md](competitive-deep-dive.md) |

### 6.2 完成定义（DoD，缺一不算完成）

1. **代码**：功能可用，且没有新增"UI 能填但没人消费"的字段（原则 2）。
2. **验证**：冒烟测试或 UI 验收脚本里有对应用例；验收清单逐条勾掉。
3. **文档**：本文件的验收清单打勾 + 状态改 `已完成`；涉及定位/对外口径的同步改 [README.md](../README.md)。
4. **无回归**：`dotnet run --project tests/TermFold.Smoke/TermFold.Smoke.csproj` 通过；协议改动同步 `ProtocolVersion`。

### 6.3 版本映射

| 版本 | 包含 |
|---|---|
| `0.1.0-preview.2` | 源码已整改，**待发布**（先发它，把 TF-P0-3 的假承诺止血） |
| `0.1.0-preview.3` | TF-P0-1 ~ P0-4 |
| `0.1.0-preview.4` | TF-P1-1 ~ P1-7 |
| `0.2.0` | TF-P2-1、P2-2 |
| `0.3.0` | TF-P2-3 ~ P2-6 |

---

## 7. 与其它文档的关系

```
competitive-analysis.md        竞品总表（持续维护，新竞品加一行）
        │
competitive-deep-dive.md       本次深度核验 + 差距归因 + 定位修正
        │  §7 的优化项已全部转成 ID
        ▼
optimization-backlog.md        ★ 本文：唯一执行清单（状态、验收、成本）
        │
roadmap.md                     版本节奏（引用本文的 ID）
remediation-plan.md            历史问题清单（P0–P3，部分已并入本文）
```

**冲突处理**：执行口径以**本文**为准；竞品事实以 **deep-dive** 为准；版本节奏以 **roadmap** 为准。

---

## 8. 变更日志

| 日期 | 变更 |
|---|---|
| 2026-12-10 | 建立。从 [competitive-deep-dive.md §7](competitive-deep-dive.md) 迁入 17 项（P0×4、P1×7、P2×6），补齐产品原则、DoD、迭代节奏与版本映射 |
| 2026-12-12 | 基于 `a74dbba`（0.1.0-preview.6）做代码审查，新增工程质量项 TF-Q-1 ~ TF-Q-12（§9）。另发现：P0-2 的 OSC 0/2 标题解析已在 Host 落地（`SessionInfo.OscTitle`），其余部分未动 |
| 2026-12-12 | `0.2.0` 发布后补充后续强化与优化详细实现方案（§10：TF-P3-1 ~ TF-P3-5，以及 TF-P0-4 真机 IME 验收与 TF-Q-8 签名闭环） |

---

## 9. 工程质量待办（2026-12-12 代码审查）

> 审查基线：`a74dbba`。行号以该提交为准。这些项不改变产品范围，按「先修正确性、再修体验、最后清理」的顺序处理。

### 9.1 正确性

| ID | 问题与证据 | 建议 | 验收口径 |
|---|---|---|---|
| **TF-Q-1** | `HostedSession.StopAsync` 用 `_pump.WaitAsync(10s)` 等待读循环，超时会抛 `TimeoutException`（[HostedSession.cs:125](../src/TermFold.SessionHost/HostedSession.cs#L125)）。`shutdown` 在 `foreach` 里逐个 `await ReleaseAsync()`（[Program.cs:242](../src/TermFold.SessionHost/Program.cs#L242)）：只要一个会话的孙进程占住 PTY，循环就会中断，后面的会话不再释放，`_stopping` 也不会被取消。结果是 Host 不退出，客户端 `ShutdownAsync` 报错，安装更新前的"自动关闭后台"会卡住 | 超时只记日志，不抛出；`shutdown` 对每个会话单独 try/catch，最后无条件 `_stopping.Cancel()`；`delete`/`restart` 中的 `ReleaseAsync` 用同样的处理 | 构造一个让孙进程一直持有 PTY 的会话，`shutdown` 仍能在 15 秒内让 Host 退出，其它会话都被释放 |
| **TF-Q-5** | `RefreshAsync` 的 `changed` 判断没有比较 `OscTitle`（[MainWindow.axaml.cs:184-186](../src/TermFold.Desktop/MainWindow.axaml.cs#L184-L186)），而标题栏会显示它（[:353](../src/TermFold.Desktop/MainWindow.axaml.cs#L353)）。shell 改了标题，要等名称、状态等其它字段变化后才刷新 | 把 `OscTitle` 加入比较 | 在 pwsh 里执行 `$Host.UI.RawUI.WindowTitle='x'`，下一次刷新（≤3 秒，P0-1 之后 ≤200 ms）标题就更新 |
| **TF-Q-6** | `_pendingExitedPanes` 有 Add、Remove、Clear，但没有任何地方读取（[MainWindow.axaml.cs:39,180,183,376,718](../src/TermFold.Desktop/MainWindow.axaml.cs#L39)）。删除失败时刚 Add 进去，第 183 行就把它清空了，所以注释里说的"删除失败稍后重试"没有发生 | 二选一：实现重试（下次刷新时对集合里的 id 再调用 `DeleteAsync`），或者删掉这个字段和相关注释 | 让 `DeleteAsync` 失败一次，下次刷新会重试并成功；如果选择删除，代码里不再有这个字段 |
| **TF-Q-7** | `ToolProfile.ResumeArguments` 没有任何代码使用。设置页仍写着"预留模板……重启仍使用原启动参数"（[MainWindow.Settings.cs:149](../src/TermFold.Desktop/MainWindow.Settings.cs#L149)），违反原则 2。路线图原计划在 preview.2 先止血，但到 preview.6 仍未处理 | 按 TF-P0-3 接线；如果近期排不上，先把输入框从设置页隐藏 | 同 TF-P0-3 |

### 9.2 响应性与协议

| ID | 问题与证据 | 建议 | 验收口径 |
|---|---|---|---|
| **TF-Q-2** | `PipePtyConnection.Resize`、`Kill`、`InputStream.Write`、`ChannelReadStream.Read` 都是同步等待异步调用（`.GetAwaiter().GetResult()`，[PipePtyConnection.cs:190,197,219,251](../src/TermFold.Sessions/PipePtyConnection.cs#L190)）。终端控件在 UI 线程里调用 Resize，Host 一旦变慢或正在重连，UI 线程最多会被卡住 `RequestTimeout`（20 秒） | Resize 改成合并后发送、不等待返回（只保留最后一次尺寸，异步发出）；Kill 由调用方改用 `KillAsync`；确认终端控件只调用异步的 Write/Read 重载 | Host 进程挂起（例如用调试器暂停）时，拖动窗口大小不会让 UI 失去响应 |
| **TF-Q-3** | 每个输入块都要等 Host 返回 `ok` 后才发下一块（`InputStream._gate` 加 `RequestAsync` 往返，[PipePtyConnection.cs:221-233](../src/TermFold.Sessions/PipePtyConnection.cs#L221-L233)）。快速输入或粘贴时，延迟等于"块数 × 往返时间" | 协议 v2 中让 `input` 只在出错时回复，客户端连续发送多块，由 Host 侧的 `_inputGate` 保证顺序 | 粘贴 100 KB 文本的耗时下降到现在的一半以下；连续输入时顺序不乱 |
| **TF-Q-4** | 客户端靠错误消息原文判断错误类型：`"Session already has an attached client"`（[SessionClient.cs:135](../src/TermFold.Sessions/SessionClient.cs#L135)）、`"Session has exited"`（[PipePtyConnection.cs:191](../src/TermFold.Sessions/PipePtyConnection.cs#L191)）。只要 Host 改一下措辞或做本地化，重试和容错逻辑就会悄悄失效 | 协议 v2 的 `Message` 加一个 `Code` 字段（`already-attached`、`exited`、`restarting`、`not-found` 等），客户端按 `Code` 判断 | 修改 Host 错误文案后，冒烟测试仍然通过 |

### 9.3 发布与安全

| ID | 问题与证据 | 建议 | 验收口径 |
|---|---|---|---|
| **TF-Q-8** | 更新包的完整性只靠 SHA256，而 SHA256 来自同一个 GitHub Release 里的通道清单（[UpdateService.cs:86,183](../src/TermFold.Desktop/UpdateService.cs#L183)）：拿到仓库发布权限就能同时替换安装包和哈希。CI 与打包脚本中也没有任何代码签名步骤，SmartScreen 会拦截未签名的安装包 | 第一步：给通道清单加离线签名（minisign/Ed25519），公钥编进程序，客户端先验签再信任清单里的哈希。第二步：Windows 安装包和 exe 做 Authenticode 签名，macOS 做公证 | 篡改清单中的哈希后，客户端拒绝更新；签名后的安装包在 SmartScreen 中显示发布者 |

### 9.4 仓库与文档卫生

| ID | 问题与证据 | 建议 | 验收口径 |
|---|---|---|---|
| **TF-Q-9** | `MainWindow.Verification.cs` 有 855 行，属于 `VerifyMode` 下的 UI 验收逻辑，但被编译进正式发布的 `TermFold.Desktop` | 用 `#if TERMFOLD_VERIFY` 包起来，或者把它挪到验收专用的构建配置里；`verify-ui.ps1` 使用对应的构建配置 | Release 产物中找不到验收相关的类型；CI 中的 UI 验收仍然通过 |
| **TF-Q-10** | `.research-git/`（4.9 MB，108 个文件）、`.radar/`、`.research-readme/` 都在 Git 里（`16235ab`），但 `a0eea1f` 的提交说明写的是"研究原始材料进忽略清单"，`.gitignore` 中也确实没有这几个目录。说明与实际不符，而且每次克隆都要下载这些文件 | 明确一种做法：要么移到单独的仓库或 Release 附件，再加入 `.gitignore` 并 `git rm --cached`；要么保留，但修正文档里的说法 | 新克隆的仓库不包含这些原始材料，或者文档和实际一致 |
| **TF-Q-11** | 本文第 2–4 节的所有代码链接都指向 `src/Workbench.*`，`d560a84` 改名后这些链接已全部失效；§6.3 的版本映射和 [roadmap.md](roadmap.md) 仍写着"当前源码 preview.2"，而 `version.json` 已经是 `0.1.0-preview.6`，P0 的目标版本 preview.3 早已过去 | 批量把路径替换为 `TermFold.*` 并重新核对行号；按实际节奏把 P0/P1 的目标版本顺延；在 roadmap 中补上 preview.3~6 的实际内容（例如自更新） | 文档中的链接都能打开；roadmap 中的当前版本与 `version.json` 一致 |
| **TF-Q-12** | 零散问题：① 两处语句被合并到同一行（[SessionHost/Program.cs:29](../src/TermFold.SessionHost/Program.cs#L29)、[HostedSession.cs:169](../src/TermFold.SessionHost/HostedSession.cs#L169)），容易误读；② `_pty.Dispose()` 在读循环的 finally 和 `ReleaseAsync` 中各调用一次；③ `LoadState` 每处理一条记录都重新调用一次 `GetEnvironmentVariables()`（[Program.cs:87](../src/TermFold.SessionHost/Program.cs#L87)）；④ `delete` 中对 `_restarting` 的检查实际上不会成立，因为 `restart` 全程持有 `_management` 锁 | 一次性清理 | `dotnet build` 无新增警告，冒烟测试通过 |

---

## 10. 0.2.0 后续强化与优化详细实现方案

> 背景：`0.2.0` 已完成 AtomUI 6.3.3 迁移、Protocol v2、状态中心、CLI 控制面、注意力收件箱、布局快照、广播输入、三语本地化与 NativeAOT 基准验证。以下为发布后梳理出的高价值体验、安全与工程可维护性强化项。

### 10.1 TF-P3-1：`termfold` CLI 随发布包分发与一键 PATH 集成

- **目标**：让用户安装或解压 TermFold Desktop 后即可直接在终端中运行 `termfold list` / `termfold integration install`，无需手动构建 `TermFold.Cli`。
- **现状与问题**：
  - [TermFold.Desktop.csproj](../src/TermFold.Desktop/TermFold.Desktop.csproj) 的 `CopySessionHost` / `PublishSessionHost` 与 [publish.ps1](../scripts/publish.ps1) 目前仅随主程序打包 `TermFold.SessionHost`，未包含 [TermFold.Cli.csproj](../src/TermFold.Cli/TermFold.Cli.csproj)。
  - 安装包脚本 [installer.iss](../scripts/installer.iss) 未写入 CLI 到 `PATH` 的选项，非安装版（便携包）用户也没有图形化注册入口。
- **改动文件**：
  - [src/TermFold.Desktop/TermFold.Desktop.csproj](../src/TermFold.Desktop/TermFold.Desktop.csproj)
  - [scripts/publish.ps1](../scripts/publish.ps1)
  - [scripts/installer.iss](../scripts/installer.iss)
  - [src/TermFold.Desktop/MainWindow.Settings.cs](../src/TermFold.Desktop/MainWindow.Settings.cs) 与 `Strings.cs`
- **分步实现方案**：
  1. **MSBuild 与发布脚本联动**：在 `TermFold.Desktop.csproj` 参照 `PublishSessionHost` 增加 `PublishCli` Target，并在 `scripts/publish.ps1` 发布 `TermFold.Cli`（生成 `termfold.exe` / `termfold` 到桌面发布根目录或 `cli/` 子目录，注意共享依赖去重以控制包体积）。
  2. **安装器 PATH 选项**：在 `scripts/installer.iss` 的 `[Tasks]` 增加默认勾选的 `addtopath` 任务，安装时写入 `HKCU\Environment\Path` 并发送 `WM_SETTINGCHANGE` 广播，卸载时精准移除自身目录条目。
  3. **设置页一键集成**：在设置弹窗「工具与更新」区域增加「将 `termfold` CLI 加入用户 PATH」按钮与状态检测（检测当前 `Path` 是否已包含 CLI 所在目录；Windows 修改用户级环境变量并广播，macOS/Linux 提供 `~/.local/bin/termfold` 软链接或复制命令提示）。
- **验收标准**：
  - 全新安装或运行 `publish.ps1` 产物后，同级目录存在可执行的 `termfold`；
  - 点击设置页注册按钮或勾选安装器任务后，新开 PowerShell / 终端可直接执行 `termfold list --json` 并返回当前会话。

### 10.2 TF-P3-2：设置弹窗 AtomUI `TabControl` 分组重构

- **目标**：消除设置弹窗单页过长的问题，按心智模型分组并统一使用 AtomUI `TabControl`。
- **现状与问题**：[MainWindow.Settings.cs](../src/TermFold.Desktop/MainWindow.Settings.cs) 将外观、语言、终端字体与渲染、环境/代理、工具预设、快捷键、配置导入导出、更新通道全部堆在同一个纵向 `ScrollViewer` 中，首屏需要多次滚动才能找到目标项。
- **改动文件**：
  - [src/TermFold.Desktop/MainWindow.Settings.cs](../src/TermFold.Desktop/MainWindow.Settings.cs)
  - `src/TermFold.Data/Strings.cs`（补充 4 个 Tab 标题的三语 Key）
- **分步实现方案**：
  1. 在 `SettingsDialog` 内容区引入 AtomUI `TabControl`（Card 或 Line 风格，统一高度并保留底部的「重置 / 取消 / 保存」公共操作栏）。
  2. 拆分为 4 个标签页：
     - **外观与语言**：界面语言（简/繁/En）、主题（Dark/Light）、终端配色、字体、字号、背景透明度、窗体材质。
     - **终端**：光标样式、回滚行数、软件渲染回退、快捷键说明与「自定义快捷键...」入口。
     - **会话与恢复**：全局代理、全局环境变量、Session 退出与恢复默认行为、CLI `PATH` 集成状态。
     - **工具与更新**：工具预设管理、命令模板入口、配置导入/导出、打开配置目录、版本与更新通道设置。
  3. 保持所有字段绑定与 `Save` 原子校验逻辑不变，并在切换 Tab 时保持表单输入状态。
- **验收标准**：
  - `verify-ui.ps1` 中原有设置弹窗读取/保存校验全部通过；
  - 三种语言下 4 个 Tab 标题与内部控件无截断、无溢出。

### 10.3 TF-P3-3：底层异常错误码映射与无障碍标签全面三语化

- **目标**：消灭界面上残余的英文异常直出与未翻译的辅助功能（Automation）标签。
- **现状与问题**：
  - [UpdateService.cs](../src/TermFold.Desktop/UpdateService.cs)、[UpdateRunner.cs](../src/TermFold.Desktop/UpdateRunner.cs) 与部分 `SessionClient` 异常路径仍直接把 `ex.Message` 展示给用户，在中文界面下会出现中英混杂的底层堆栈/网络英文提示。
  - [MainWindow.axaml](../src/TermFold.Desktop/MainWindow.axaml) 中部分静态 `AutomationProperties.Name` / `ToolTip.Tip` 仍使用英文硬编码，未随语言切换动态绑定。
- **改动文件**：
  - [src/TermFold.Desktop/UpdateService.cs](../src/TermFold.Desktop/UpdateService.cs)
  - [src/TermFold.Desktop/UpdateRunner.cs](../src/TermFold.Desktop/UpdateRunner.cs)
  - `src/TermFold.Desktop/SessionClient.cs`（及 ErrorCodes 映射表）
  - [src/TermFold.Desktop/MainWindow.axaml](../src/TermFold.Desktop/MainWindow.axaml) & [MainWindow.axaml.cs](../src/TermFold.Desktop/MainWindow.axaml.cs)
  - `src/TermFold.Data/Strings.cs`
- **分步实现方案**：
  1. 梳理 `UpdateService`（清单下载超时、SHA256 校验失败、签名验签失败、安装包校验失败）、`UpdateRunner`（权限/进程占用/回滚失败）及 `SessionClient`（命名管道连接超时、协议版本不匹配）等异常分支，统一映射到结构化错误码 `ErrorCodes.*` 并附带详情摘要（调试详情可折叠或记入日志）。
  2. 在 `Strings.cs` 为每个错误码补充 `zh-CN` / `zh-TW` / `en-US` 文案，UI 层统一通过 `Strings.Get(...)` 渲染。
  3. 扫描 `MainWindow.axaml` 所有硬编码英文 `AutomationProperties.Name`，改为在代码后置或本地化刷新方法中统一绑定，并加入 `verify-ui.ps1` 断言检查语言切换后的控件无障碍名称。
- **验收标准**：
  - 模拟网络超时、清单签名篡改、Host 协议不匹配时，横幅/弹窗均展示对应当前语言的友好错误提示；
  - 切换简/繁/英后，检查主窗口按钮 `AutomationProperties.Name` 与页面文本 100% 匹配目标语言。

### 10.4 TF-P3-4：NativeAOT 默认化评估与三平台 CI 验证

- **目标**：在验证无反射/裁剪回归的前提下，评估将 `win-x64` / `linux-x64` / `osx-arm64` 正式发布包切换为 NativeAOT 构建，释放启动与内存红利。
- **实测基准对比（`0.2.0` Windows `win-x64` 本机实测）**：
  - **JIT Release**（`artifacts/perf/run-20261212-113237`）：首帧 `2238 ms`、就绪 `4149 ms`、总 WorkingSet `312 MB`（Desktop `270 MB` + Host `42 MB`）、空闲 CPU `0.29%`（单核 `3.44%`）。
  - **NativeAOT**（`artifacts/perf/aot-20261212-115015`）：首帧 **`522 ms`**（提速 ~76.7%）、就绪 **`2028 ms`**（提速 ~51.1%）、总 WorkingSet **`242.4 MB`**（降低 ~22.3%，Desktop `221.3 MB` + Host `21.1 MB`）、空闲 CPU **`0.08%`**（单核 `0.94%`）。
- **风险与待办**：
  - `Serilog` 在 AOT 裁剪时存在 `IL2104` 警告，需确认无动态反射配置依赖（或替换为 source-generated 日志写入 / `rd.xml` 显式保留）。
  - 需在 Linux 与 macOS 环境验证 Avalonia + AtomUI + `TermFold.SessionHost` 的 AOT 编译与运行。
- **改动文件**：
  - [src/TermFold.Desktop/TermFold.Desktop.csproj](../src/TermFold.Desktop/TermFold.Desktop.csproj)
  - `src/TermFold.SessionHost/TermFold.SessionHost.csproj`
  - [.github/workflows/release.yml](../.github/workflows/release.yml)
- **分步实现方案**：
  1. 清理 `Serilog` 的 `IL2104` 警告（确认不使用 `ReadFrom.Configuration` 等反射路径，或在 `rd.xml` 锁定所需类型）。
  2. 在 CI 中新增可选/并行矩阵跑通 `win-x64`、`linux-x64`、`osx-arm64` 的 `PublishAot=true` 构建，并运行 `TermFold.Smoke` + `verify-ui.ps1`。
  3. 验证全量通过后，将 `publish.ps1` 与 `release.yml` 的正式发布默认参数切向 NativeAOT（保留开关以便应急回退 JIT）。
- **验收标准**：
  - 三平台 AOT 构建 0 错误通过，冒烟测试与 UI 验收全绿；
  - Windows AOT 发布包实测冷启动首帧 ≤ 700 ms、总 WorkingSet ≤ 260 MB。

### 10.5 TF-P3-5：`MainWindow.*.cs` 界面组件解耦（独立 AtomUI 控件）

- **目标**：降低 `MainWindow` 局部类膨胀，提升 UI 可维护性与单控件独立测试能力。
- **现状与问题**：[MainWindow.axaml.cs](../src/TermFold.Desktop/MainWindow.axaml.cs) 及其 `partial` 文件（`MainWindow.Workspaces.cs`、`MainWindow.Panes.cs`、`MainWindow.Chrome.cs`、`MainWindow.Settings.cs` 等）以命令式 C# 直接拼装大量界面树，导致局部状态共享耦合、文件过长。
- **改动文件**：
  - 新建 `src/TermFold.Desktop/Controls/SidebarPanel.axaml(.cs)`
  - 新建 `src/TermFold.Desktop/Controls/TerminalPaneView.axaml(.cs)`
  - [src/TermFold.Desktop/MainWindow.Workspaces.cs](../src/TermFold.Desktop/MainWindow.Workspaces.cs)
  - [src/TermFold.Desktop/MainWindow.Panes.cs](../src/TermFold.Desktop/MainWindow.Panes.cs)
  - [src/TermFold.Desktop/MainWindow.Verification.cs](../src/TermFold.Desktop/MainWindow.Verification.cs)
- **分步实现方案**：
  1. 先抽离 **SidebarPanel**：封装「需要你 · N」注意力收件箱、项目树、工作区列表与快速操作按钮，通过强类型事件/命令回调与 `MainWindow` 通信（如 `WorkspaceSelected`、`ProjectActionRequested`）。
  2. 再抽离 **TerminalPaneView**：封装单个终端窗格头部（会话状态徽标、OSC 标题、分屏/关闭/详情按钮）、`TerminalControl` 宿主与状态横幅。
  3. 保持 `AutomationProperties.Name` 与公共查找接口不变，确保 `MainWindow.Verification.cs` 无需大规模重写即可通过全部 64 项 UI 验收。
- **验收标准**：
  - 抽离后 `MainWindow.*.cs` 总代码量明显下降且职责清晰；
  - `verify-ui.ps1` 与 NativeAOT 构建均无回归。

### 10.6 既有关键收口项（TF-P0-4 真机 IME 验收 & TF-Q-8 CI 签名闭环）

1. **TF-P0-4（真机 IME 候选窗定位验收与 `CaretBounds` 桥接）**：
   - **现状**：UI 自动化验证已覆盖基本输入路径，但 `TerminalControl` 在微软拼音/五笔、搜狗输入法及 macOS 拼音下的真实候选窗锚点位置仍需真机核验。
   - **落地步骤**：在 Windows/macOS 真机连续测试半屏/分屏/高 DPI 缩放（125%/150%/200%）下的中文 IME 候选窗位置；若候选窗漂移到窗口左上角，则在 `TerminalControl` 宿主的 `TextInputMethodClient` 代理中实现 `CursorRectangle` 映射（按当前终端行/列坐标与字体行高换算像素矩形并触发 `CursorRectangleChanged`）。
2. **TF-Q-8（CI 私钥离线签发清单与内置公钥验签闭环 + 安装包签名）**：
   - **现状**：客户端已实现 ECDSA 清单验签逻辑，但 CI 侧生成清单与发布签名尚未接入私钥。
   - **落地步骤**：
     1. 生成离线 ECDSA P-256 签名密钥对，将公钥常量内置到客户端（`UpdateService`），私钥存入 GitHub Actions Secret（`UPDATE_SIGNING_PRIVATE_KEY`）。
     2. 在 [scripts/create-channel-manifest.ps1](../scripts/create-channel-manifest.ps1) 与 [.github/workflows/release.yml](../.github/workflows/release.yml) 中读取私钥对规范化后的清单摘要签发 `signature`，未配置私钥时仅允许在非正式预览/本地构建跳过或显式告警。
     3. （后续）接入 Windows Authenticode 证书与 macOS Developer ID / Notarization 凭据，消除 SmartScreen 与 Gatekeeper 拦截。

---

## 11. v0.4+ 后续演进待办（2026-12-19 竞品对标收官后登记）

| ID | 主题 | 优先级 | 推荐方案 | 预估成本 | 状态 |
|---|---|---|---|---:|:---:|
| **TF-P4-1** | 轻量行内 AI 命令生成浮条（`Ctrl+K` 自然语言转命令） | 中 | **方案 2-B**（按需行内浮条，不侵入 Shell 行编辑器） | 2–3 天 | 待开始 |
| **TF-P4-2** | 终端极端高吞吐刷屏定向优化（Skia 脏行缓存 & 批处理背压） | 低 | **方案 1-B**（现有 Avalonia + Skia 定向优化，不重写 GPU 着色器） | 3–5 天 | 暂缓（待实测高负载日志掉帧时触发） |

### 11.1 TF-P4-1：轻量行内 AI 命令生成浮条（推荐方案 2-B）
- **为什么推荐 2-B 而不是实时每键 Ghost Text（2-A）**：
  - 实时每敲一个字符调 LLM 延迟高、消耗 Token，且在 Windows PowerShell 7 下会与 `PSReadLine` 自带的灰字预测重叠冲突；
  - 2-B 通过快捷键（如 `Ctrl+K`）在当前焦点分屏顶部/右上角弹出轻量浮条（直接复用 `TerminalFindBar` 的分屏定位与 `:is(Border).card` 样式），输入自然语言后调用用户配置的轻量模型（OpenAI 兼容接口 / 本地 Ollama / 外部 CLI 如 `claude -p`），生成命令并展示简短解释，按 `Enter` 直接填入当前终端光标处（默认不自动回车执行，保证安全）。
  - 跨 PowerShell / Git Bash / CMD / WSL / SSH 全通用，与已有「行内报错诊断」组成完整的轻 AI 闭环。

### 11.2 TF-P4-2：终端极端高吞吐刷屏定向优化（低优先级，方案 1-B）
- **方向**：在保留现有 Avalonia + Skia + CJK/Nerd Font/IME 稳定性的前提下，按需做三项定向优化：
  1. 单帧涌入大流量日志（如 >64 KB）时先完成 VT 解析批处理再合并触发重绘；
  2. 对未变动的静态终端行缓存 `GlyphRun`，仅重排脏行；
  3. 清理渲染热路径上的临时字符串与数组分配（`Span` / 缓存复用）。
- **暂缓原因**：当前正常开发与多 Agent 并行场景帧率与流畅度已达标，等实际遇到百万行构建日志明显掉帧时再启动。

---

## 12. 后续可参考项目 / 技术观察清单

| 项目 | 仓库 | 定位 | 评估日期 | 状态 | 复审条件 |
|---|---|---|---|---|---|
| **AwAUI + AwA.Arc.Terminal** | [AwAUI/AwAUI](https://github.com/AwAUI/AwAUI) / [AwAUI/AwA.Arc](https://github.com/AwAUI/AwA.Arc) | 纯 C# 自绘跨平台 UI 引擎（MIT，`.awaui` + CSS + 自研 RHI/文本引擎，NativeAOT 友好）及其配套终端组件 | 2026-12-20 | 长期观察（暂不迁移） | AwAUI 达到 1.0 稳定版，且 `AwA.Arc.Terminal` 补齐现代键盘/鼠标/同步输出协议与 Windows 中文 IME 实战验证 |

### 12.1 AwAUI / AwA.Arc.Terminal 评估备忘（2026-12-20）
- **可借鉴/潜在优势**：
  - 原生面向 NativeAOT 设计，无 Avalonia + AtomUI 主题树与 SkiaSharp 原生大库，空壳内存与冷启动有优势；
  - `DrawingSurface` 的 `GlyphRun` 批处理与 `TerminalRowCache` 行缓存思路，可供 [TF-P4-2](#112-tf-p4-2终端极端高吞吐刷屏定向优化低优先级方案-1-b) 做静态行缓存参考。
- **当前不迁移的核心原因**：
  1. **框架尚处早期**：`AwAUI` 为 `0.3` 预览版（主仓依赖 .NET 11 SDK），`AwA.Arc.Terminal` 仅 `0.1.9`（源码约 2,800 行）。
  2. **终端协议缺口大**：`AwAUI` 主仓无终端控件；`AwA.Arc.Terminal` 缺少 Kitty Keyboard Protocol、`modifyOtherKeys`、ConPTY `win32-input-mode`、DECSET 鼠标报告（`1000/1002/1003/1006`）与滚轮/Alternate Scroll、DECSET `2026` 同步输出、Sixel/Kitty 图形、OSC 133 与完整 DA 应答，且无内置 PTY 与剪贴板集成，IME 仅绘制预览文本。
  3. **性能收益不对等**：替换 UI 引擎无法消除 SessionHost ↔ Desktop 协议序列化开销，且纯 C# 自研文本引擎在 CJK/Nerd Font/Emoji 混排下的稳定性尚待验证；现有 `third_party/Iciclecreek.Avalonia.Terminal` 已积累 20+ 项针对 AI Agent 与 Windows 生态的定制补丁（见 [PATCHES.md](../third_party/Iciclecreek.Avalonia.Terminal/PATCHES.md)），重写成本过高。
