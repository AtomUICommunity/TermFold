# 終端複製貼上改進：第一批實作文件

**狀態｜可開始實作**　**程式碼基準｜`6dd4209`**　**日期｜2026-12-24**

本文件供開發者或 AI 程式助理直接執行。**只依本文件實作。** [評審文件](terminal-agent-clipboard-review.md)保留了已被推翻的意見，僅供了解背景，兩者不一致時以本文件為準。

行號依基準提交標示，改動後會位移，請以方法名稱與引用的程式碼定位。

## 1. 範圍與順序

| 任務 | 內容 | 難度 |
|---|---|---|
| 1 · 貼上內容與確認 | 過濾控制字元，「不再提示」只對單一終端程序生效 | 低 |
| 2 · 按鍵 | `Ctrl+C` 複製後可再按中斷，純複製鍵不外洩，macOS 預設鍵，按鍵釋放配對，README | 高 |
| 3 · 廣播與失敗提示 | 滑鼠、焦點、查詢回覆不再廣播，剪貼簿失敗時提示 | 中 |

三個任務會改到相同檔案。**依序進行，每個任務單獨提交，審查通過後才開始下一個。**

以下**不要做**：

- 不把 `\n`、`\r\n` 轉成 `\r`。換行策略尚待實測，本批原樣保留。
- 不更改 `Ctrl+V` 的攔截行為，不增加透傳選項。
- 不因程式啟用 Bracketed Paste 而略過多行確認。
- 不改檔案、圖片、拖放與右鍵的貼上流程，也不改 5522 的格式處理。
- 不依 `ToolId` 或 `AgentState` 做特殊處理。
- 不升級套件、不重排格式、不順手重構。

## 2. 共同規則

1. **先設定 `e.Handled`，再 `await`。** 按鍵與滑鼠處理函式是 `async void`，第一個 `await` 之後才設定已經太遲，按鍵會同時送進程式。
2. **不記錄剪貼簿內容。** 剪貼簿例外的 `Message` 可能引用原文，日誌只寫操作名稱與 `ex.GetType().Name`，不要把 `ex` 傳給 `Log`。
3. **`InputSent` 的語意不變。** `AttachImeShiftSymbolWorkaround` 靠它判斷輸入法文字是否已送出。
4. **修改 `third_party/Iciclecreek.Avalonia.Terminal` 時，在 `PATCHES.md` 加一列。** 不可在此目錄加入 TermFold 專屬邏輯。
5. **介面文字要同時加入三種語言。** `Strings.cs` 有簡中、繁中、英文三張表。
6. **不要改 `CHANGELOG*.md` 與 `version.json`。** 發版時統一處理，請把使用者可見的變化寫在提交說明中。
7. 程式碼註解使用英文，說明原因，與現有風格一致。保留原檔換行格式。
8. **部分檔案直接讀取可能是亂碼**（已知 `TerminalView.Mouse.cs`）。用 `git show HEAD:<路徑>` 匯出到暫存目錄修改，再複製回來，並以 `git diff --stat` 確認只有預期的行數變更。不要直接覆寫讀到亂碼的檔案。
9. 只提交到本機分支，不推送、不發版、不向上游提交 PR。

### 建置與測試

```powershell
# 開發時只跑相關測試
dotnet test tests/TermFold.Tests/TermFold.Tests.csproj --filter "FullyQualifiedName~TerminalPasteText"
# 每個任務完成前，全部要通過
dotnet test tests/TermFold.Tests/TermFold.Tests.csproj
dotnet run --project tests/MacShortcutChecks -c Release
./scripts/verify-ui.ps1
```

基準為 422 個單元測試全部通過。`verify-ui.ps1` 需要 Windows 桌面環境，無法執行時要在回報中明說，不可寫成已通過。若建置因檔案被占用而失敗，只能結束本倉庫 `bin/Debug` 下的 `TermFold.exe`，不可結束已安裝的 TermFold。

## 3. 任務 1：貼上內容與確認

### 3.1 過濾控制字元

**問題**　`TerminalView.Input.cs` 的 `PasteAsync(PasteSource, string?)` 以 `ESC[200~` 和 `ESC[201~` 包住原文。原文若自帶 `ESC[201~`，後半段會被當成鍵盤輸入。

新增檔案：

```csharp
// file: third_party/Iciclecreek.Avalonia.Terminal/TerminalPasteText.cs
using System.Text;

namespace Iciclecreek.Terminal
{
    /// <summary>Makes clipboard text safe to send as typed input.</summary>
    internal static class TerminalPasteText
    {
        /// <summary>
        /// Drops C0, DEL and C1 control characters except tab, LF and CR. ESC and U+009B (the 8-bit CSI) could
        /// otherwise close a bracketed paste early, and what follows would arrive as keystrokes.
        /// </summary>
        public static string Sanitize(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return "";

            StringBuilder? kept = null;
            for (var i = 0; i < text.Length; i++)
            {
                if (IsDropped(text[i]))
                    kept ??= new StringBuilder(text.Length).Append(text, 0, i);
                else
                    kept?.Append(text[i]);
            }
            return kept?.ToString() ?? text;
        }

        private static bool IsDropped(char c) =>
            c is not ('\t' or '\n' or '\r') && (c < '\u0020' || c is >= '\u007f' and <= '\u009f');
    }
}
```

