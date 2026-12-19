# TermFold 演进路线详细设计文档（Agent 可执行规范）

> 本文档面向协作开发的编码 Agent 与核心开发者，将竞品分析与代码级审计结论转化为**可直接按 Work Package（WP）拆解执行、并行推进、逐项验收**的工程详细设计。

---

## 0. 全局工程约束（所有 Agent 必读）

1. **技术栈与 UI 规范**：
   - 运行时：.NET 10 + Avalonia 12 + AtomUI 6.3.5（Ant Design Token 体系）。
   - **禁止引入 `FluentTheme`**；新增控件/弹窗必须沿用现有 AtomUI 样式与颜色 Token。
   - **本地化强制要求**：禁止在 C# / AXAML 中硬编码用户可见字符串，所有文案必须在 `src/TermFold.Desktop/Localization/Strings.cs` 同时补齐 `en`、`zh-Hans`、`zh-Hant` 三语。
2. **协议与 AOT 兼容性**：
   - 任何新增或修改 `TermFold.Protocol` 中的 `record` / RPC 消息，必须同步在 `src/TermFold.Protocol/ProtocolJsonContext.cs` 注册 `[JsonSerializable(typeof(...))]`。
   - `SessionInfo` / `AppSettings` / `LaunchSpec` 新增字段必须提供向后兼容默认值，确保旧版 `workbench.db` 和运行中的旧 `SessionHost` 平滑升级。
3. **测试与构建要求**：
   - 每个 WP 完成后必须运行 `dotnet test tests\TermFold.Tests\TermFold.Tests.csproj` 且全量通过。
   - 纯数据/协议/解析逻辑优先放在 `TermFold.Data`、`TermFold.Protocol`、`TermFold.SessionHost` 并补齐 xUnit 单元测试，减少对 UI 线程的耦合。

---

## 1. Work Package 总览与依赖图

```mermaid
flowchart LR
    WP01["WP-01: 核心Bug修复<br/>(termfold send / {branch} / 重复项)"]
    WP02["WP-02: 引擎现成能力接线<br/>(Scrollback/Paste/Ligatures/Cursor/URL/Clear/Favorite)"]
    WP03["WP-03: OSC 133 自动注入与命令块<br/>(跳转/块复制/重跑/行内报错诊断)"]
    WP04["WP-04: 窗格与多窗交互打磨<br/>(Zoom&广播视觉/原地缩放/跨区移窗格/Find正则)"]
    WP05["WP-05: 内置 Git Diff 审阅抽屉"]
    WP06["WP-06: Worktree 全生命周期闭环"]
    WP07["WP-07: 多 Agent 生态与状态可靠性<br/>(Hooks UI / 启发式兜底 / Toast)"]
    WP08["WP-08: 全局命令历史与增强 Snippets"]
    WP09["WP-09: SSH 增强 + 轻量 SFTP + 端口转发"]
    WP10["WP-10: WSL 路径与集成补齐"]
    WP11["WP-11: 项目级 .termfold.json 与 Triggers"]

    WP01 --> WP07
    WP02 --> WP03
    WP03 --> WP08
    WP05 --> WP06
    WP04 --> WP05
```

- **可立即并行（Batch 1 — v0.2.x）**：`WP-01`、`WP-02`、`WP-04`
- **第二批并行（Batch 2 — v0.3.x）**：`WP-03`、`WP-05`、`WP-06`、`WP-07`
- **第三批并行（Batch 3 — v0.4.x）**：`WP-08`、`WP-09`、`WP-10`、`WP-11`

---

## 2. Batch 1：高确定性 Bug 修复与引擎能力释放（v0.2.x）

### WP-01：核心 Bug 修复（CLI 写入、模板变量、重复项、多语言兜底）

