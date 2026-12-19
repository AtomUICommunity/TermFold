# TermFold 发布门禁规则（全绿发布规范）

每次准备发布新版本（更新 `version.json` 与打 `vX.Y.Z` 标签）前，必须严格满足以下全部条件，**任何一项未通过均禁止发布**：

## 一、本地发布前门禁（必须全部通过）
1. **版本号与多语言日志校验**：
   ```powershell
   .\scripts\get-version.ps1 -Tag vX.Y.Z
   .\scripts\release-notes.ps1 -Version X.Y.Z -OutFile "$env:TEMP\rn.md"
   ```
2. **全量单元测试**：
   ```powershell
   dotnet test tests\TermFold.Tests\TermFold.Tests.csproj
   ```
   要求：`0 Failed`，`0 Skipped`（仅允许平台限定用例按设计跳过）。
3. **会话与主机冒烟测试**：
   ```powershell
   dotnet run --project tests\TermFold.Smoke\TermFold.Smoke.csproj
   ```
   要求：退出码为 `0`，输出 `PASS: all host/session smoke scenarios completed`。
4. **Windows 桌面端 UI 验收**：
   ```powershell
   .\scripts\verify-ui.ps1
   ```
   要求：`"Passed": true`，`"Error": null`。
5. **Native AOT 发布编译验证**：
   ```powershell
   dotnet publish src\TermFold.Desktop\TermFold.Desktop.csproj -c Release -r win-x64 -p:PublishAot=true
   ```
   要求：0 编译/裁剪/AOT 错误（尤其无 `IL2026` / `IL3050`）。

## 二、远端流水线门禁（必须全部变绿）
1. 推送 `main` 后，必须确认 `.github/workflows/ci.yml`（**Validate**：Windows / Linux / macOS 全部 Job）最终状态为 `success`（校验必须全绿通过）。
2. 推送 `vX.Y.Z` 标签后，必须确认 `.github/workflows/release.yml`（**Release installers**）最终状态为 `success` 且 Windows/Linux Release 产物完整上传（注：`package-macos` 因 GitHub 线上 macOS runner 资源排队导致的超时/失败可豁免，但 `Validate` 中的 macOS 校验仍须通过）。
## 三、本地 Debug 构建锁文件处理规则
- 当本地执行 `dotnet build src\TermFold.Desktop\TermFold.Desktop.csproj` 遇到 `bin\Debug\net10.0\*.dll` 被 `TermFold` 进程锁住时，**允许先结束仅位于仓库 `src\TermFold.Desktop\bin\Debug\` 目录下的测试进程再重新构建**（严禁误杀用户正在运行的安装版 `TermFold.exe`）：
  ```powershell
  Get-Process TermFold,TermFold.SessionHost -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "*\src\TermFold.Desktop\bin\Debug\*" } | Stop-Process -Force
  ```

