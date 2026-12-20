# TermFold 质量改进长任务

基线为 0.3.1（73bc1bd）。本计划细化已有优化清单中与本轮审查有关的工作。按 A → B → C → D 推进，每项完成后记录命令、结果和剩余限制。发布版本另定。

|编号|工作与验收条件|状态|
|---|---|---|
|A1|统一 Host、窗口、工作区会话范围。新建、克隆、重开、恢复、拆分和刷新后，另一窗口认领的会话不进入本窗口列表。|已验证副窗口转移与释放|
|A2|退出全部按 Host 统计任务，主窗口为空而副窗口有任务时仍提示。取消、查询失败、关闭超时均允许留在界面重试。更新也要处理关闭失败。分别复验关闭到托盘、只退界面和全部退出。|已验证托盘、空主窗口取消全退、跨进程重开，正式包静默升级通过，本地候选安装器交互验证通过|
|A3|限定广播工作区及目标，显示数量、选择接收窗格和报告失败。切换项目或工作区后键入文字，其他窗格收到零字节。|已验证三窗格、切换后零写入及连接丢失|
|A4|停止和删除成功才写入最近关闭，启动成功才消费记录。重开失败可重试，区分恢复对话与重新启动。|已验证目录丢失后重试|
|B1|通知区分消息、等待、完成、失败、未知、断开与重连。收件箱显示原因，点击定位并确认已读。通知和退出同时到达也能处理 SSH 重连，取消后无成功提示。|已验证本机 OpenSSH 重置、取消及连续重试上限，已核对本机 TCP 和 SSH 通道关闭，待外网验证|
|B2|保留删除预设的选择。用可控工具路径测试无额外工具、发现新增工具、删除后重启及手动恢复。跑完数据验证。|已验证|
|B3|历史按 ID 原子更新，索引支持最近记录查询，有容量控制和清理入口。验证旧库升级、重复写入、万条查询和快照兼容性。|已验证|
|C1|调整项目与工作区层级、活动窗格、任务状态和等待时间。状态栏摘要可查看完整路径。验证浅深色、三种语言、长中文路径、720×480 和 1440×900。|待多屏验收|
|C2|CLI 增加紧凑输出，保留默认与 JSON 兼容。验证长路径、同前缀 ID 和中文。|格式测试通过|
|D1|随 A/B 抽离退出、会话同步、广播和通知策略，复查工作区和设置职责。用行为测试覆盖状态转换，检查重复订阅及资源释放。|策略已抽离，2000 轮窗口转移通过|
|D2|Release 构建、单测、数据验证、独立 Host 冒烟、桌面验证。记录平台和环境。中文输入、候选框、多屏切换、125% 和 150% 缩放及 Linux/macOS 分开记录实测结果。|Windows 自动验证及 WSL2 Linux Host、CLI 和数据验证通过，待真机验收|

## 验证记录

- 基线单测 349 项通过。数据验证在 five default tools 失败。此前界面审查依据仓库截图。
- 测试使用独立临时数据目录和 Host，避免影响正在运行的用户会话。持久化改动需要验证旧数据可读和回退路径。每批复查 git diff 和现有工作区改动。

## 2026-12-20 Windows 验证

- A1、A2 Host 在创建、重启共用的锁内核对会话 ID、进程号和创建时间，接受关闭后拒绝新建与重启。启动更新程序前会停止后台，安装程序未启动时需重新建立会话。
- A3 选择参与广播的终端并显示数量，切换工作区或参与者退出时解除。A4 保留原始启动信息，用 AgentResume 填充对话 ID。新建成功后消费重开记录。
- B1 普通通知、退出失败与完成分别显示。SSH 只报告进程已启动，需使用真实远端验证登录。B2、B3 运行 dotnet run --project src/TermFold.Data/Verification -c Release，100 项通过。旧格式 10000 条中取最近 200 条单次 27.72 ms。使用原 documents 表加索引，旧版本可读取原格式。上限按新增记录执行，清空功能需确认。
- C1、D2 运行 scripts/verify-ui.ps1 -Configuration Release，第一轮界面改进后 84 项通过，证据在 artifacts/ui-20261220-095005/verification/ui-result.json。独立 Host 冒烟全部通过。未使用真实鼠标键盘。多屏和其他操作系统需真机复验。

- 最新桌面验证 artifacts/ui-20261220-095405/verification/ui-result.json 通过。此后抽离了通知判断、广播目标校验与 CLI 输出格式。dotnet test tests/TermFold.Tests -c Release --no-restore 最终 354 项通过，涵盖消息与退出同时到达、跨窗口关闭范围、广播目标变化、中文目录及重复前缀。默认 CLI 格式有断言，JSON 仍走原序列化分支。
- D1 将窗口会话过滤、退出范围、通知分类和广播判断集中到 SessionPolicies。窗口保留交互和渲染，设置页继续沿用原有保存机制。后续按实测决定是否继续拆分，不重复建立状态源。

## 后台与桌面补充验证