- **目标**：修复审计发现的 4 处确定性功能缺陷，恢复 `termfold send` 自动化控制平面可用性。
- **涉及文件**：
  - `src/TermFold.Protocol/Messages.cs`
  - `src/TermFold.Protocol/ProtocolJsonContext.cs`
  - `src/TermFold.SessionHost/SessionHostServer.cs`（或处理 RPC 的 Host 分发类）
  - `src/TermFold.SessionHost/HostedSession.cs`
  - `src/TermFold.Sessions/SessionClient.cs`
  - `src/TermFold.Cli/Program.cs`
  - `src/TermFold.Desktop/MainWindow.axaml.cs`
  - `src/TermFold.Desktop/MainWindow.Settings.cs`
  - `src/TermFold.Desktop/MainWindow.Git.cs`
  - `src/TermFold.SessionHost/ShellIntegration.cs`
- **详细设计**：
  1. **无附着写入 RPC（修复 `termfold send` 报 `AlreadyAttached`）**：
     - 在 `TermFold.Protocol/Messages.cs` 新增：
       ```csharp
       public sealed record WriteInputRequest(string Id, byte[] Data);
       ```
     - 在 `ProtocolJsonContext.cs` 注册 `WriteInputRequest`。
     - 在 `HostedSession.cs` 暴露线程安全的 `WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)`，直接向 PTY stdin 写入，不经过单订阅 `Attach()` 锁。
     - 在 SessionHost RPC 路由中新增 `"write"` 方法处理 `WriteInputRequest`；在 `SessionClient.cs` 新增 `WriteInputAsync(string id, byte[] data, CancellationToken ct)`。
     - 修改 `TermFold.Cli/Program.cs` 的 `send` 命令改调 `WriteInputAsync`，不再调用 `AttachAsync`。
  2. **修复 `{branch}` 模板变量**：
     - `MainWindow.axaml.cs` 的 `ExpandCommandTemplate` 中，将 `C<TextBlock>("GitStatusLabel").Text` 替换为 `_gitStatus?.Branch ?? string.Empty`。
  3. **清理重复项与硬编码中文**：
     - 删除 `MainWindow.Settings.cs` 中重复注册的 `Sidebar.AddProject` / `Palette.AddProject` 之一。
     - 将 `MainWindow.Git.cs` 中的硬编码 `目录：{directory}` 迁移到 `Strings.cs`。
  4. **优化 `ShellIntegration.cs` 的 `LANG` 兜底**：
     - 在 `ShellIntegration.PrepareBash` 中，优先透传已配置的 `LANG`；未设置时，若系统 UI 文化为中文（`CultureInfo.CurrentUICulture.Name.StartsWith("zh", OrdinalIgnoreCase)`）则注入 `zh_CN.UTF-8`，否则注入 `en_US.UTF-8`。
- **验收标准 & 测试**：
  - 新增单元测试：在已 `Attach` 的 `HostedSession` 上调用 `WriteInputAsync`，验证 PTY 收到数据且不抛 `AlreadyAttached`。
  - 新增单元测试：`ExpandCommandTemplate("git push origin {branch}")` 在 `_gitStatus.Branch == "feat/a"` 时输出精确字符串，不含 `· changes`。

---

### WP-02：底层引擎 8 项现成能力 UI 接线

- **目标**：将 `Iciclecreek.Avalonia.Terminal` 与 `TermFold.Data` 中已实现但未暴露的 8 项能力完整接入 `AppSettings`、终端视图与侧边栏。
- **涉及文件**：
  - `src/TermFold.Data/Models.cs`
  - `src/TermFold.Desktop/MainWindow.axaml.cs`
  - `src/TermFold.Desktop/MainWindow.Settings.cs`
  - `src/TermFold.Desktop/MainWindow.Shortcuts.cs`
  - `src/TermFold.Desktop/Shortcuts.cs`
  - `src/TermFold.Desktop/Controls/SidebarPanel.axaml` / `.cs`
  - `src/TermFold.Desktop/Localization/Strings.cs`
