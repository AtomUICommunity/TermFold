# TermFold 发布与更新

版本唯一来源为根目录 `version.json`。正式版本使用 `X.Y.Z`，预览版本使用 `X.Y.Z-preview.N`；提交的 tag 必须逐字等于 `v` 加版本号。`Directory.Build.props` 将其写入程序集版本信息，不依赖 git describe。PR 在 Windows、Ubuntu 24.04、macOS（arm64 与 x64）执行构建、Data Verification、Session Smoke 与自包含发布，并在 Arch、Fedora、Debian、AlmaLinux 容器内复用同一份 linux-x64 产物跑 Data Verification 与 Session Smoke。

在审阅并提交版本变更后，维护者自行推送版本 tag，即触发 `release.yml`。工作流构建 Windows x64 Inno Setup 安装器、Linux x64 的 deb/rpm/pacman(`.pkg.tar.zst`)/tar.gz、macOS 的 `.app`+`.dmg`+tar.gz（arm64 与 x64），每个包附带 SHA256；版本发布包含全部安装产物以及 JSON 清单。当前矩阵发布 x64 与 osx-arm64，脚本保留 arm64 参数以供原生 ARM runner 扩展。

```powershell
./scripts/get-version.ps1
./scripts/package.ps1 -Runtime win-x64
./scripts/package.ps1 -Runtime linux-x64
./scripts/package.ps1 -Runtime osx-arm64
# 已有完整发布目录时，仅打包（须在对应操作系统运行）
./scripts/package.ps1 -Runtime linux-x64 -SkipPublish
# 自定义本机 Inno Setup 编译器
./scripts/package.ps1 -Runtime win-x64 -InnoCompiler C:/Tools/InnoSetup/ISCC.exe
```

最终包统一输出到 `artifacts/releases/<version>/packages/`，不再写入旧的 `artifacts/packages/`。`create-channel-manifest.ps1` 默认读取同一版本目录；GitHub Actions 上传、下载、生成清单和发布步骤均遵循该路径。完整目录约定及每版内容见 [版本规划](../docs/roadmap.md)。

Windows 安装器向导提供英语与简体中文（`en`、`zh-CN`），按系统 UI 语言预选并可在首屏切换，卸载程序沿用安装时选择的语言；英语取自 Inno Setup 自带 `Default.isl`，简体中文因发布的编译器并不内置（干净的 6.7.4 安装里 29 个语言文件没有任何中文）而放在 `scripts/languages/`，来源与刷新方式见该目录 README，发布工作流把编译器固定为 6.7.4。繁体中文暂不提供：jrsoftware 的繁体翻译只存在于未发布的编译器源码里，已发布的 6.7.x 会因消息集不匹配而拒绝编译，所以安装向导暂缺 `zh-TW`（应用界面本身仍完整支持繁中）。`package.ps1` 会依次尝试 `-InnoCompiler`、`Program Files (x86)`、`Program Files` 与 winget 的每用户安装路径（`%LOCALAPPDATA%\Programs\Inno Setup 6`），最后才退回 PATH 上的 choco shim；本地无管理员权限安装 Inno Setup 时也能直接打包。

当前源码版本为 `0.1.0-preview.8`，打包输出到 `artifacts/releases/0.1.0-preview.8/packages/`；`0.1.0-preview.7` 及更早的交付保留。不要用 `final`、`refresh`、`r2/r3` 代替版本号。

Windows 安装/卸载会检测当前安装路径下的 SessionHost；有运行中后台时先确认结束会话，静默模式停止操作并要求用户先关闭。新版发布目录包含 `host/shutdown-supported`，安装器优先调用 `TermFold.exe --shutdown-host` 等待 PTY 和后台退出；旧预览版仅对匹配安装路径的后台 PID 使用进程树结束。自定义数据目录的后台也受进程路径检测保护；请先关闭其会话再升级。钩子已通过 Inno 编译，干净机器上的安装/升级/卸载仍需发布验收。

Linux deb 内版本把 `-preview.N` 转为 `~preview.N`，符合 Debian 预览版早于正式版的排序；rpm 用 `Release: 0.preview.N`、pacman 用 `pkgver: X.Y.Z-0.preview.N`（正式版为 `X.Y.Z-1`）表达同一顺序。Linux portable tar 使用与 deb 相同的已修复执行权限目录。Windows 使用每用户安装路径，不自动运行安装器。

rpm 与 pacman 包由同一份 linux-x64 发布目录生成，安装到 `/opt/termfold` 并提供 `/usr/bin/termfold`、桌面入口与图标。rpm 关闭自动依赖扫描（自包含产物自带的 `.so` 只会被误判为依赖），改为显式声明 glibc、libX11、fontconfig 等运行库；`License` 与仓库根目录的 `LICENSE`/`COPYING`（LGPL-3.0-or-later）保持一致。macOS 产物为未签名 `.app`（`Contents/MacOS` 内是发布目录）、包含拖拽到 `/Applications` 快捷方式的 `.dmg` 以及便携 tar.gz；Gatekeeper 首次启动需要右键打开或 `xattr -dr com.apple.quarantine`。Windows 额外发布 `win-x64.zip` 供内置自更新替换安装目录，macOS 与 Linux 的更新走系统安装包（`.dmg`/`.deb`）。

更新清单分别固定在 GitHub Releases 的 `channel-stable/stable.json` 与 `channel-preview/preview.json` 资源。实际安装包 URL 始终指向不可混淆的 `vX.Y.Z` 版本发布。发布工作流串行执行，上传前读取现有通道版本，旧 tag 重跑仅发布版本资源，不回退通道。失败的通道读取会终止更新步骤；没有清单的初建通道支持重跑恢复。

客户端从源生成 JSON 读取 schemaVersion=1 清单，验证 channel、SemVer、当前进程架构、GitHub 仓库路径、版本与文件名绑定、声明长度及 SHA256。检查超时 12 秒，下载超时 10 分钟，下载过程可取消。启动检查只提示，用户确认后下载，再次确认才通过系统默认方式打开安装包。切换 stable/preview 不降级；发布正式版时，工作流会同时更新 preview 通道（已有更高预览版时保留原清单），预览用户可直接升级到正式版。设置和已验证下载位于 `Program.DataDirectory`，遵从数据目录覆盖和验证模式隔离。

接入：设置中的入口调用 `UpdatesClick`；窗口已显示后的初始化调用 `await CheckForUpdatesAsync()`。`Program.VerifyMode` 时跳过网络。`AppVersion.Current` 提供显示版本。`UpdateJsonContext` 单独管理更新 JSON，支持 NativeAOT，不要求修改数据模型或既有 JSON 上下文。
