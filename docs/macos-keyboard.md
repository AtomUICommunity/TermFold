# macOS 键盘与窗口验收

macOS 默认使用 Command（⌘）。按键编辑器支持 `Cmd`、`Command`、`Meta` 和 `Win`，也接受 `⌃`、`⌥`、`⇧`、`⌘` 符号。用户已有改键优先于内置默认值。Windows 和 Linux 沿用原来的默认键位。

|操作|默认键|
|---|---|
|当前工作区新终端、新工作区|⌘T、⌘N|
|关闭当前终端并结束进程、重开最近关闭|⌘W、⇧⌘T|
|左右分屏、上下分屏|⌘D、⇧⌘D|
|当前项目第 1 至 8 个工作区、最后一个工作区|⌘1 至 ⌘8、⌘9|
|查找终端内容、筛选项目、命令面板|⌘F、⇧⌘F、⇧⌘P|
|终端复制、粘贴|⌘C、⌘V|
|字号放大、缩小、重置|⌘+、⌘-、⌘0|
|设置、全屏、退出|⌘,、⌃⌘F、⌘Q|

运行 `dotnet run --project tests/MacShortcutChecks -c Release` 在任意平台核对两种默认键表是否有重复、符号能否往返解析和终端控制键是否被窗口默认键占用。模拟测试不等于 macOS 原生窗口验证。

## 标题栏源码核查

TermFold 使用 `atom:Window` 和左右附加内容，不自行绘制系统按钮。根据 AtomUI.Desktop.Controls 6.3.5 的 NuGet 元数据，实际源码提交为 `3d1a78e4d2fe5c42464c1c2799c50146ed158cce`（tag `v6.3.5`）。与 6.3.3 相比，这几处只改了标题栏的填充色与标题颜色，系统按钮的布局逻辑没有变化：

- [WindowTitleBarTheme.axaml](https://github.com/AtomUI/AtomUI/blob/3d1a78e4d2fe5c42464c1c2799c50146ed158cce/src/AtomUI.Desktop.Controls/WindowTitleBar/Themes/WindowTitleBarTheme.axaml#L200) 为 macOS 单独选择模板；[macOS 布局策略](https://github.com/AtomUI/AtomUI/blob/3d1a78e4d2fe5c42464c1c2799c50146ed158cce/src/AtomUI.Desktop.Controls/WindowTitleBar/Strategies/MacOSWindowTitleBarLayoutStrategy.cs) 负责平台布局。
- [Window.ConfigureMacOsWindow](https://github.com/AtomUI/AtomUI/blob/3d1a78e4d2fe5c42464c1c2799c50146ed158cce/src/AtomUI.Desktop.Controls/Window/Window.cs#L2100) 检查系统按钮可见性，设置标准按钮布局并读取 `NSWindowButton.CloseButton` 原生坐标。窗口打开和大小改变会重新排版。因此保留框架的标准按钮，不叠加自绘红黄绿按钮或固定左边距。

以上是实现依据，不是发行包的屏幕截图或真机验证结果。

## 真机待验收

1. 在 Intel 和 Apple Silicon 的正式应用包中检查左上角红黄绿按钮与标题、搜索等操作没有重叠。窗口控制由 AtomUI 模板提供，快捷键改动不改变系统装饰或按钮位置。
2. 对比系统菜单和窗口处理的 ⌘Q、⌘W、⌃⌘F 是否只触发一次；测试绿色按钮切换原生全屏、最小化恢复和关闭窗口后后台会话状态。
3. 终端选区与输入框分别验证 ⌘C、⌘V；无选区时用真实 PTY 检查 ⌃C 中断、⌃D、⌃L、⌃Z。窗口级没有绑定不等于终端控件一定透传。
4. 在快捷键设置修改 ⌘T，重启后检查自定义键生效；切回默认值并验证中文输入法和不同键盘布局。
