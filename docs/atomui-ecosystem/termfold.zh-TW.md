# AtomUI 生態專案收錄稿：TermFold（繁體中文）

分隔線以下為詳情頁內文，可整段貼上。

---

以 Avalonia 與 AtomUI 打造的跨平台多 Agent 終端機工作台，關閉介面後工作階段仍持續執行，把分割窗格、待處理提醒、Git 審閱與 SSH/SFTP 收進同一個視窗，並可透過 CLI 與 MCP 編排。

TermFold 是為平行任務與 AI 程式設計 Agent 打造的桌面終端機工作台。同時開著幾個 Agent、一個開發伺服器和一連串建置任務時，它幫你解決兩件事：哪個窗格在等你，以及關掉視窗後任務還在不在。

它把介面與終端機行程分開。所有工作階段都在獨立的背景宿主中執行，結束介面後，建置、開發伺服器和 Agent 照常運作，再次開啟就能接著看。介面以 .NET 10、Avalonia 12 與 AtomUI 6.4 建置，發布套件以 Native AOT 編譯，不需要另外安裝 .NET 執行階段。

## 核心能力

- **介面結束，任務不停**：選擇「結束介面」只會關閉視窗，工作階段留在背景宿主中繼續執行；重新開啟後會自動重新連線，並重播最近的輸出。
- **「需要你」收件匣**：等待輸入或執行失敗的工作階段會集中到側邊欄，`Ctrl+Shift+J` 直達下一個；背景終端機可傳送系統通知，在 Windows 上點擊即可跳到對應窗格。
- **面向 AI Agent**：內建 Claude Code、Codex、Gemini CLI、OpenCode、Aider 與 Copilot CLI 預設。前三者安裝整合後會回報每輪狀態與工作階段 ID，重新啟動電腦後仍能接續原本的對話。
- **可程式化的 CLI 與 MCP**：用 `termfold` 命令列出、新增、讀取、寫入和等待工作階段；`termfold mcp` 把工作階段工具提供給支援 MCP 的 Agent。
- **工作區與分割窗格**：依專案目錄組織工作區，支援巢狀分割、拖曳重排、單一窗格放大、廣播輸入和多視窗。
- **Git 審閱與 Worktree**：在側滑抽屜裡檢視 Diff、暫存和提交，也能把 Diff 直接傳給 Agent；平行任務可放進獨立 worktree，完成後合併或建立 PR。
- **SSH 與 SFTP**：自動讀取 `~/.ssh/config`，在終端機旁開啟 SFTP 檔案欄，支援拖曳上傳、本機編輯後自動回傳和斷線重連；Windows 上同時支援 WSL 與 Git Bash。

## 功能展示

下圖是一個日常開發工作區：左側執行測試並用 `termfold list` 檢視工作階段，右上是開發伺服器，右下的發布腳本停在部署確認處。腳本用一條 `termfold notify --attention` 發出提醒，側邊欄的「需要你」隨即出現它的入口。

