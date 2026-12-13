# Windows Terminal 键位差距与验收

依据：[Windows Terminal 默认配置](https://github.com/microsoft/terminal/blob/main/src/cascadia/TerminalSettingsModel/defaults.json) 的 `keybindings`（不是所有 `actions` 都有默认键）；[WezTerm 默认键位](https://wezterm.org/config/default-keys.html)、[Zellij 默认绑定](https://zellij.dev/documentation/keybindings.html) 为补充参考。配合 [竞品分析](competitive-analysis.md)、[深度核验](competitive-deep-dive.md) 与 [执行清单](optimization-backlog.md) 阅读。TermFold 的工作区对应标签，工具预设不是 Windows Terminal 的 profile。

|级别|Windows Terminal|TermFold 行为与边界|
|---|---|---|
|P0|Ctrl+Alt+1…8、Ctrl+Alt+9|保留前八个定位；新增 9 及小键盘 9 定位当前项目的最后一个工作区，空列表不创建会话。|
|P0|Ctrl+Shift+Space|打开现有工具选择流程，非 WT 原生下拉。Ctrl+Space 留给输入法和终端。|
|P0|Ctrl+小键盘加、减、0|复用当前终端字号命令。主绑定改键后不再抢占旧别名；显式自定义优先。|
|P0|Alt+Shift+加/减、Alt+方向、Alt+Shift+方向|左右/上下分屏、移动焦点、调整比例。TermFold 分屏新建 Shell，并非 WT 复制 profile。面板与按键走同一动作。|
|P0|Ctrl+Shift+P、Ctrl+Tab、Ctrl+Shift+Tab|命令面板补齐项目内工作区切换、窗格导航和调宽、历史翻页、字号、全屏。保留 `!`、`！` 过滤。|
|P0|Ctrl+C 无选区|窗口默认不拦截，交由终端。未改写控件自身复制、粘贴或中断处理；不能将窗口级测试当作 PTY 中断验证。|
|P1|Ctrl+Shift+1…9、Ctrl+Shift+N|待确定稳定的工具排序和多窗口模型，避免顺序变化时误启动；当前 N 创建工作区。|
|P1|Ctrl+Shift+上/下、A、K|逐行滚动、全选、清屏须确认控件的回滚缓冲、替代屏幕和选区 API，再验证 TUI 不被破坏；不以发送 Shell 指令模仿。|
|P2|跨标签移动分屏、独立窗口|先明确所有权、焦点与持久化规则；不把 WezTerm 的 Leader 或 Zellij 的模式键当作 WT 默认。|

验证入口：构建 `-p:VerifyUi=true` 后隔离运行 `--verify-ui`。检查自定义覆盖、别名释放、Ctrl+C 与 Ctrl+Space 透传、面板命令；另需实测多项目末标签、输入法组合输入、选区复制和终端中断。文档不宣称完全兼容 WT。