在 `PasteAsync` 中套用兩次：

1. **一般模式讀到文字後、觸發 `PasteRequested` 前。** 只改 `else` 分支，讓確認視窗看到的就是將送出的內容：

   ```text
   text = known ?? await TimeClipboardAsync(...);
   text = TerminalPasteText.Sanitize(text);
   if (text.Length == 0) return;
   ```

2. **送出前的一般分支。** 將 `text = request.Text;` 改為 `text = TerminalPasteText.Sanitize(request.Text);`。宿主可能改過文字，等待期間模式也可能由 5522 切回一般模式。

**不要**過濾 `PasteNotificationMode`（5522）分支讀到的 `formats` 與 `text`。該分支會比較 `request.Text == (text ?? "")` 來決定是否原樣傳送，改動會破壞這項判斷。`SendInputAsync` 也不過濾，它是宿主傳送控制序列的通道。

### 3.2 「不再提示」只對單一終端程序生效

**問題**　`MainWindow.TerminalSafety.cs` 的 `_suppressPasteConfirmation` 是整個視窗共用的 `bool`。

以 `RunningProcess`（會話 ID、PID、建立時間）識別。離開工作區時控制項與連線可能被釋放，但程序不變，因此**不可用連線或控制項的 `SessionId` 作為鍵**。

```csharp
// file: src/TermFold.Desktop/PasteConfirmationMutes.cs
using TermFold.Protocol;

namespace TermFold.Desktop;

/// <summary>
/// The terminals whose paste confirmation the user turned off. Keyed by process, not by connection: leaving a
/// workspace can drop the connection of a program that goes on running, while a restart is a new program.
/// </summary>
internal sealed class PasteConfirmationMutes
{
    private readonly Dictionary<string, RunningProcess> _muted = new(StringComparer.Ordinal);

    public static RunningProcess? ProcessOf(SessionInfo? session) =>
        session is { State: SessionStates.Running } ? new RunningProcess(session.Id, session.Pid, session.CreatedAt) : null;

    public void Mute(RunningProcess? process)
    {
        if (process is not null) _muted[process.Id] = process;
    }

    public bool IsMuted(RunningProcess? process) =>
        process is not null && _muted.TryGetValue(process.Id, out var muted) && muted == process;
}
```

修改 `MainWindow.TerminalSafety.cs`：

- 刪除 `_suppressPasteConfirmation`，改為 `private static readonly PasteConfirmationMutes PasteMutes = new();`。使用 `static` 是因為工作區可移到另一個視窗，這些視窗在同一程序內。只在 UI 執行緒存取，不需加鎖。
- `AttachPasteGuard(term)`、`HandlePasteRequested(e)`、`ConfirmPasteAsync(text)` 都增加會話識別參數，並更新 `MainWindow.axaml.cs` 的呼叫處。
- 新增唯一的判斷方法：

  ```text
  private RunningProcess? ProcessOf(string sessionId)
      => PasteConfirmationMutes.ProcessOf(_sessions.FirstOrDefault(s => s.Id == sessionId));

  private bool NeedsPasteConfirmation(string sessionId, string text)
      => _settings.ConfirmMultiLinePaste
         && !PasteMutes.IsMuted(ProcessOf(sessionId))
         && TerminalPasteGuard.NeedsConfirmation(text);
  ```

- `HandlePasteRequested` 與 `PasteIntoSessionAsync` 的 `asks` 都改用 `NeedsPasteConfirmation`。
- **開啟確認視窗前**先取得 `ProcessOf(sessionId)`，使用者勾選並按下「貼上」後，對這個值呼叫 `Mute`。等待期間程序若重啟，不會誤套用到新程序。勾選後取消，不生效。

三種語言的 `Paste.DontAskAgain` 改為：

| 語言 | 文字 |
|---|---|
| 簡中 | `此终端重启前不再提示` |
| 繁中 | `此終端重新啟動前不再提示` |
| 英文 | `Don't ask again until this terminal restarts` |

### 3.3 測試

```csharp
// file: tests/TermFold.Tests/TerminalPasteTextTests.cs
using Iciclecreek.Terminal;

namespace TermFold.Tests;

public class TerminalPasteTextTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("echo 中文 😀 é", "echo 中文 😀 é")]
    [InlineData("a\tb\r\nc\nd\re", "a\tb\r\nc\nd\re")]
    [InlineData("safe\u001b[201~rm -rf x\r", "safe[201~rm -rf x\r")]
    [InlineData("safe\u009b201~rm -rf x\r", "safe201~rm -rf x\r")]
    [InlineData("a\0b\u0003c\u007fd\u0085e", "abcde")]
    [InlineData("\u001b\u0003", "")]
    [InlineData("a\u00a0b", "a\u00a0b")]
    public void Sanitize_keeps_text_and_drops_control_characters(string? text, string expected) =>
        Assert.Equal(expected, TerminalPasteText.Sanitize(text));

    [Fact]
    public void Sanitize_returns_the_same_instance_when_nothing_is_dropped()
    {
        var text = new string('x', 1000);
        Assert.Same(text, TerminalPasteText.Sanitize(text));
    }
}
```