- 运行 dotnet build src/TermFold.SessionHost -c Release --no-restore 和 dotnet test tests/TermFold.Tests -c Release --no-restore，构建通过，354 项单测通过。独立 TermFold.Smoke 通过，空授权拒绝关闭后仍有 PTY 回显，同 ID 重启使原确认失效，重新确认能退出并回收子进程。
- scripts/verify-ui.ps1 -Configuration Release 首次副窗口超时，修正验证模式跳过副窗口恢复后，artifacts/ui-20261220-100813/verification/ui-result.json 共 88 项通过。副窗口接管期间主窗口列表排除该任务，仅批准本窗口任务无法关闭后台，副窗口关闭后任务可见。
- A3 已选的第二格收到 shell 标记，第三格未见标记，移除连接后广播解除。切换工作区验证了广播状态，未做逐字节采集。A4 模拟工作目录不存在，记录保留，恢复目录后重开成功。
- C1 三种语言均生成窄宽两张截图，目标 720×480 在本机实际为 850×511，宽窗口为 1440×900。渲染截图未完整呈现原生标题栏。D2 本机 WSL Ubuntu 24.04 未找到 dotnet，未验证 Linux 或 macOS。
- 旧 Host 不支持 shutdown-confirmed，会拒绝新客户端的条件关闭。升级时须先核实全部窗口的任务均已结束，再用旧版退出全部。未实测跨版本安装。SSH 增加重连任务去重、检查会话创建时间与归属，仍待真实远端验证。

## 退出、重连和窗口生命周期复验

- A2 新版 Host 通过 ping 声明条件关闭能力，旧版缺失字段时拒绝关闭并提示升级步骤。任务变化和连接异常各有独立提示。独立 TermFold.Smoke 通过，包含模拟旧版管道回复、过期重连请求不替换新进程。真实跨版本安装仍待验证。
- B1 自动重连在 Host 的管理锁内检查原进程已退出且 ID、PID、创建时间匹配。模拟窗格移除后等待任务结束，界面未发出成功提示。未连接真实 SSH 远端。
- A2、C1、D1、D2 在 PowerShell 设 TERMFOLD_VERIFY_WINDOW_CYCLES 为 24 后运行 scripts/verify-ui.ps1 -Configuration Release，构建零警告，artifacts/ui-20261220-101858/verification/ui-result.json 通过 92 项。两窗口按 Esc 取消全退，进程集合不变。托盘隐藏时释放连接，恢复后重新挂接。三种语言在实测宽窄布局下均通过命令面板点击命中检查。
- 同目录 window-cycles.csv 记录 24 轮转移。第 1 轮到第 24 轮托管内存 142205888 → 141809936 字节，私有内存 434667520 → 432066560 字节，句柄 843 → 827。每轮关闭后核对连接、终端、刷新计时器、窗口注册及会话归属，终端进程集合保持不变。采样前主动 GC，短测不能证明长时间运行无泄漏。
- 本轮 Release 单测 354 项及数据验证 100 项均通过。仅退出界面后重新打开、主窗口无任务时的弹窗、实际多屏输入法和跨平台实测继续保留。

## 工作区关闭与托盘补充验证

- A4、D1 运行 scripts/verify-ui.ps1 -Configuration Release，artifacts/ui-20261220-102615/verification/ui-result.json 共 94 项通过。关闭工作区后两个窗格均进入最近关闭，关闭前选中的窗格排第一。项目移除前统一确认当前窗口的工作区，按 Esc 取消后工作区列表及进程集合保持不变。首次测试在弹窗关闭后未重新选定焦点，顺序断言失败，复测明确选中原窗格。项目移除成功后清除该窗口关联的重开记录，避免指向已删除项目。
- A2、D1 托盘隐藏时同步暂停 SSH 子进程检测，恢复时重启。副窗口关闭检查包含 SSH 计时器。跨窗口移除项目、批量关闭中途 Host 故障时的部分成功仍需复验。

## 跨窗口移除、部分关闭和退出补充验证

- A1、A4 在其他窗口仍有项目工作区时阻止移除，三种语言均提示下一步。移除成功后重新加载所有窗口的项目列表并清理重开记录。关闭期间禁止转移相关工作区。旧 Host 缺少 SupportsConfirmedClose 时提示升级，避免按过期 ID 停止新进程。
- A4 新版 Host 在管理锁内核对 ID、PID 和创建时间后停止并删除。用第二个窗格的过期创建时间触发拒绝，检查第一个已删除、剩余窗格已保存且进程存活，重新关闭成功。该验证覆盖明确拒绝，尚未模拟后台提交后响应丢失。
- A2、A3、D2 运行 scripts/verify-ui.ps1 -Configuration Release，artifacts/ui-20261220-103548/verification/ui-result.json 共 98 项通过，构建零警告。主窗口无会话时仍弹出全退确认，Esc 后保留副窗口进程。真实切换项目及工作区后向广播入口传入非空输入，成功写入目标流的字节数为零。正向对照验证写入数与接收窗格的 shell 输出。未采集物理键盘输入。
- Release 单测 354 项、数据验证 100 项通过。真实跨版本安装、SSH 断线、多屏输入法、720×480 及其他操作系统继续保留。