- **数据模型变更（`AppSettings` in `Models.cs`）**：
  ```csharp
  public int ScrollbackLines { get; set; } = 10000;          // 范围 1000..50000
  public bool TerminalLigatures { get; set; } = false;
  public string CursorStyle { get; set; } = "bar";           // "bar" | "block" | "underline"
  public string CursorColor { get; set; } = "";              // 空=跟随主题，否则 #RRGGBB
  public bool ConfirmMultiLinePaste { get; set; } = true;
  public bool ShowPromptGutter { get; set; } = true;
  ```
- **详细设计**：
  1. **终端实例配置同步**（`MainWindow.axaml.cs` 创建/刷新 `TerminalControl` 处）：
     - 绑定 `BufferSize = Math.Clamp(_settings.ScrollbackLines, 1000, 50000)`。
     - 绑定 `Ligatures = _settings.TerminalLigatures`、`CursorStyle`、`CursorColor`、`GutterWidth = _settings.ShowPromptGutter ? 4 : 0`。
  2. **多行 / 危险粘贴保护**：
     - 订阅 `terminal.PasteRequested`。当 `_settings.ConfirmMultiLinePaste == true` 且剪贴板文本包含 `\n`/`\r` 或匹配高危前缀（`rm -rf`、`sudo `、`git push --force`、`DROP TABLE` 等）时，弹出轻量确认框（展示前 10 行预览与总行数，支持“粘贴”、“取消”、“本次不再提示”）。
  3. **URL 悬停预览**：
     - 订阅 `terminal.HoveredLinkChanged`，将悬停 URL 显示在底部状态栏临时提示区（或窗格左下角半透明悬浮条），移出时清空。
  4. **清屏与重置（`ClearScreen`）**：
     - 在 `Shortcuts.cs` 注册 `Terminal.ClearScreen`（默认 `Ctrl+Shift+K` 或未绑定由用户自定），同步挂入窗格右键菜单与命令面板，调用 `terminal.ClearScreen()`。
  5. **项目收藏（`ProjectProfile.IsFavorite`）**：
     - 在 `SidebarPanel.axaml` 项目行右键菜单新增“置顶/取消置顶”，并在已收藏项目行显示星标图标，修改后调用 `TermFoldStore.SaveProject` 并重排列表。
  6. **Settings 弹窗补齐**：
     - 在外观/终端设置页增加上述 6 个设置项控件，修改后热应用到所有已打开的 `TerminalControl`。
- **验收标准 & 测试**：
  - 单元测试覆盖 `AppSettings` 序列化/反序列化默认值与 `ScrollbackLines` 边界钳制。
  - 手动验证：粘贴 3 行脚本弹出确认框；悬停 `https://...` 显示预览；项目置顶重启后保持在顶部；执行 `ClearScreen` 清屏 0 延时。

---

### WP-04：窗格交互、Zoom/广播强提示与搜索栏增强

- **目标**：消除多窗格操作的视觉盲区与性能抖动，补齐键盘布局操作与正则搜索。
- **涉及文件**：
  - `src/TermFold.Data/PaneLayout.cs`
  - `src/TermFold.Desktop/MainWindow.axaml`
  - `src/TermFold.Desktop/MainWindow.Panes.cs`
  - `src/TermFold.Desktop/MainWindow.PaneDrag.cs`
  - `src/TermFold.Desktop/MainWindow.Settings.cs`
  - `src/TermFold.Desktop/Controls/TerminalFindBar.cs`
  - `src/TermFold.Desktop/Shortcuts.cs`