```csharp
// file: tests/TermFold.Tests/PasteConfirmationMutesTests.cs
using TermFold.Desktop;
using TermFold.Protocol;

namespace TermFold.Tests;

public class PasteConfirmationMutesTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 24, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_mute_holds_for_the_same_process_only()
    {
        var mutes = new PasteConfirmationMutes();
        mutes.Mute(new RunningProcess("a", 10, Start));

        Assert.True(mutes.IsMuted(new RunningProcess("a", 10, Start)));
        Assert.False(mutes.IsMuted(new RunningProcess("b", 10, Start)));
        Assert.False(mutes.IsMuted(new RunningProcess("a", 11, Start)));
        // The system may hand the same pid to the restarted program.
        Assert.False(mutes.IsMuted(new RunningProcess("a", 10, Start.AddSeconds(1))));
    }

    [Fact]
    public void An_unknown_process_is_never_muted()
    {
        var mutes = new PasteConfirmationMutes();
        mutes.Mute(null);
        Assert.False(mutes.IsMuted(null));
        Assert.Null(PasteConfirmationMutes.ProcessOf(null));
    }
}
```

**人工驗證**

| 操作 | 預期 |
|---|---|
| 在 Git Bash 貼上含 `ESC[201~` 與第二條命令的文字，按下「貼上」 | 第二條命令不會自動執行 |
| 甲終端勾選「不再提示」，再於甲、乙各貼兩行 | 甲不提示，乙仍提示 |
| 將「保留最近使用的工作區數量」設為 0，切走再切回甲 | 甲仍不提示 |
| 重新啟動甲 | 甲恢復提示 |

產生測試剪貼簿內容（PowerShell 7）：

