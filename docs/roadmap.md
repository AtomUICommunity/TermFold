# TermFold 版本与交付规划

当前源码版本：**0.3.4-preview.4**（基于 .NET 10 / Avalonia 12.2.2 / AtomUI 6.4.0-preview.2，已完成多窗口拆窗、OSC 133 命令块、Git Diff 抽屉与 Worktree Merge/Rebase/PR 闭环、SSH/SFTP 在线编辑回传与跨平台子进程 SSH 检测、`Ctrl+K` 行内 AI 命令浮条、`OSC 9;4` 窗格进度条、原生 Win32 通知点击直达、`termfold mcp` stdio 服务及 Claude/Codex/Gemini CLI Hook 集成，见 [version.json](../version.json) 与 [CHANGELOG.md](../CHANGELOG.md)）。具体待办与工程质量追踪以 [优化执行清单](optimization-backlog.md) 为准。

## 版本递增规则

- `X.Y.Z-preview.N`：同一目标版本的第 N 个预览版；例如 preview.2 晚于 preview.1。
- `X.Y.Z`：经过安装、升级与回归验收的正式版本，晚于同号的所有 preview。
- `Z` 增加：修复问题和小范围兼容性调整。
- `Y` 增加：提供一组完整的新功能；当前 0.x 阶段也保持配置迁移和数据兼容。
- `X` 增加：重大产品阶段或兼容性变化，暂不预设 1.0 日期。
- 根目录 version.json 是版本唯一来源；tag 为 `v` 加版本号。只有实际准备生成新版本时才修改版本号。
- 每个版本使用独立产物目录，不按目录修改时间猜测最新版，不用 final/r2/r3 表示发布版本。

## 按版本递增的内容

| 版本 | 状态 | 主题 | 交付内容 | 验收门槛 |
|---|---|---|---|---|
| 0.1.0-preview.1 | 已交付 | 产品化基线 | TermFold 品牌与透明图标；AtomUI NuGet；独立工作区与分屏持久化；目录菜单；尺寸/透明度快捷键；自绘弹窗；旧数据迁移；双平台自包含包与更新链 | 已通过 Data 43 项、Windows UI 24 项、更新器 26 项、通道比较 7 组及双平台 PTY；Linux 解包与 WSLg 启动通过 |
| 0.1.0-preview.2 | 源码已整改，待发布验收 | 恢复与退出体验 | 历史窗格和工作区恢复、单格/全部重启；退出策略；加载 Shell profile；数据目录隔离；关闭确认；后台受控停止、状态脏写与日志轮转；输出断线自动重连（偏移去重、缺口语义明确）；OSC 7 跟随目录；Windows UI 验收接入 CI | 已通过 Windows UI 26 项、数据 65 项、PTY 78 项及 Inno 编译；尚待干净 Windows 安装/卸载、旧版本升级保留数据及云端 CI |
| 0.1.0-preview.3 | 规划 | 终端状态可见性（协议 v2） | 事件推送替代轮询；OSC 0/2 自动标题 + OSC 133 命令边界；agent 三态与注意力色点；托盘通知；`ResumeArguments` 真正接线（区分「重跑原命令」与「续接会话」）；中文输入法专项验证与修复 — 对应 TF-P0-1 ~ TF-P0-4 | 退出 ≤200 ms 反映；空闲 CPU ≤0.1%；老 shell 显示 unknown 不误报；resume 按窗格独立生效；IME 5 场景通过（见 [optimization-backlog.md](optimization-backlog.md) §2） |
| 0.1.0-preview.4 | 规划 | 可编程与协作 | `termfold` CLI 控制面（list/new/send/wait/events）；`TERMFOLD_SESSION_ID` 身份注入与 hook 安装器；注意力收件箱；重开最近关闭与历史 resume；命令模板（三级作用域）；内存治理与路径健康检查 — 对应 TF-P1-1 ~ TF-P1-7 | 命令与 GUI 状态一致；`wait` 超时语义明确；hook 可预览可卸载；合计 WorkingSet ≤280 MB |
| 0.1.0 | 规划 | 第一版稳定发行 | 收敛预览反馈；冻结核心交互与数据格式；补齐安装、升级、卸载、更新通道的端到端验收；发布正式通道 | Windows 完整 UI 与安装升级验收；Linux 完整桌面交互验收，超出当前仅启动检查；配置迁移与双平台 PTY 回归；远端 CI 实际通过 |
| 0.1.1 | 规划 | 稳定版维护 | 优先修复 0.1.0 用户反馈、平台兼容性与资源泄漏；保持使用习惯和数据格式稳定 | 每个修复有对应复现及验证；升级与回滚说明清晰 |
| 0.2.0 | 规划 | 可复用工作区 | 平铺预设（grid/tall/fat/stack）；命名布局模板与会话快照；用户主动保存/加载与导入/导出；工具启动配置复用 — 对应 TF-P2-1、TF-P2-2 | 区分自动布局持久化与用户模板；导入校验与路径提示；不隐式导出凭据；模板跨目录复用 |
| 0.3.0 | 规划 | 交互密度 | 广播输入（默认关闭且状态可辨）；标题栏内嵌工作区标签条（零额外高度）；快捷键自定义与冲突检测；Windows Terminal 键位 1:1 补齐 — 对应 TF-P2-3 ~ TF-P2-6 | 广播对象清楚且默认关闭；标签条不增加标题栏高度；键位改绑后所有入口一致；补齐后对外才可用"1:1"表述 |

建议按表从上往下推进。每个条目的状态、验收口径与成本见 [优化执行清单](optimization-backlog.md)（TF-P0/P1/P2 编号）——**版本表只描述节奏，不重复记录明细**。首个稳定版优先解决安装、升级和日常终端体验，远程服务、内置编辑器、大型 AI 编排不纳入近期交付（不做清单及复审条件见优化执行清单 §5）。NativeAOT 保留为可选部署优化，不作为自包含版本稳定发行的前置条件；正式 AOT 使用修补后的 SDK，Linux AOT 另行验收。

## 产物布局

```text
artifacts/
  README.md                         # 当前交付入口与历史目录说明
  releases/
    0.1.0-preview.1/
      README.md                     # 该版本说明
      packages/                     # 安装包、SHA256、preview.json
    0.1.0-preview.2/                 # 实际构建该版本时生成，不提前放旧包
    0.1.0-preview.3/
    0.1.0-preview.4/
    0.1.0/
```

`package.ps1` 按指定或当前版本写入 `releases/<version>/packages`，`create-channel-manifest.ps1` 和发布 CI 使用同一路径。每个平台的文件名同时包含版本和 RID。历史已交付包保留；源码有变化并准备交付时递增版本，不把新代码的二进制覆盖到旧版本归档。发布工作流仍支持失败重试，版本归档规则属于发布操作约定，并非文件系统写保护。

当前仅有 0.1.0-preview.1 是实际归档版本。上表与目录示例中的其他版本不代表已有安装包。