- **详细设计**：
  1. **Zoom 与 Broadcast 强视觉提示**：
     - 在状态栏（`MainWindow.axaml`）新增两个条件可见的彩色徽章：`ZOOMED`（点击退出 Zoom）与 `BROADCAST`（点击关闭广播）；
     - 广播模式开启时，当前工作区所有参与广播的窗格边框切换为醒目警告色（如 AtomUI `ColorWarning` / 琥珀色 2px 边框），防止误向生产终端广播命令。
  2. **修复 `AdjustActiveSplit` 重建视觉树抖动**：
     - 在 `MainWindow.Panes.cs` 中缓存分裂节点对应的 `Grid` 引用与 `ColumnDefinition`/`RowDefinition`，键盘调整 5% 比例时直接修改 `GridLength(ratio, GridUnitType.Star)`，不再清空 `_workspaceKey` 重建整棵树。
  3. **键盘布局补齐 + 跨工作区移动窗格**：
     - 在 `PaneLayout.cs` 新增 `RotateSplit(nodeId)`（V↔H 互转）、`EqualizeRatios()`（所有分裂节点复位 0.5）、`SwapAdjacent(sessionId, direction)`。
     - 窗格右键菜单与命令面板新增“移动到工作区 -> [列表]”与“拆分为新工作区”；`MainWindow.PaneDrag.cs` 拖拽结束时额外命中测试侧边栏工作区节点。
  4. **搜索栏（`TerminalFindBar.cs`）增强**：
     - 新增 `Regex (.*)` 与 `Whole Word (\b)` 切换按钮；
     - 将 `TextChanged` 改为 120ms 防抖的 `CancellationTokenSource` + `FindInBufferAsync` 异步搜索，避免大 Scrollback（10000+ 行）输入卡顿。
  5. **命令面板 & 窗口尺寸打磨**：
     - 命令面板每行右侧显示 `ShortcutHint`（灰色等宽标签）；
     - Settings 弹窗顶部增加实时过滤搜索框（匹配标签文本自动定位 Tab 或高亮控件）；
     - `MainWindow.axaml` 的 `MinWidth`/`MinHeight` 从 `1000x650` 降至 `720x480`，支持 1080p 半屏贴靠。
- **验收标准 & 测试**：
  - `PaneLayout` 单元测试覆盖 `RotateSplit`、`EqualizeRatios`、`SwapAdjacent`。
  - 验证开启 Broadcast 后窗格边框变色；验证 10000 行缓冲下搜索输入无卡顿。

---

## 3. Batch 2：AI Agent 多任务工作台闭环（v0.3.x）

### WP-03：OSC 133 自动注入、命令块交互与轻量行内报错诊断

- **目标**：开箱即用提供 OSC 133 命令边界感知，释放“上下条命令跳转 + 复制命令输出 + 失败命令一键诊断”能力。
- **涉及文件**：
  - `src/TermFold.SessionHost/ShellIntegration.cs`
  - `src/TermFold.SessionHost/OscDirectoryTracker.cs`
  - `src/TermFold.Desktop/MainWindow.axaml.cs`
  - `src/TermFold.Desktop/Controls/TerminalPaneView.cs`
  - `src/TermFold.Data/Models.cs`
- **详细设计**：
  1. **自动注入 OSC 133 `A/B/C/D`**（`ShellIntegration.cs`）：
     - `termfold-pwsh.ps1`：`prompt` 函数内输出 `\x1b]133;D;$lastExit\x07` 与 `\x1b]133;A\x07`，提示符结束后输出 `\x1b]133;B\x07`；通过 `PSReadLine` 或 `Enter` 钩子输出 `\x1b]133;C\x07`。
     - `termfold-bash.sh`：在 `PROMPT_COMMAND` 捕获 `$?` 输出 `\033]133;D;$ec\007\033]133;A\007`，`PS1` 末尾追加 `\[\033]133;B\007\]`（注意零外部进程，避免 `fork` 开销！）。
     - `zsh`：`precmd` / `preexec` 钩子输出 `133;D/A/B/C`。
  2. **提示符导航与单块操作**：
     - 绑定 `Ctrl+Shift+Up` / `Ctrl+Shift+Down` 调用 `terminal.ScrollToPreviousPrompt()` / `ScrollToNextPrompt()`。
     - 利用已记录的命令起止行号，在窗格菜单/槽标记悬停操作中提供：**“复制上一条命令输出”**、**“重新运行上一条命令”**。
  3. **轻量级行内报错诊断（Inline Error Explain）**：
     - 在 `AppSettings` 新增 `ErrorExplainCommand`（默认空，可配如 `claude -p`、`codex exec` 或任意支持 stdin/参数的本地脚本）。
     - 当 `SessionInfo.LastCommandExitCode != 0` 时，在窗格头部/状态栏显示轻量“诊断错误”图标按钮；点击后读取当前会话最后 80 行输出（通过 `SessionClient.ReadAsync`），拼装诊断提示词调用 `ErrorExplainCommand` 并在非模态浮层展示建议命令，提供**“填入终端（不自动回车）”**按钮。