![TermFold 工作區](https://cdn.jsdelivr.net/gh/AtomUICommunity/TermFold@main/docs/atomui-ecosystem/images/zh-TW/01-workspace.png)

*圖 1：三個工作階段並排執行，等待確認的發布腳本出現在側邊欄「需要你」中。*

工作區多了以後，按住 `Ctrl` 再按 `Tab` 會彈出切換卡片，最近用過的排在前面。每張卡片畫出該工作區的分割佈局，列出其中的終端機，等待處理的工作階段以橙色標記；放開 `Ctrl` 即切換，按 `↑` / `↓` 還能換到其他專案。

![工作區切換卡片](https://cdn.jsdelivr.net/gh/AtomUICommunity/TermFold@main/docs/atomui-ecosystem/images/zh-TW/05-workspace-switcher.png)

*圖 2：按住 `Ctrl+Tab` 預覽每個工作區的佈局與狀態，不用逐一切過去找。*

點擊狀態列的分支名稱，右側會滑出 Git 審閱抽屜。看完變更可以直接暫存、提交，或把 Diff 傳給正在執行的 Agent。

![Git Diff 審閱](https://cdn.jsdelivr.net/gh/AtomUICommunity/TermFold@main/docs/atomui-ecosystem/images/zh-TW/02-git-review.png)

*圖 3：不離開終端機就能檢視 Diff、暫存和提交。*

常用操作都在指令面板裡。輸入 `!` 檢視待處理的工作階段，`#` 尋找命令範本，`>` 搜尋歷史命令。

鍵位貼近 Windows Terminal 的習慣：`Ctrl+Shift+P` 開啟指令面板，`Alt+Shift++` / `Alt+Shift+-` 分割窗格，`Ctrl+K` 用自然語言產生命令。所有快速鍵都可以自訂，macOS 使用對應的 `⌘` 鍵位，完整清單請見儲存庫 README。

![指令面板](https://cdn.jsdelivr.net/gh/AtomUICommunity/TermFold@main/docs/atomui-ecosystem/images/zh-TW/03-command-palette.png)

*圖 4：指令面板集中了分割窗格、新增終端機、搜尋和工作階段操作。*

介面提供 5 套配色，深色與淺色隨時切換，終端機配色會一起變化。

![淺色主題](https://cdn.jsdelivr.net/gh/AtomUICommunity/TermFold@main/docs/atomui-ecosystem/images/zh-TW/04-light-theme.png)

*圖 5：同一工作區在淺色主題下的顯示。*

## 運作方式

```text
TermFold.Desktop（Avalonia + AtomUI） ──┐
termfold CLI / MCP（腳本與 Agent）    ──┼──▶ TermFold.SessionHost ──▶ Shell / Agent / SSH
                                        │     獨立背景行程，持有全部 PTY
        具名管道（Windows）/ Unix Socket ┘
```

介面和 CLI 透過同一套本機協定存取工作階段宿主，因此腳本寫入終端機時不會和介面搶占連線。宿主解析標準 OSC 序列，從中取得工作目錄、命令邊界、結束碼、進度和 Agent 狀態，不需要擷取畫面或猜測螢幕內容。

## 快速開始

從 [Releases](https://github.com/AtomUICommunity/TermFold/releases) 下載安裝套件，加入一個專案目錄即可新增終端機。需要讓 Agent 回報狀態時，先預覽再安裝整合：

```powershell
termfold integration install claude --preview
termfold integration install claude
```

在腳本或另一個 Agent 中操作工作階段：

```powershell
termfold list --compact
termfold new --split . --dir right -- npm run dev
termfold send <session-id> "dotnet test" --enter
termfold wait <session-id> --state idle --timeout 120
termfold read <session-id> --lines 40
```

從原始碼建置需要 .NET 10 SDK 與 PowerShell 7：

```powershell
dotnet build TermFold.slnx -c Release
```

## 適用情境

- **同時執行多個 AI 程式設計 Agent**：不用逐一檢視視窗，誰在等確認一目了然。
- **長時間任務**：建置、測試和開發伺服器不再隨視窗關閉而中斷。
- **讓腳本或 Agent 操作終端機**：透過 CLI 或 MCP 新增、寫入、等待和讀取工作階段。
- **本機與遠端混合開發**：PowerShell、WSL、Git Bash 和 SSH 放在同一個工作區。

## 限制與說明

- TermFold 仍在快速迭代，Windows 10/11 x64 是目前驗證最充分的平台。
- Linux 提供 x64 的 deb、rpm、Arch 套件和 tar.gz，原生桌面環境仍在補充實機驗證。
- macOS 目前僅提供 Apple Silicon 套件，尚未完成實機驗證；最近一個含 macOS 套件的版本是 0.3.3。
- 發布套件尚未進行程式碼簽章，首次執行可能出現系統安全提示。
- 背景工作階段可以跨介面重啟保留，但行程無法跨系統重新啟動保留；重新啟動後由 TermFold 重新開啟終端機，受支援的 Agent 可接續原對話。
- 專案採用 LGPL-3.0-or-later 授權條款。