## 仅退出界面后恢复副窗口工作区

- A1、A2、D1 主窗口退出时先接收副窗口的工作区，再统一保存布局，退出过程中跳过不必要的重新挂接和刷新。下次启动恢复到主窗口，未实现自动重建独立窗口。
- scripts/verify-reattach.ps1 在隔离目录启动两个先后运行的 Release 桌面进程，使用同一专用后台。artifacts/reattach-36eb912a2fe14e8c83f9485adfc4bfc5 下的 before.txt、after.txt、passed.txt 显示桌面 PID 88756 → 77452，后台 PID 79896，两个 PowerShell PID 45364、56676 与创建时间均不变。副窗口水平分屏、工作区 ID、选中窗格和窗格顺序一致。原变量 13579 在重开后加 7 得到 13586，另一窗格计算得到 17003。最后按进程身份确认关闭测试后台。此项未模拟系统崩溃或强制结束桌面进程。
- 上一轮独立 Host 冒烟测试通过，证据目录为临时目录下 workbench-smoke-fe4db931e964454ea7260464ceb77933。

## 确认期间新增会话与窄窗口尺寸

- A2 在副窗口保留运行进程，主窗口打开退出全部对话框，随后通过 Host 创建第二个 PowerShell。点击确认后检查两进程 ID、PID、创建时间一致、窗口仍可用且显示任务变化提示。重试弹窗计入两个进程，按 Esc 取消。artifacts/ui-20261220-105055/verification/ui-result.json 通过 99 项。
- C1 本机 Windows 缩放 100%，设置 Width、Height 后实测 850×511，增加最大尺寸约束后为 720×511。仅在截图验证期间临时放宽最小高度并约束最大宽高后，artifacts/ui-20261220-105445/verification/sizes.txt 记录简中、繁中和英文均达到 720×480 和 1440×900，截图为同目录 layout-*.png。验证结束恢复原约束。此验证覆盖指定客户区的布局和命令面板命中，未证明正常拖动可达该尺寸，原生标题栏和多屏输入法仍需实测。

## SSH 断线与重连

- B1 轮询刷新可能早于事件订阅观察到退出，副窗口也只轮询。两条路径现在统一在会话列表更新时比较前后状态，避免轮询先更新状态导致重连丢失。
- Windows 运行 python scripts/verify-ssh.py，使用系统 OpenSSH、Python 3.13、Paramiko 5.1.0、仅监听本机回环的动态端口和临时主机公钥，测试端只处理固定的 probe 请求。artifacts/ui-20261220-110638/verification 中的 ssh.txt 和 ui-result.json 记录两次 TCP 重置。第一次重连后测试端再次收到输入，第二次关闭窗格后 Host 中会话消失，等待任务结束且未见重连成功提示。断开底层套接字时 Paramiko 记录 10038，测试进程返回 0。
- 第一次用双向 shutdown 模拟断开时，artifacts/ui-20261220-110107 中会话最终记录为 -1，等待退出码 255 超时。独立命令行对照返回 255。仍需核实 -1 是否来自测试清理，未扩大自动重连范围。回环验证未覆盖实际外网、认证交互或副窗口自动计时器触发。

## SSH 连续断线复验

- 采用 1、2、4 秒间隔。同一窗口内按会话 ID、PID 和创建时间识别自动启动的新进程。运行不足 30 秒再次退出并返回 255 时延续计数，最多自动重试三次。满 30 秒后重置。手动更换进程不继承计数，窗口间转移时计数不保证延续。
- artifacts/ui-20261220-111301/verification/ssh.txt 记录六次断开，但整体超过 90 秒。仅为带 SSH 的验证追加 90 秒。python scripts/verify-ssh.py 复测在 artifacts/ui-20261220-111551/verification/ui-result.json 通过 100 项。第一组断开后恢复输入，第二次断开关窗取消。新会话连续四次断开，第三次自动重启后再次断开出现上限提示，无待执行的重试。
- 随后补齐 Host 返回时进程已退出且退出码为 255 的分支，直接进入下一次有上限的重试。Release 桌面构建零警告零错误，单测 354 项通过，含 30 秒边界和 -1 不自动重试。六轮验证未强制触发 Host 回复前退出这一时序。

## 0.3.2 发布前复核

- A2 从 73bc1bd 导出并编译 0.3.1 Host，TermFold.Smoke 在新版 Host 路径后接受 --upgrade-from 和旧版 Host 路径。artifacts/upgrade-91421f868d1b4f8dac0455017ed3d039/upgrade.log 记录旧后台拒绝条件退出后 PTY 保持可用，切换后恢复名称、历史和输出，可重启、关闭及退出。该用例验证后台迁移，未操作系统安装目录。
- A4 条件关闭遇到连接中断时使用完全相同的确认信息重试一次。Host 对已移除的 ID 返回成功，对同 ID 新进程拒绝。请求取消不重试。