- **验收标准 & 测试**：
  - `OscDirectoryTracker` 单元测试覆盖 PowerShell/Bash/Zsh 的 `133;A/B/C/D` 状态机与 `LastCommandExitCode` 提取。
  - 验证 Git Bash 启动耗时不因 OSC 133 注入增加外部进程 `fork`（保持 0 额外进程）。

---

### WP-05：内置轻量 Git Diff 审阅抽屉

- **目标**：激活沉睡的 `GitService.GetDiffAsync`，让开发者在审阅 AI Agent 改码时无需切出 TermFold。
- **涉及文件**：
  - `src/TermFold.Data/GitService.cs`
  - `src/TermFold.Desktop/MainWindow.Git.cs`
  - `src/TermFold.Desktop/Controls/GitDiffDrawer.axaml` / `.cs`（新增）
- **详细设计**：
  1. **扩展 `GitService.cs`**：
     - 新增 `GetFileDiffAsync(string dir, string path, bool staged, CancellationToken ct)`、`StageFileAsync`、`UnstageFileAsync`、`CommitAsync(string dir, string message)`。
     - 保留文件列表上限保护与大 Diff 截断（单文件超过 256 KB 提示截断并支持外部打开）。
  2. **UI 设计（`GitDiffDrawer`）**：
     - 点击状态栏 Git Chip 或快捷键（如 `Ctrl+Shift+G`）在右侧滑出抽屉（不挤占主布局树，可固定/关闭）。
     - 左侧为变更文件列表（区分 Staged / Unstaged / Untracked，带 `+`/`-` 状态色与 Stage/Unstage 按钮），右侧为语法着色 Unified Diff（`+` 绿、`-` 红、`@@` 蓝灰）。
     - 顶部提供快捷操作：**“复制文件路径发给当前终端”**、**“复制 Diff 发给当前 Agent”**、**快捷 Commit 输入框**。
- **验收标准 & 测试**：
  - `GitService` 临时仓库集成测试覆盖 `GetFileDiffAsync`、`StageFileAsync`、`UnstageFileAsync`、`CommitAsync`。

---

### WP-06：Git Worktree 全生命周期闭环

- **目标**：将 Worktree 从“只能从 HEAD 创建”升级为类似 Conductor/Superset 的完整并行任务生命周期。
- **涉及文件**：
  - `src/TermFold.Data/GitWorktrees.cs`
  - `src/TermFold.Data/Models.cs`（`ProjectProfile`、`ManagedWorktree`）
  - `src/TermFold.Desktop/MainWindow.Worktrees.cs`
  - `src/TermFold.Desktop/Controls/WorktreeManagerDialog.axaml` / `.cs`（新增）
- **详细设计**：
  1. **创建增强**：
     - `GitWorktrees.CreateAsync` 新增参数 `string? baseRef`（可选分支/tag，默认 `HEAD`）与 `bool attachExistingBranch`。
     - `ProjectProfile` 新增 `WorktreeSetupCommand`（字符串，如 `pnpm install --frozen-lockfile`）；创建 Worktree 打开首个终端后自动在工作目录执行（或作为独立初始化提示）。
  2. **Worktree 管理弹窗**：
     - 调用 `git worktree list --porcelain` 解析仓库下**所有** Worktree（含外部创建与残留孤儿），展示路径、分支、是否脏、关联打开的终端数。
     - 支持单行操作：**打开/跳转工作区**、**打开 Diff 审阅**、**Merge 回主分支**（冲突时自动在终端打开并提示）、**安全删除（带 `--force` 二次确认）**、以及**清理孤儿（`git worktree prune`）**。
