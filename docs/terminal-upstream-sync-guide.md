# 终端底层控件定期同步与优化指南

> 本文档沉淀了 TermFold 针对 `third_party/Iciclecreek.Avalonia.Terminal` 的上游同步与竞品对照经验，用于后续定期巡检、同步上游修复及吸收业界最佳实践。

---

## 一、长期跟踪的三大参考源

| 仓库 | 定位 | 重点关注内容 |
| :--- | :--- | :--- |
| **[tomlm/Iciclecreek.Avalonia.Terminal](https://github.com/tomlm/Iciclecreek.Avalonia.Terminal)** | 上游源库（当前基线 `4.2.1` + 本地补丁） | `XTerm.NET` / `Porta.Pty` 版本升级、资源泄漏修复、鼠标/键盘/滚动边界 Bug、新增外观旋钮（如 `AdjustCellWidth`、`FontFeatures`） |
| **[Devolutions/devolutions-terminal](https://github.com/Devolutions/devolutions-terminal)** | 同栈工业级标杆（C# + Avalonia + Skia） | 对齐 Windows Terminal 的 VT 模式（`DECSET 1007 / 2026`、`DECRQM`）、`Win32InputMode` 死键/IME 处理、高吞吐刷新与输入优先级调度、ConPTY 兼容 |
| **[IvanJosipovic/AvaloniaTerminal](https://github.com/IvanJosipovic/AvaloniaTerminal)** | 同引擎参考库（Avalonia + `XTerm.NET`） | `XTerm.NET` API 用法与边界规避、选区边缘自动滚动、Sixel/Kitty 图像渲染、Mintty OSC 7771 字形覆盖查询 |

---

## 二、已沉淀的核心经验与避坑原则

1. **大流量刷屏不能饿死用户输入**
   - 终端渲染节流器（`TerminalRenderThrottle.cs`）必须使用 `DispatcherPriority.Input`（而非 `Normal` / `Render`），否则持续 PTY 输出会把 `Ctrl+C` 与指针事件堵在队列后面。
   - 避免在节流回调里每帧 `Task.Delay` 分配 `async` 状态机，改用可复用的 `DispatcherTimer`。
2. **备用屏幕（Alternate Screen）默认补齐 Alternate Scroll**
   - `opencode`、`less`、`git log` 等 TUI 在备用屏且未开启 Mouse Tracking 时，需将滚轮自动转为 `UpArrow` / `DownArrow`（通过 `_terminal.GenerateKeyInput` 遵循当前终端模式），并保留 `Shift + Wheel` 给宿主强制绕过。
3. **非托管渲染资源必须显式释放**
   - Skia / Avalonia 的临时测量 `GlyphRun`（如 fallback 字体墨迹测量 `probe`）必须使用 `using var`，防止长时间运行后原生内存泄漏。
4. **Faint（SGR 2）文本不要强切 `FontWeight.Thin`**
   - AI Agent 思考/次要信息常用 SGR 2，强切 `Thin` 在带 Thin 字重的字体下会细到看不清，保持正常字重仅用 `FaintOpacity` 降透明度效果最佳。
5. **所有本地补丁必须登记 `PATCHES.md`**
   - 每次修改 `third_party/Iciclecreek.Avalonia.Terminal/` 后，必须在 `third_party/Iciclecreek.Avalonia.Terminal/PATCHES.md` 登记原因与是否可回馈上游，避免未来升级上游时静默覆盖。

---

## 三、待后续定期同步的候选优化项

- [ ] **上游 `Iciclecreek` (`4.3.0+` / `XTerm.NET 3.0.5`)**：
  - 鼠标和弦防抢占（`_selectingButton` 绑定指针与按键，避免第二按键劫持拖选）
  - `NoteNormalReturn` / `ApplyOutputScroll`（从备用屏返回主屏时精准保留原滚动位置）
  - `ScrollToBottomTriggers.Keystroke` 与重映射按键释放修饰符修复
  - 评估升级 `XTerm.NET` `3.0.3 -> 3.0.5` 与 `Porta.Pty` `2.2.4 -> 2.2.5`
- [ ] **`avalonia-terminal`**：
  - 80ms 边缘拖选自动滚动定时器（拖选超出上下边界并停住鼠标时按距离加速滚动）
  - Mintty `OSC 7771` 字体字形覆盖查询（供 TUI 宽度探测工具使用）
- [ ] **`devolutions-terminal`**：
  - `Win32InputMode` 下死键（Dead-key）组合延后至 `OnTextInput` 提交
  - 显式 `DECSET 1007`（Alternate Scroll）开关与 `DECRQM` 模式查询应答

---

## 四、定期同步标准操作流程（SOP）

```powershell
# 1. 浅克隆或更新临时参考目录（不污染仓库工作区）
$ref = "$env:TEMP\term-ref"
# 对 iciclecreek / devolutions-terminal / avalonia-terminal 执行 git pull 或重新 clone --depth 20

# 2. 查看上游自上次同步后的新提交
git -C "$ref\iciclecreek" log -n 20 --oneline

# 3. 逐项评估并合入 third_party/Iciclecreek.Avalonia.Terminal/
# 4. 更新 third_party/Iciclecreek.Avalonia.Terminal/PATCHES.md
# 5. 全量回归测试与桌面端构建验证
dotnet test tests\TermFold.Tests\TermFold.Tests.csproj
dotnet build src\TermFold.Desktop\TermFold.Desktop.csproj
```