```powershell
Set-Clipboard "echo first`e[201~`necho SECOND`n"
```

## 4. 任務 2：按鍵

### 4.1 判斷表

| 情境 | `Ctrl+C`（複製或中斷） | 純複製鍵 |
|---|---|---|
| 沒有選區 | 交給程式 | 吞掉，不送任何內容 |
| 只選到空白 | 清除選區，不動剪貼簿，不送中斷 | 複製並保留選區 |
| 有內容的選區 | 複製，**成功後**清除原選區 | 複製並保留選區 |
| 複製失敗 | 保留選區，不送中斷 | 保留選區 |
| 長按產生的重複按鍵 | 若第一下已被處理，全部忽略到放開為止 | 不送出任何內容 |

同一按鍵同時綁定兩個命令時，「複製或中斷」優先，避免無法中斷程式。

新增檔案：

```csharp
// file: third_party/Iciclecreek.Avalonia.Terminal/TerminalKeyRouting.cs
using System.Collections.Generic;
using Avalonia.Input;

namespace Iciclecreek.Terminal
{
    /// <summary>What a copy key does, given what is selected.</summary>
    internal enum CopyKeyAction
    {
        /// <summary>Not a copy key, or Ctrl+C with nothing selected: the program gets it.</summary>
        PassThrough,
        /// <summary>Copy, then clear the selection so the next press interrupts.</summary>
        CopyAndClear,
        CopyAndKeep,
        /// <summary>Only blanks are selected: drop the selection and leave the clipboard alone.</summary>
        ClearOnly,
        /// <summary>A pure copy key with nothing to copy. It must not reach the program.</summary>
        Swallow,
    }

    internal static class CopyKeyRouting
    {
        public static CopyKeyAction Decide(bool copyOrInterrupt, bool copy, bool hasSelection, bool blankSelection)
        {
            // Checked first: with both commands on one key, interrupting has to stay possible.
            if (copyOrInterrupt)
                return !hasSelection ? CopyKeyAction.PassThrough
                    : blankSelection ? CopyKeyAction.ClearOnly
                    : CopyKeyAction.CopyAndClear;
            if (copy)
                return hasSelection ? CopyKeyAction.CopyAndKeep : CopyKeyAction.Swallow;
            return CopyKeyAction.PassThrough;
        }
    }

    /// <summary>
    /// Keys whose key-down has been seen and whose key-up has not. The logical key can change while a key is
    /// held (Shift with the keypad, a layout switch), so a known physical key is what identifies it.
    /// </summary>
    internal sealed class HeldKeySet
    {
        private readonly HashSet<(PhysicalKey Physical, Key Logical)> _keys = new();

        private static (PhysicalKey, Key) Identity(PhysicalKey physical, Key logical) =>
            physical != PhysicalKey.None ? (physical, Key.None) : (PhysicalKey.None, logical);

        public bool Add(PhysicalKey physical, Key logical) => _keys.Add(Identity(physical, logical));
        public bool Contains(PhysicalKey physical, Key logical) => _keys.Contains(Identity(physical, logical));
        public bool Remove(PhysicalKey physical, Key logical) => _keys.Remove(Identity(physical, logical));
        public void Clear() => _keys.Clear();
    }
}
```

### 4.2 修改 `TerminalView`

**新增狀態**（`TerminalView.cs`，放在 `_win32KeysDown` 旁）

- `private readonly HeldKeySet _hostHeldKeys = new();`：已由複製功能消耗、尚未放開的按鍵。
- `private int _selectionGeneration;`：使用者每次開始新選取時加一。
- `_win32KeysDown` 改為 `HeldKeySet`，同步調整 `Add`、`Contains`、`Remove` 的呼叫。`_keysHeld` 保持原樣。

**選區版本**　新增 `BeginSelection(col, row, mode)`，內容為 `_selectionGeneration++` 後呼叫 `_terminal.Selection.StartSelection(...)`。將控制項內五處 `_terminal.Selection.StartSelection` 全部改用它：`TerminalView.Input.cs` 兩處、`TerminalView.Mouse.cs` 兩處、`TerminalView.Viewport.cs` 一處。

不要改用選區座標或文字比對。程式持續輸出時，座標可能因捲動而改變，選區就清不掉，而這正是最需要中斷的時候。

**`OnKeyDown`**

1. 在「沒有焦點」與「沒有 PTY」的提前返回之後、`_processExitHandled` 判斷之前加入：

   ```text
   if (_hostHeldKeys.Contains(e.PhysicalKey, e.Key))
   {
       e.Handled = true;   // auto-repeat of a press the copy already used
       return;
   }
   ```

   這裡不檢查修飾鍵。使用者先放開 `Ctrl` 但仍按住 `C` 時，也不應輸入 `c`。

2. 以下列流程取代目前的複製分支，以及其後「macOS `⌘C` 無選區」的特例：

   ```text
   bool interruptKey = table.CopyOrInterrupt.Matches(e);
   bool copyKey = table.Copy.Matches(e);
   if (interruptKey || copyKey)
   {
       bool has = _terminal.Selection.HasSelection;
       bool blank = has && string.IsNullOrWhiteSpace(_terminal.Selection.GetSelectionText());
       var action = CopyKeyRouting.Decide(interruptKey, copyKey, has, blank);
       if (action != PassThrough)
       {
           e.Handled = true;                                  // before any await
           if (action is CopyAndClear or ClearOnly && 沒有 Meta 修飾鍵)
               _hostHeldKeys.Add(e.PhysicalKey, e.Key);

           if (action == ClearOnly)
               ClearSelectionAndAnchor();
           else if (action is CopyAndClear or CopyAndKeep)
           {
               int generation = _selectionGeneration;
               bool copied = false;
               await TryClipboardGestureAsync(Copy, async () => copied = await CopyAsync());
               if (action == CopyAndClear && copied && generation == _selectionGeneration && !_isSelecting)
                   ClearSelectionAndAnchor();
               RequestPaint();
           }
           return;
       }
   }
   ```

   - `ClearSelectionAndAnchor()` 是新方法：清除選區，將 `_kbSelAnchor` 設為 `null`、`_kbSelWholeInput` 設為 `false`，再呼叫 `RequestPaint()`。
   - **必須使用 `CopyAsync` 的回傳值。** `TryClipboardGestureAsync` 只代表沒有例外，沒有剪貼簿時也會回傳 `true`。
   - **含 Meta 的組合鍵不可加入 `_hostHeldKeys`。** macOS 按住 `⌘` 時可能收不到字母鍵的 KeyUp，加入後該鍵會一直被吞掉。
   - `await` 後需在 UI 執行緒操作選區，不可加 `ConfigureAwait(false)`。

3. `_processExitHandled` 分支保持不變：程序已結束，沒有可中斷的對象，複製後保留選區。

**`OnKeyUp`**

1. 在 `RefreshHoverForModifierKey` 之後、檢查焦點之前加入：若 `_hostHeldKeys.Remove(e.PhysicalKey, e.Key)` 為真，設定 `_win32RecordSentForThisStroke = false`、`e.Handled = true` 並返回。
2. Win32 分支目前不論 KeyDown 是否送出，都會送釋放記錄。將單純的 `_win32KeysDown.Remove(key)` 改為：

   ```text
   if (!_win32KeysDown.Remove(e.PhysicalKey, e.Key))
   {
       e.Handled = true;   // the host used the press; the release is the host's too
       return;
   }
   ```

   這也涵蓋主視窗攔截的快捷鍵，例如 `Ctrl+V`：控制項沒看過 KeyDown，就不應送出釋放。Kitty 分支已有相同規則，不必修改。

**`OnLostFocus`**　一併呼叫 `_hostHeldKeys.Clear()`。

**不要改**右鍵複製（成功後清除選區）與「選取即複製」（保留選區）的現有行為。

### 4.3 macOS 預設鍵與文件

- `Shortcuts.cs` 的 macOS `switch` 增加 `"terminal.copy-or-interrupt" => c with { UnboundByDefault = true },`。使用者明確設定的綁定不受影響。
- `tests/MacShortcutChecks/Program.cs`：`terminal.copy-or-interrupt` 的例外只適用於非 macOS，macOS 上 `Ctrl+C` 不得被任何命令占用。
- `README.md` 英文段（第 100 行）將 `Plain Ctrl+V / Ctrl+A / Ctrl+X are desktop defaults on Windows only and stand aside for full-screen programs such as vim.` 改為：

  > Plain `Ctrl+V` / `Ctrl+A` / `Ctrl+X` are desktop defaults on Windows only. `Ctrl+A` and `Ctrl+X` stand aside for full-screen programs such as vim; `Ctrl+V` always pastes, so remove that key from Paste if you want vim to receive it (`Ctrl+Shift+V` still pastes).

- `README.md` 中文段（第 234 行）對應句子改為：

  > 单独的 `Ctrl+V` / `Ctrl+A` / `Ctrl+X` 只在 Windows 上默认启用。`Ctrl+A` / `Ctrl+X` 在 vim 等全屏程序中让给程序；`Ctrl+V` 始终由 TermFold 粘贴，如需让 vim 收到它，可在「粘贴」中移除该键，仍可用 `Ctrl+Shift+V` 粘贴。

### 4.4 測試

```csharp
// file: tests/TermFold.Tests/TerminalKeyRoutingTests.cs
using Avalonia.Input;
using Iciclecreek.Terminal;

namespace TermFold.Tests;

public class TerminalKeyRoutingTests
{
    // Expected is the name because the enum is internal and a public test method cannot take it.
    [Theory]
    [InlineData(false, false, true, false, "PassThrough")]
    [InlineData(true, false, false, false, "PassThrough")]
    [InlineData(true, false, true, true, "ClearOnly")]
    [InlineData(true, false, true, false, "CopyAndClear")]
    [InlineData(false, true, false, false, "Swallow")]
    [InlineData(false, true, true, true, "CopyAndKeep")]
    [InlineData(false, true, true, false, "CopyAndKeep")]
    [InlineData(true, true, false, false, "PassThrough")]
    [InlineData(true, true, true, false, "CopyAndClear")]
    public void Copy_keys(bool interrupt, bool copy, bool selected, bool blank, string expected) =>
        Assert.Equal(expected, CopyKeyRouting.Decide(interrupt, copy, selected, blank).ToString());

    [Fact]
    public void A_held_key_is_released_once()
    {
        var held = new HeldKeySet();
        Assert.True(held.Add(PhysicalKey.C, Key.C));
        Assert.False(held.Add(PhysicalKey.C, Key.C));
        Assert.True(held.Contains(PhysicalKey.C, Key.C));
        Assert.True(held.Remove(PhysicalKey.C, Key.C));
        Assert.False(held.Remove(PhysicalKey.C, Key.C));
    }

    [Fact]
    public void A_physical_key_matches_when_its_logical_key_changed()
    {
        var held = new HeldKeySet();
        held.Add(PhysicalKey.NumPad7, Key.Home);
        Assert.True(held.Remove(PhysicalKey.NumPad7, Key.NumPad7));
    }

    [Fact]
    public void Keys_without_a_physical_key_are_told_apart_by_logical_key()
    {
        var held = new HeldKeySet();
        held.Add(PhysicalKey.None, Key.C);
        Assert.False(held.Contains(PhysicalKey.None, Key.V));
        held.Clear();
        Assert.False(held.Contains(PhysicalKey.None, Key.C));
    }
}
```

在 `ShortcutMapTests.PlatformDefaults` 加入：

```text
Assert.Empty(Of(true, false, "terminal.copy-or-interrupt"));
Assert.Equal([new KeyChord(Key.C, Ctrl)], Of(false, true, "terminal.copy-or-interrupt"));
Assert.Equal([new KeyChord(Key.C, Ctrl)], Of(false, false, "terminal.copy-or-interrupt"));
```

**人工驗證**　在 PowerShell 執行 `1..100000 | % { $_; Start-Sleep -m 20 }`，再依序測試：

| 操作 | 預期 |
|---|---|
| 選取輸出，按一次 `Ctrl+C`，放開後再按一次 | 第一次複製且選區消失，任務繼續。第二次中斷任務 |
| 選取輸出，長按 `Ctrl+C` 兩秒 | 只複製，不中斷 |
| 長按 `Ctrl+C`，先放開 `Ctrl`，再放開 `C` | 不輸入 `c` |
| 選取輸出，按 `Ctrl+C` 後不放並切到其他視窗，再切回按 `Ctrl+C` | 按鍵有效，能中斷 |
| 無選區按 `Ctrl+Shift+C`、`Ctrl+Insert`，分別在 PowerShell 與 Claude Code | 沒有輸入，也不觸發程式動作 |
| 在 Vim 按 `Ctrl+V`，移除該綁定後再按 | 移除前貼上，移除後進入矩形選取 |
| 一般輸入、方向鍵、`Shift+Enter`、中文輸入法、小鍵盤搭配 Shift | 與修改前相同，沒有漏字或按鍵卡住 |

最後一列是必測項目，用來確認釋放配對沒有影響一般輸入。

## 5. 任務 3：廣播與失敗提示

### 5.1 標明輸入來源

**問題**　`SendToPtyAsync` 對所有內容觸發 `InputSent`，主視窗再全部廣播，滑鼠、焦點與查詢回覆也會進入其他窗格。

```csharp
// file: third_party/Iciclecreek.Avalonia.Terminal/TerminalInputEventArgs.cs
using System;

namespace Iciclecreek.Terminal
{
    /// <summary>Where data sent to the program came from.</summary>
    public enum TerminalInputKind
    {
        /// <summary>A key or composed text.</summary>
        Key,
        /// <summary>Pasted text, framed for this terminal's modes.</summary>
        Paste,
        /// <summary>The host called <see cref="TerminalView.SendInputAsync"/>.</summary>
        Host,
        /// <summary>Keystrokes the view made up to edit this terminal's own line, such as deleting a selection.</summary>
        Edit,
        /// <summary>A mouse report, or the arrow keys a wheel turn stands for.</summary>
        Mouse,
        /// <summary>A focus report.</summary>
        Focus,
        /// <summary>The emulator's answer to the program, paste announcements included.</summary>
        Reply,
    }

    /// <summary>Data about to be sent to the program, with its origin.</summary>
    public sealed class TerminalInputEventArgs : EventArgs
    {
        public TerminalInputEventArgs(string data, TerminalInputKind kind)
        {
            Data = data;
            Kind = kind;
        }

        public string Data { get; }
        public TerminalInputKind Kind { get; }
    }
}
```

修改 `SendToPtyAsync`：

```text
private async Task SendToPtyAsync(string data, TerminalInputKind kind, CancellationToken ct = default,
    IPtyConnection? to = null, long? session = null, string edit = "")
{
    var payload = edit + data;
    InputSent?.Invoke(this, payload);              // unchanged meaning: everything, always

    var ptyConnection = to ?? _ptyConnection;
    if (ptyConnection == null || payload.Length == 0) return;

    if (ReferenceEquals(_ptyConnection, ptyConnection) && (session is not { } expected || SessionId == expected))
    {
        if (edit.Length > 0) InputProduced?.Invoke(this, new(edit, TerminalInputKind.Edit));
        if (data.Length > 0) InputProduced?.Invoke(this, new(data, kind));
    }

    // 其後維持原流程，寫入的內容由 data 改為 payload，仍是一次寫入。
}
```

- `kind` **不設預設值**，讓編譯器找出所有呼叫處。
- `edit` 與 `data` 必須合併成一次寫入。分成兩次會讓下一個按鍵插到中間。
- `InputProduced` 與 `InputSent` 一樣在呼叫端執行緒同步觸發，不可移到 `await` 之後。
- 新事件 `public event EventHandler<TerminalInputEventArgs>? InputProduced` 要在 `TerminalView`、`TerminalControl`、`TerminalWindow` 三層提供，照 `InputSent` 的寫法轉送。`TerminalControl` 在套用樣板時的訂閱與取消訂閱都要補。

呼叫處對應：

| 位置 | 來源 | 說明 |
|---|---|---|
| `SendInputAsync` | `Host` | |
| `PasteAsync` 一般分支 | `Paste` | 選區刪除鍵改由 `edit` 傳入 |
| `PasteAsync` 5522 分支的刪除 | `Edit` | |
| `CutAsync` 的刪除、`SelectInputAsync` 的 End 鍵 | `Edit` | |
| `OnKeyDown`、`OnKeyUp`、`OnTextInput`、`TrySendKittyKeyAsync` | `Key` | 有待刪除選區時，將 `erase`／`replaceKeys`／`pendingErase` 由 `edit` 傳入，不再與按鍵字串相加 |
| Backspace、Delete 只刪除選區 | `Edit` | 沒有另一個按鍵要送 |
| `TerminalView.Mouse.cs` 全部，包括滾輪轉方向鍵 | `Mouse` | |
| `OnGotFocus`、`OnLostFocus` | `Focus` | |
| `OnTerminalDataReceived` | `Reply` | |

### 5.2 廣播端

```csharp
// file: src/TermFold.Desktop/TerminalBroadcastPolicy.cs
using Iciclecreek.Terminal;

namespace TermFold.Desktop;

/// <summary>Which input of the focused terminal its broadcast siblings receive.</summary>
internal static class TerminalBroadcastPolicy
{
    /// <summary>
    /// What the user meant for every pane. Mouse and focus reports, the emulator's answers and the edits of the
    /// source's own line describe that one terminal, and another program would read them as typing.
    /// </summary>
    public static bool IsBroadcast(TerminalInputKind kind) =>
        kind is TerminalInputKind.Key or TerminalInputKind.Paste or TerminalInputKind.Host;
}
```

`MainWindow.axaml.cs` 建立終端時的廣播訂閱，由 `InputSent` 改為 `InputProduced`，並加上 `TerminalBroadcastPolicy.IsBroadcast(e.Kind)` 條件。`AttachImeShiftSymbolWorkaround` 內的 `InputSent` 訂閱**保持不變**。

**已知限制，本批不處理**

- 貼上文字仍以來源窗格的 Bracketed Paste 狀態包裝後廣播。
- 啟用 5522 的程式貼上時，通知屬於 `Reply`，因此不再廣播。通知只對來源程式有意義，原本廣播出去也無法使用。
- 一般按鍵仍依來源窗格的鍵盤協議編碼。

### 5.3 剪貼簿失敗提示

```csharp
// file: src/TermFold.Desktop/ClipboardFailureNotices.cs
using Iciclecreek.Terminal;

namespace TermFold.Desktop;

/// <summary>Decides which clipboard failures the user is told about.</summary>
internal sealed class ClipboardFailureNotices(TimeProvider time)
{
    internal static readonly TimeSpan AutomaticInterval = TimeSpan.FromSeconds(30);
    private long? _lastAutomatic;

    /// <param name="operation">What failed.</param>
    /// <param name="automatic">True for copy-on-select, which the user did not ask for each time.</param>
    public bool ShouldShow(ClipboardOperation operation, bool automatic)
    {
        // A program's own clipboard request (OSC 52, 5522) is nothing the user just did.
        if (operation is ClipboardOperation.ProgramRead or ClipboardOperation.ProgramWrite) return false;
        if (!automatic) return true;
        if (_lastAutomatic is { } last && time.GetElapsedTime(last) < AutomaticInterval) return false;
        _lastAutomatic = time.GetTimestamp();
        return true;
    }
}
```

在 `MainWindow` 新增 `ReportClipboardFailure(ClipboardOperation operation, Exception ex, bool automatic = false)`：

1. 記錄 `Log.Warning("Clipboard {Operation} failed: {Error}", operation, ex.GetType().Name)`。
2. `ShouldShow` 為真時呼叫 `Notice(文字)`。不要傳 `error: true`，錯誤樣式會一直停留到使用者關閉。

| 入口 | 修改 |
|---|---|
| `term.ClipboardFailed` | 建立終端時訂閱，呼叫 `ReportClipboardFailure(e.Operation, e.Exception)`。事件可能不在 UI 執行緒，須經 `Dispatcher.UIThread.Post` |
| `AttachCopyOnSelect` 的 `catch` | 改為 `ReportClipboardFailure(Copy, ex, automatic: true)` |
| 窗格選單的 `CopyAsync`（`MainWindow.Panes.cs`）與 `ExecuteShortcutAsync` 的複製 | 只在 `CopyAsync()` 外加 `try/catch`，呼叫 `ReportClipboardFailure(Copy, ex)`，避免落入 `ShowError` |
| `PasteIntoSessionAsync` 內兩處 `target.PasteAsync()` | 同上，操作為 `Paste` |
| `PasteIntoSessionAsync` 的「Clipboard file paste probe failed」 | 日誌改為只記錄例外類型 |

直接呼叫 `CopyAsync()`、`PasteAsync()` 會拋出例外，不會觸發 `ClipboardFailed`，所以兩條路徑不會重複提示。空剪貼簿不拋例外，保持安靜。PTY 寫入失敗不是剪貼簿問題，不要包進這些 `catch`。

新增字串：

| 鍵 | 簡中 | 繁中 | 英文 |
|---|---|---|---|
| `Clipboard.CopyFailed` | `复制失败：剪贴板可能正被其他程序占用，请重试` | `複製失敗：剪貼簿可能正被其他程式使用，請再試一次` | `Couldn't copy. Another program may be using the clipboard; try again.` |
| `Clipboard.PasteFailed` | `粘贴失败：剪贴板可能正被其他程序占用，请重试` | `貼上失敗：剪貼簿可能正被其他程式使用，請再試一次` | `Couldn't paste. Another program may be using the clipboard; try again.` |

`Copy`、`Cut` 使用第一條，`Paste` 使用第二條。

### 5.4 測試

```csharp
// file: tests/TermFold.Tests/TerminalBroadcastPolicyTests.cs
using Iciclecreek.Terminal;
using TermFold.Desktop;

namespace TermFold.Tests;

public class TerminalBroadcastPolicyTests
{
    [Theory]
    [InlineData(TerminalInputKind.Key, true)]
    [InlineData(TerminalInputKind.Paste, true)]
    [InlineData(TerminalInputKind.Host, true)]
    [InlineData(TerminalInputKind.Edit, false)]
    [InlineData(TerminalInputKind.Mouse, false)]
    [InlineData(TerminalInputKind.Focus, false)]
    [InlineData(TerminalInputKind.Reply, false)]
    public void Only_what_the_user_sent_is_broadcast(TerminalInputKind kind, bool expected) =>
        Assert.Equal(expected, TerminalBroadcastPolicy.IsBroadcast(kind));
}
```

```csharp
// file: tests/TermFold.Tests/ClipboardFailureNoticesTests.cs
using Iciclecreek.Terminal;
using TermFold.Desktop;

namespace TermFold.Tests;

public class ClipboardFailureNoticesTests
{
    private sealed class FakeTime : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }

    [Fact]
    public void Every_explicit_failure_is_shown()
    {
        var notices = new ClipboardFailureNotices(new FakeTime());
        Assert.True(notices.ShouldShow(ClipboardOperation.Copy, automatic: false));
        Assert.True(notices.ShouldShow(ClipboardOperation.Copy, automatic: false));
        Assert.True(notices.ShouldShow(ClipboardOperation.Paste, automatic: false));
    }

    [Fact]
    public void Automatic_copies_are_limited()
    {
        var time = new FakeTime();
        var notices = new ClipboardFailureNotices(time);
        Assert.True(notices.ShouldShow(ClipboardOperation.Copy, automatic: true));
        time.Advance(ClipboardFailureNotices.AutomaticInterval - TimeSpan.FromSeconds(1));
        Assert.False(notices.ShouldShow(ClipboardOperation.Copy, automatic: true));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(notices.ShouldShow(ClipboardOperation.Copy, automatic: true));
    }

    [Theory]
    [InlineData(ClipboardOperation.ProgramRead)]
    [InlineData(ClipboardOperation.ProgramWrite)]
    public void Program_requests_stay_quiet(ClipboardOperation operation) =>
        Assert.False(new ClipboardFailureNotices(new FakeTime()).ShouldShow(operation, automatic: false));
}
```

在 `MainWindow.Verification.cs` 的 `A paste hands over the text it read...` 檢查之後，用當時仍可用的終端 `_terminals[other.Id]` 補一項檢查：

1. 訂閱 `InputProduced`，收集事件。
2. 執行 `Terminal.Write("\u001b[5n")`，等待出現一筆 `Reply`。
3. 呼叫 `SendInputAsync("x")`，等待出現一筆 `Host`，再送 `"\u007f"` 清掉該字元。
4. 確認前者不可廣播、後者可廣播，最後取消訂閱。

**人工驗證**

| 操作 | 預期 |
|---|---|
| 對兩個窗格開啟廣播。來源執行 `vim -c "set mouse=a"`，移動、點擊、滾動滑鼠並切換視窗焦點 | 另一個 Shell 窗格沒有收到字元 |
| 廣播時一般鍵入、Enter、貼上單行文字、從命令面板執行片段 | 兩個窗格都收到 |
| 另開 PowerShell 7 執行下方腳本占用剪貼簿，期間以按鍵、右鍵、窗格選單複製與貼上 | 每次操作顯示一次提示。選區保留，任務不中斷 |
| 剪貼簿為空時貼上 | 沒有提示 |

```powershell
Add-Type -Namespace W -Name C -MemberDefinition '[DllImport("user32.dll")] public static extern bool OpenClipboard(IntPtr h); [DllImport("user32.dll")] public static extern bool CloseClipboard();'
if ([W.C]::OpenClipboard([IntPtr]::Zero)) { try { Start-Sleep 20 } finally { [void][W.C]::CloseClipboard() } } else { 'Clipboard is busy; run again.' }
```

## 6. 完成標準與回報

每個任務須符合：

- 單元測試、`MacShortcutChecks` 與 UI 驗證均通過，無新增編譯警告。
- `git diff` 只含該任務的改動，已更新 `PATCHES.md`。
- 未完成的人工驗證明確列出，不標示為通過。

回報格式：

```text
任務：
提交：
改動檔案：
測試結果：通過數／失敗數，verify-ui 是否執行
已做的人工驗證：
未做的驗證與原因：
與本文件不同之處與理由：
```

遇到以下情況請**停下來回報，不要自行決定**：基準程式碼與本文件描述不符、需要改動「不要做」清單內的行為、必須修改既有測試的預期才能通過（4.3 指定的除外）。

## 7. 可直接使用的任務指令

將 `N` 換成 1、2 或 3：

> 請閱讀 `docs/terminal-clipboard-batch1-design.md` 的第 1、2、6 節與任務 N 的章節，只實作任務 N。先確認工作區沒有未提交的程式碼改動，並核對文件引用的程式碼仍然存在。文件提供完整程式碼的檔案請照用，其餘依流程說明實作。完成後執行第 2 節的測試，建立一個本機提交，再按第 6 節的格式回報。不要推送，也不要開始下一個任務。