- **验收标准 & 测试**：
  - 单元测试覆盖 `git worktree list --porcelain` 解析（含裸仓、detached HEAD、含空格路径）及自定义 `baseRef` 创建。

---

### WP-07：多 Agent 生态扩展、可视化 Hook 管理与可靠性升级

- **目标**：扩展至主流终端 Coding Agent，补齐无 Hook 时的状态感知，升级 Windows 通知精准跳转。
- **涉及文件**：
  - `src/TermFold.Data/TermFoldStore.cs`
  - `src/TermFold.Cli/AgentHooks.cs`
  - `src/TermFold.SessionHost/HostedSession.cs`
  - `src/TermFold.SessionHost/AgentHeuristicTracker.cs`（新增）
  - `src/TermFold.Desktop/MainWindow.Attention.cs`
  - `src/TermFold.Desktop/MainWindow.Settings.cs`
  - `src/TermFold.Desktop/Platform/WindowsToastNotifier.cs`（新增）
- **详细设计**：
  1. **预设与 Hook 补齐**：
     - `TermFoldStore.cs` 新增内建预设模板（按本机 PATH 探测激活）：**Gemini CLI (`gemini`)**、**OpenCode (`opencode`)**、**Aider (`aider`)**、**Copilot CLI**。
     - `AgentHooks.cs`：
       - Claude Code 增补 `PermissionRequest`（映射 `AgentStates.NeedsAttention`）与 `PreToolUse`（将当前工具名写入 `Notice` 便于侧边栏展示）。
       - Codex `InstallCodexNotify` 改为读取现有 `notify` 配置，若已存在其他命令则生成轻量 wrapper 链式调用，不再直接报错退出。
  2. **PTY 启发式状态兜底（`AgentHeuristicTracker.cs`）**：
     - 仅当 `StateSource` 不是 `"hook"` 且无近期 `OSC 7501` 时生效：
     - 持续有输出 -> `working`；输出停止超过阈值（如 2.5s）且最后 3 行匹配可配置审批/问答正则（`[y/N]`、`Allow?`、`Approve`、`Press Enter` 等）-> `needs_attention`；回到主提示符（OSC 133;A）-> `idle`。
  3. **Settings 内置“Agent 集成中心”**：
     - 在 Settings 新增 Tab 或区块，直接调用 `AgentHooks` 探测本机各 Agent 配置文件，展示“已安装 / 未安装 / 冲突”状态并提供一键安装/卸载/预览按钮。
  4. **Attention 与 Windows 通知升级**：
     - `NextAttentionOrder` 纳入 `State == SessionStates.Exited && ExitCode != 0` 的后台失败会话。
     - Windows 平台优先使用原生 Toast 通知（携带 `sessionId` 参数），点击激活主窗口并精准切换到该 `sessionId`；托盘气泡保留作为降级方案。增加 `PlaySoundOnAttention` 设置项。
- **验收标准 & 测试**：
  - 单元测试覆盖 `AgentHeuristicTracker` 状态转移、`Codex` notify 链式合并、以及 `NextAttentionOrder` 包含非零退出码会话。

---

## 4. Batch 3：远程运维、全局 Snippets 与团队配置（v0.4.x）

### WP-08：跨项目全局命令历史与增强型 Snippets

- **目标**：把 `Ctrl+Shift+P` 升级为高频命令发射台。
- **涉及文件**：
  - `src/TermFold.Data/Models.cs`（`CommandTemplate`）
  - `src/TermFold.Data/TermFoldStore.cs`
  - `src/TermFold.Desktop/MainWindow.Settings.cs`
  - `src/TermFold.Desktop/MainWindow.axaml.cs`
- **详细设计**：
  - `CommandTemplate` 新增 `Category`、`Pinned`、`ShortcutId` 字段；`ExpandCommandTemplate` 新增 `{clipboard}`、`{selection}` 以及交互占位符 `{{input:提示词|默认值}}`（命中时弹出轻量表单收集输入再注入）。
  - 命令面板支持前缀模式：`!`（Needs Attention，已有）、`#`（所有 Snippets/模板，按使用频次 + Pinned 排序）、`>`（跨项目最近执行过的命令历史，基于 OSC 133;B/C 捕获并持久化到 SQLite，自动过滤敏感前缀如含 `PASSWORD`/`TOKEN` 的行）。