## 0.3.2 发布结果

- 2026-12-20，提交 36c20af。独立候选树 artifacts/rc-f8e4761a/source 下 Release 单测 354 通过、0 跳过。其 artifacts 目录中 smoke032.log 完整通过，含关闭响应丢失后的原进程确认信息核对。data032.log 通过 100 项，ui-20261220-113247/verification/ui-result.json 通过 100 项，含六轮回环 SSH。超时清理改为回收测试进程树。
- win-x64 Native AOT 编译成功，aot.log 有 Serilog 与 AtomUI.Controls.Shared 的 IL2104 警告，未见 IL2026 或 IL3050。aot-upgrade.log 记录 0.3.1 到候选原生 Host 的迁移通过。
- [Validate](https://github.com/AtomUICommunity/TermFold/actions/runs/50576586084) 七项成功，[Release installers](https://github.com/AtomUICommunity/TermFold/actions/runs/50577696028) 六项成功。[v0.3.2](https://github.com/AtomUICommunity/TermFold/releases/tag/v0.3.2) 为最新稳定版，八个包及其校验文件已上传。channel-stable 的 stable.json 版本为 0.3.2，全部六个 Windows、Linux 包的大小与 SHA-256 匹配 GitHub 附件元数据。macOS 两个包按现有流程独立上传。

## 发布后补充验证

- Windows 验证构建在实际删除后断开管道，重试后已删除的窗格从持久布局消失，最近关闭仅保留一项。另一窗格的过期确认被拒绝，原进程存活，重新关闭成功。artifacts/ui-20261220-120159/verification/ui-result.json 共 100 项通过。同目录 window-cycles.csv 记录 100 轮窗口转移，首末轮托管内存 141622176 → 141781568 字节，私有内存 445190144 → 453357568 字节，句柄 841 → 813。采样前主动 GC，仍需长时观察。

## 副窗口 SSH 回归

- Windows 运行 python scripts/verify-ssh.py。artifacts/ui-20261220-120805/verification/ssh.txt 记录副窗口正常触发重连耗时 4006 毫秒。第二轮仅在验证构建屏蔽该会话的终端退出刷新，副窗口没有事件订阅，artifacts/ui-20261220-121027/verification/ssh.txt 记录定时器触发 1 次，耗时 30014 毫秒。进程替换后测试端收到第八次输入，主窗口未接管，关闭后会话消失。artifacts/ui-20261220-121027/verification/ui-result.json 通过。
- Host 记录退出时间，避免把刷新等待时间计入 SSH 运行时长。旧后台缺少该字段时按观察时间计算。此修改在 0.3.2 发布后进行，仅验证了本机回环连接。

- 本轮桌面检查共 102 项通过，Release 单测 354 项通过。

## 正式包升级与发布后 CLI 修复

- 运行 scripts/verify-installer.ps1 -InputDirectory artifacts/install-032-9efc/input -CandidateDirectory artifacts/cold-proof。证据位于 artifacts/install-032-9efc/sandbox-8fea075eb9d744dbbdedb646a46050cc，verified.txt 记录 GitHub 两个正式包的 SHA-256。断网 Windows Sandbox 中两次静默安装退出码均为 0，实装版本依次为 0.3.1 和 0.3.2。自研安装器不支持 Inno 的 /LOG 参数，以 result/checks.txt、sessions.json、compact.txt 和 status.txt 为准。
- 旧版先启动后台并创建终端，执行 --shutdown-host 后覆盖安装，再启动新版后台。旧记录为 exited 且 restoredFromState 为 true，新进程为 running。此项只证明历史恢复，不保留运行进程，未覆盖交互更新。
- sandbox-1001a53443834aae844e118717bd7c93 中 0.3.1 CLI 冷启动误找 cli/host，0.3.2 源码也有相同路径问题。已发布版本可先启动桌面后台。发布后本地修正相邻 host 目录查找。两轮候选构建在 PowerShell 捕获输出时超过 60 秒后中止，单独重定向子进程流无效。改为 Windows CLI 启动前清除三个标准句柄的继承标志，最终沙盒使用独立管道执行 Native AOT CLI new 并捕获 ID，list --json 确认唯一新会话正在运行。此修复未发布。
- artifacts/cold-proof/smoke.log 记录 0.3.1 后台到本地 Native AOT 后台迁移通过，full.log 记录独立冒烟通过。tests.log 记录 354 项 Release 单测通过。最后 CLI 变更另经 Release 编译、Native AOT 发布和上述沙盒复验。

## 安装器进程占用保护

- 发布版安装器会直接结束安装目录内的进程树。发布后本地改用占用检查，交互提示重试或取消，静默模式等待 5 秒后仍有占用则失败退出。仍有检查后进程重新启动的时间窗口。
- 运行 scripts/verify-installer.ps1 -InputDirectory artifacts/install-032-9efc/input -CandidateSetup artifacts/setup-proof/candidate.exe -CandidateDirectory artifacts/cold-proof。候选安装器由本地 Native AOT 引导程序与正式 0.3.2 负载组成，未发布。artifacts/install-032-9efc/sandbox-45016c73a4574fe4b387429f8df20ff1/result/status.txt 为 PASS。0.3.1 活跃时静默安装返回 1，交互取消后会话 ID、PID、运行状态和旧版本保持，主动关闭后台后重试，主程序和注册表版本均更新，旧历史、新会话和独立 CLI 冷启动通过。沙盒通过窗口消息操作，未检查提示文案的实际渲染。

- 同一命令追加卸载回归，artifacts/install-032-9efc/sandbox-e81993f346fd4fba8d7319eaa10c2fca/result/checks.txt 记录候选卸载器有活跃会话时静默返回 1，取消后同 ID、同 PID 的终端仍在运行，注册表保留 0.3.2。退出后台并重试后，主程序、CLI、Host、卸载注册项均消失，关闭卸载窗口后确认卸载器已自删除。仅在断网 Windows Sandbox 默认路径验证，未发布。

- artifacts/install-032-9efc/sandbox-d692adb68a7b4e05aa4c58e7da977bd2/result 在 100% 缩放下通过。检查 busy-1.png、busy-2.png、busy-3.png，简体中文、英文、繁体中文正文均完整，无截断或重叠。系统消息框的重试与取消按钮随 Windows 语言，三张图均为简体中文，取消有默认焦点。已确认三次取消后原会话仍在运行。

- 本地安装器启用逐显示器 DPI 感知，收到 WM_DPICHANGED 后复用目录编辑框并重设位置、字体和窗口圆角，保留输入。Native AOT 候选程序 artifacts/setup-proof/dpi/candidate.exe 和正式 0.3.2 负载在 artifacts/install-032-9efc/sandbox-d9c79d0863b64243b9596bdead97fa54/result 完成 100% 缩放回归。安装及卸载占用保护、取消、重试、历史恢复和 CLI 冷启动通过。尚无物理跨屏 DPI 切换证据。

## 安装器模拟缩放

- 本机两屏均为 1920×1080，GetDpiForMonitor 对两个不同句柄均返回 96 DPI。使用带 VERIFY_SETUP_DPI 编译常量的本地安装器和 scripts/verify-installer.ps1 -SimulateDpi，在断网 Windows Sandbox 调用同一布局方法。普通 Native AOT 构建也编译通过。第一次脚本查找 EDIT 控件失败，改由 C# 传入 null 标题后通过。
- artifacts/install-032-9efc/sandbox-c04cb50ddaa8415984f8eabcc94053cc/result 中 checks.txt 和 layout-120.png、layout-144.png、layout-96.png 记录 125% → 150% → 100% 的窗口尺寸依次为 675×475、810×570、540×380，编辑框为 478×25、573×30、382×20。每次均读回原安装路径，150% 下末尾两个字符超出可见范围。安装与卸载占用、取消、重试通过。此模拟未改变系统缩放，未覆盖系统提示框缩放、物理跨屏或输入法候选框。

- 初次截图中 150% 下的安装路径被截断，单独滚动到末尾又遮住了盘符。调整字体像素取整和编辑框内边距，仅在用户浏览选择目录后定位到末尾。最终复验 artifacts/install-032-9efc/sandbox-1121508fe8a1472ba4c1952a2c42af0f/result 的 layout-120.png、layout-144.png、layout-96.png 均能看到默认路径的盘符和完整目录名，三次读回值相同，安装、卸载和 CLI 回归通过。普通 Native AOT 构建成功。模拟截图为简体中文，不代表系统对话框与多屏输入法已验收。

## 窗口长时回归

- 设置 TERMFOLD_VERIFY_WINDOW_CYCLES=2000 后执行 scripts/verify-ui.ps1 -Configuration Release，artifacts/ui-20261220-130035/verification/ui-result.json 通过 100 项。window-cycles.csv 有 2000 个连续样本，用时 24.8 分钟。每轮核对连接、终端、定时器、归属与窗口列表，结束时运行进程集合与初始相同。
- 未强制垃圾回收。按每 100 轮分组，托管内存中位数范围为 157411488.0 至 158678440.0 字节，私有内存为 454311936.0 至 469018624.0 字节，句柄为 820.0 至 841.0。首末组私有内存中位数增加 8736768 字节。测试覆盖同一工作区反复转移和关窗，未覆盖多日使用。

## SSH 重试次数与窗口归属

- 已连接的 SSH 会话拆到另一窗口或回到主窗口时，同步交接 PID、创建时间和重试次数。仅在会话认领成功时交接，进程身份变化后仍按新进程处理。此前在每个窗口独立保存，原窗口刷新可能丢弃重试记录。
- python scripts/verify-ssh.py 的 8 轮回环验证中，第 5 轮将已重连两次的会话移至副窗口，刷新主窗口后再移回，断言双方只在持有会话时保留两次重试记录。第 6 轮仍触发三次上限。artifacts/ui-20261220-133704/verification/ui-result.json 共 103 项通过，ssh.txt 记录副窗口定时刷新 1 次后 31481 毫秒完成重连。此次覆盖运行中转移，未验证等待重试期间跨窗口转移。
- 并发单测构建时桌面验证进程占用 TermFold.exe，第一次构建失败。桌面验证退出后单独运行 dotnet test tests/TermFold.Tests -c Release --no-restore，artifacts/setup-proof/transfer-tests-rerun.log 记录 354 项通过、零跳过。

- 等待重试期间交接同一个异步任务，保留原倒计时与重试次数。到期核对归属、关闭状态、Host 中的退出状态、PID 和创建时间，Host 再串行检查进程身份。首次脚本写入导致源码文件头编码错误，已修复并重新构建。artifacts/ui-20261220-134647/verification/ui-result.json 第 5 轮交接断言失败，测试改为按会话 ID 查找工作区，避免返回后选中其他标签。
- artifacts/ui-20261220-134915/verification/ui-result.json 共 104 项通过。第 5 轮在等待第 3 次重试时移到副窗口并在那里重连，返回主窗口后第 6 轮触发上限。ssh.txt 记录另一副窗口 1 次定时刷新后 31573 毫秒重连。artifacts/setup-proof/pending-tests.log 记录 Release 单测 354 项通过、零跳过。仍未定点测试 Host 已收到重启请求但尚未响应时跨窗口交接，以及等待期间关闭副窗口返回主窗口。

- artifacts/ui-20261220-135609/verification/ui-result.json 共 106 项通过。第 3 轮等待期间关闭副窗口，主窗口收到同一个重试任务。第 4 轮验证版 Host 启动替换进程后暂缓回复，副窗口先观察新进程，再放行回复，返回主窗口后核对 PID、创建时间和重试次数。延迟仅在 TERMFOLD_VERIFY 构建及专用管道启用。
- 双向 TCP shutdown 和关闭 SSH 通道未发送 exit-status，分别在 artifacts/ui-20261220-135905 和 artifacts/ui-20261220-140312 返回 -1，原测试期待重连而失败。扩展 python scripts/verify-ssh.py 为十轮，前八轮保留 TCP reset，第九、十轮在断开前保留 Windows 原生进程句柄，对照退出结果及重试策略。artifacts/ui-20261220-140757/verification/ui-result.json 共 108 项通过，ssh.txt 记录 PID 46628 和 9172 的 Host 及原生退出码均为 -1，均未重试。仅对 255 自动重连，未将其他非零结果视作可重试断线。该证据限于本机 OpenSSH 和回环服务。artifacts/setup-proof/extended-tests.log 的 Release 单测 354 项通过、零跳过。

## Linux Host 与 CLI 补测

- WSL2 注册名 Ubuntu-24.04，实际 /etc/os-release 为 Ubuntu 26.04.1 LTS x86_64。Windows 端 dotnet publish -c Release -r linux-x64 --self-contained true -p:PublishAot=false 后在 WSL 中运行，证据在 artifacts/wsl-qa-1。没有验证 Linux Native AOT 或完整桌面环境。
- 首次 Linux 冒烟中不存在的 OSC 7 目录被重写为 Windows UNC 路径，导致会话重启失败。HostedSession 仅在 Windows Host 上启用 WSL 映射。Linux 冒烟在未设置 WSL_DISTRO_NAME 时也注入该变量以复现。最终 Smoke/TermFold.Smoke 以 SessionHost/TermFold.SessionHost 为参数运行，smoke-final.log 有 143 条 PASS，覆盖无效目录、重启、PTY、重连、事件推送和关闭后的历史恢复。Windows Release 同步复验，windows-smoke.log 有 139 条 PASS。
- cli-run.log 中冷启动时 Python 捕获 termfold new 标准输出，10 秒超时，独立管道仍能正常关闭 Host。Unix 客户端启动 Host 时隔离标准流并异步读取输出。cli-fixed.sh 在临时目录按 cli/、host/ 同级布局复验，cli-fixed.log 记录同时捕获 stdout、stderr 成功，中文带空格路径、终端输出、退出码 0、紧凑列表、JSON 和关闭响应均通过。
- data.log 初次因 WSL 没有 dotnet 命令而失败。WSL 软件源域名解析失败，Windows 侧从 Ubuntu 镜像获取 SDK、运行时和 libunwind，逐个核对 WSL 本地 APT 索引 SHA-512 后解包到独立临时目录，没有更改系统安装。data5.log 记录诊断使用 10.0.116，Linux 数据验证 94 项通过，包含更新回滚和清理。仓库编译仍使用 Windows SDK，未用 10.0.116 构建仓库。

## 回归稳定性

- artifacts/setup-proof/linux-qa-tests.log 初次回归中 Bash 语言与 SFTP 防抖各失败一项，单独复验均通过。两组测试共享临时 Bash 脚本，现用同一 xUnit 集合排除并发写入，其他集合仍并行。stability-1.log 再次捕获 SFTP 期望两次、实际三次上传。原测试两次保存间异步等待 15 毫秒，负载下未保证短于 80 毫秒，未记录当时的实际间隔。改用连续同步保存，严格断言完整上传序列为 v2、v4。未改产品防抖时间。
- Linux 补测改动后，artifacts/ui-20261220-150428/verification/ui-result.json 的桌面及 SSH 检查通过。与 UI 重叠执行的单测构建因 TermFold.exe 文件锁自动重试，后续独立 Release 构建零警告、零错误。artifacts/setup-proof/batch-1.log 至 batch-4.log 连续四轮各 354 项通过。

## WSLg 桌面验证

- Windows 基础复验 scripts/verify-ui.ps1 -Configuration Release 在 artifacts/ui-20261220-152803/verification/ui-result.json 中通过 100 项，未启用 SSH。此轮在修改 Linux 验证入口前启动。
- Windows 发布 linux-x64 自包含桌面验证构建，启用 VerifyUi，关闭 PublishAot 与 PublishReadyToRun。WSLg 通过 X11 打开窗口，以独立数据目录运行 Desktop/TermFold --verify-ui。证据均在 artifacts/wsl-qa-1 下。ui-YmynLT 筛选框宽度为 0，等待布局后 ui-yIakAi 宽度为 226。ui-MnQe8r 完成 28 项后在 Bash 等待 PowerShell 输出超时。ui-TY5x1Q 记录窗口非活动、焦点仍在 TerminalView，ui-QuBuY3 调用 Activate 后等待超时。临时 fontconfig 加载 /mnt/c/Windows/Fonts 后，ui-TY5x1Q 的 settings-search.png 中文正常显示。
- Xvfb 和依赖按 APT 索引校验后在临时目录解包。ui-r9W9JF 缺少 /usr/bin/xkbcomp，使用 bwrap 临时挂载后 ui-fOKame 启动显示器但 Host 未就绪，ui-owKitf 出现 free() 错误。没有安装系统包。
- ui-bouIcq 用 printf 输出中文成功（旧检查名误标 PowerShell），--norc 使 PrepareBash 跳过集成，Kitty 模式未复位。改用 bash -i，ui-emTp3I/verification/ui-result.json 中 35 项通过，包括中文输出、键盘模式复位、三语和窄宽命令面板。filter-focus-error.txt 记录焦点失败，未计入通过项，后续全屏切换失败。Linux 桌面未通过。artifacts/setup-proof/final-tests.log 记录 dotnet test TermFold.slnx -c Release --no-restore 通过 354 项，未覆盖后续验证代码改动。
- WSLg 下全屏切换改为最多等 3 秒，ui-5OwpVa 通过全屏后停在中文回放。ui-Sk8gXe/verification/replay-markers.txt 显示“你好”在窄分屏折成两行，同一 PID 仍在运行。ui-E6O2Dn 仅分段匹配，未证明完整回放，ui-H6cp3R 把路径与文件名比较导致默认 Shell 断言失败。
- ui-taOMgC 使用 sh 验证默认 Shell，仅合并 IsWrapped 标记的续行并匹配完整中文输出。WSLg 下 78 项通过，包含正常退出、非零退出保留、Host 崩溃恢复。filter-focus-error.txt 记录非活动窗口筛选框未获焦点，最小化后等待 Git 定时器停止超时。尚未确定是否收到最小化事件。未验证产品搜索跨行匹配。artifacts/setup-proof/final-tests2.log 记录最新 Release 单测 354 项通过、零跳过。
- 新验证代码复验 Windows scripts/verify-ui.ps1 -Configuration Release，在 artifacts/ui-20261220-162536/verification/ui-result.json 中全部通过 100 项。此轮 SSH 未启用。artifacts/setup-proof/ui-cross-platform.log 保留控制台结果。

## Linux 隔离桌面与焦点修复

- artifacts/wsl-qa-1 下使用 WSL2、Xvfb 1920×1080×24、Fluxbox 和 xcompmgr -a。仅 Xvfb 通过 bwrap 挂载临时 xkbcomp。使用独立 Xauthority、数据目录及临时字体配置。运行 Desktop/TermFold --verify-ui。ui-Pb8qg4 和 ui-gDhizG 在活动窗口复现焦点失败。ui-aG79HL/verification/filter-focus-trace.txt 记录筛选框先获得焦点，随后终端重新获得焦点，该诊断曾手动请求焦点，不作为通过证据。
- MainWindow.Chrome.cs 将筛选框聚焦排在待处理输入之后，并在回调时检查实际可见性。移除诊断中的主动聚焦。ui-5qKrr5 通过焦点，未启用合成器时透明度检查失败。启用 xcompmgr 后 ui-SF3o1s/verification/ui-result.json 中 99 项全部通过，包括焦点、全屏、透明度、Git 轮询暂停和恢复。未覆盖实体显示器、系统输入法和外网 SSH。
- Windows scripts/verify-ui.ps1 -Configuration Release 证据在 artifacts/ui-20261220-165042/verification/ui-result.json。dotnet test TermFold.slnx -c Release --no-restore 在 artifacts/setup-proof/focus-tests.log 中通过 354 项、零跳过。

## 发布后最终复查

- 重新编译 VerifyUi 时发现末尾残留 missingFilterFocus 引用。移除后仍在打开筛选框时断言焦点、可见性和宽度。dotnet test TermFold.slnx -c Release --no-restore 通过 354 项，python scripts/verify-ssh.py 在 artifacts/ui-20261220-173528/verification/ui-result.json 通过 108 项，含十轮回环 SSH。artifacts/setup-proof/smoke-final.log 记录 Windows Host 139 条 PASS。
- Windows Sandbox 首轮 sandbox-ca38d0e7304146929482d70f11e24e93 出现卸载器残留和 125% 路径绘制不全。父窗口绘制排除子控件，成功卸载后在窗口退出时启动 Windows PowerShell 等待原进程结束并重试删除。系统限制 PowerShell 或文件持续被占用时可能残留。取消与失败不会触发清理。
- scripts/verify-installer.ps1 -SimulateDpi 使用本地 Native AOT 安装器和 0.3.2 负载。artifacts/install-032-9efc/sandbox-f46a762dffc246d6a32b99a5d3cf41cd/result 通过升级、拒绝占用、取消、重试、历史、CLI 冷启动与卸载完成页停留四秒后自删除。artifacts/setup-proof/layout-final.png 中三语在 96、120、144 DPI 的九种布局均可读，路径逐次读回一致。production-final.log 记录无模拟开关的安装器编译成功。以上改动未包含在 v0.3.2 中。
- Linux 重建后，初次 Xvfb 缺少临时依赖，ui-kdU301 在进入验证前报 free(): invalid pointer。隔离临时库并启用软件渲染后，artifacts/wsl-qa-1/ui-6CnvK8 本轮未确认通过，保留现场以便排查。此前 ui-SF3o1s 的 99 项结果仅对应当时构建。

- artifacts/setup-proof/data-final.log 为 Windows 数据验证 100 项通过。WSL 单独使用 Linux 临时目录中的桌面程序和 X11 配置，artifacts/wsl-qa-1/ui-wmXTRt 未通过，仍需检查启动日志。外网 SSH、macOS 和混合 DPI 实机验收仍未完成。

## 0.3.3 遗留项与实机验收

- 优先验证 Linux 桌面启动。WSL2 Ubuntu 26.04.1 x64、Xvfb 1920×1080、Fluxbox 和 xcompmgr 下，自包含非 AOT 构建执行 TermFold --verify-ui，ui-wmXTRt 已创建 ui.lock 和 workbench.db，随后报 free(): invalid pointer，未生成 ui-result.json。原因未定位，发布包使用 Native AOT，影响范围未知。
- 在真实 Linux 桌面解压 0.3.3 的 linux-x64.tar.gz，从终端执行 TERMFOLD_DATA="$(mktemp -d)" ./TermFold。确认主窗口可见、新建终端能输入中文、Ctrl+Shift+F 后焦点留在筛选框、拆窗后退出全部可再次启动。若失败，保留终端输出、退出码、发行版、X11 或 Wayland、显卡驱动版本及脱敏日志，用独立目录对照 0.3.2。未复现时仍保留 WSL 条目。
- 最后一轮 Windows 安装器模拟验证 sandbox-f611ac6d02434721b15dd9164a7e9618 通过。测试用 0.3.2 负载搭配新引导程序，未验证正式 0.3.3 安装包。

## 0.3.3 发布结果

- Validate run 50615327704 的 Windows、Linux x64、macOS arm64、Linux 发行版容器矩阵均成功。Release installers run 50615959776 的 Windows 与 Linux Native AOT、Host Smoke 和生命周期检查成功，macOS arm64 打包成功。v0.3.3 已成为最新稳定版。
- Release 附件 8 个包及各自校验文件齐全。stable.json 为 schemaVersion 1、版本 0.3.3，六个 Windows 与 Linux 安装资源的声明大小及 SHA-256 均匹配 GitHub 附件元数据。macOS 两个包通过发布工作流追加，不进入当前稳定更新清单。
- 发布和 CI 证明的是跨平台构建与 Host 行为。Linux 图形界面 WSL 崩溃、外网 SSH、macOS 实机、Windows 中文输入法候选框跨混合 DPI 屏幕仍需人工验收，见上一节。

1. 复验 125% 和 150% 缩放下安装器三语提示。
2. 验证外网 SSH。
3. Windows 中文输入法在 125% 与 150% 两屏移动候选框，分别以中简、中繁和英文检查窄窗口、长路径、主题切换。Linux、macOS 分平台复验终端、退出、更新与通知。记录系统、截图和失败步骤。