### WP-09：SSH 增强、轻量 SFTP 侧边栏与端口转发 GUI

- **目标**：补齐远程开发高频痛点，覆盖 MobaXterm/Tabby 核心场景。
- **涉及文件**：
  - `src/TermFold.Data/ShellDiscovery.cs`
  - `src/TermFold.Data/SshConfigParser.cs`（新增）
  - `src/TermFold.Desktop/Controls/SftpSidebarPanel.axaml` / `.cs`（新增）
- **详细设计**：
  1. **SSH 配置解析与管理**：`SshConfigParser` 递归支持 `Include` 通配符；工具预设中为 SSH 类型增加可视化字段：Host、Port、User、IdentityFile、ProxyJump（跳板机）、`ServerAliveInterval`（默认 30s）及端口转发规则列表（`-L`/`-R`/`-D`）。
  2. **断线重连**：SSH 会话异常退出（如退出码 255）时，在窗格顶部弹出内联重连条（支持自动退避重连 3 次或一键重连）。
  3. **轻量 SFTP 侧边栏**：仅对 SSH 会话在右侧抽屉提供 SFTP 面板（可采用 `SSH.NET` 或复用系统 `sftp` 批处理封装），支持目录浏览、拖拽上传、右键下载；可选开关展示轻量远程主机 CPU/内存概览（默认关闭）。

### WP-10：WSL 工作目录映射与 OSC 7 识别

- **目标**：让 WSL 会话享受与原生 Shell 一致的目录继承与状态栏追踪。
- **涉及文件**：
  - `src/TermFold.Data/ShellDiscovery.cs`
  - `src/TermFold.Data/EnvironmentResolver.cs`
  - `src/TermFold.SessionHost/OscDirectoryTracker.cs`
- **详细设计**：
  - 启动 `wsl.exe -d <distro>` 时自动追加 `--cd <WindowsProjectDir>`（WSL 原生支持直接接收 Windows 路径）。
  - `OscDirectoryTracker` 识别 WSL 发行版发出的 OSC 7（`/mnt/c/...` -> `C:\...`，其他 Linux 路径保留 `\\wsl$\<distro>\...`），使状态栏和新建标签页继承目录生效。

### WP-11：项目级 `.termfold.json` 与输出触发器（Triggers）

- **目标**：支持团队仓库级共享配置与后台日志自动监控。
- **涉及文件**：
  - `src/TermFold.Data/ProjectManifest.cs`（新增）
  - `src/TermFold.SessionHost/TriggerMatcher.cs`（新增）
- **详细设计**：
  - 打开项目时若根目录存在 `.termfold.json`（只读加载，首次含可执行命令时弹安全信任确认，防供应链风险），自动加载项目推荐 `LayoutTemplate`、环境变量（不含密钥）、`WorktreeSetupCommand` 与 `Triggers`。
  - `TriggerMatcher` 在 `SessionHost` 输出流中按行匹配正则（带长度与频率限制防 ReDoS），命中后支持发出 `Attention` 通知或提取 URL（如 `http://localhost:5173`）显示为状态栏快捷打开链接。

---

## 5. 给执行 Agent 的标准任务派发模板

后续派发子 Agent 执行任意 WP 时，可直接引用以下模板：

```text
请严格按照 docs/roadmap-detailed-design.md 中的 [WP-XX] 规格进行开发：
1. 仅修改该 WP 涉及的文件，遵循第 0 节全局工程约束（AtomUI、三语 Strings.cs、AOT ProtocolJsonContext、向后兼容默认值）。
2. 为新增/修改的核心逻辑编写 xUnit 单元测试。
3. 完成后运行 `dotnet test tests\TermFold.Tests\TermFold.Tests.csproj` 确保全部测试通过，并汇报改动文件列表与测试结果。
```
