# Gitee 发布包镜像方案

## 背景

发布流水线 `.github/workflows/release.yml` 里的 `mirror-gitee` job 在 GitHub 发布完成后，把安装包上传到 Gitee Release，方便国内用户下载。Gitee 仓库只放发布包，不放源码：所有 tag 都指向同一个只含 README 的提交。

v0.2.51 的实测结果说明，这条路在 GitHub 托管的 runner 上走不通：

- 从 GitHub runner 调用 Gitee API 上传附件，速度一直只有 **12–15 KB/s**。
- `TermFold-0.2.51-win-x64.zip`（36 MB）试了 4 次，每次都在 25 分钟的单次上限被中断，整个 job 到 2 小时上限后被取消，一个文件都没传上去。
- 一次发布的几个包加起来要传好几个小时，加长超时或多重试都解决不了。
- 限速可能来自 Gitee 限流，也可能来自跨境线路，目前无法区分；两种情况的结论相同。

GitHub 上的发布不受影响。下面两个方案的共同点是：**上传这一步要在国内网络里做。**

## 现状：阿里云服务器定时轮询（已部署）

已在国内的阿里云服务器（Ubuntu）上部署，取代下面两个方案。GitHub 不向服务器推送任何东西，服务器只主动拉取，所以不涉及公开仓库自托管 runner 的风险。

- systemd 定时器 `termfold-gitee-mirror.timer` 每 10 分钟运行一次 `scripts/mirror-gitee-poll.ps1`：依次比较 GitHub 与 Gitee 上 stable、preview 两个渠道清单（`channel-<渠道>/<渠道>.json`）的版本，GitHub 上没有的渠道跳过，不一致时运行 `scripts/mirror-gitee.ps1` 同步该版本。版本一致时再用 `mirror-gitee.ps1 -ListMissing` 检查 Gitee 上该版本是否缺文件（macOS 包在渠道更新之后才加入 GitHub 发布），缺了就补传。失败了下一轮会重试，已传的文件会跳过。
- 同步的文件：Windows 自更新用的 `win-x64.zip`、macOS 的 `.dmg` 与 `.tar.gz`、各自的 `.sha256` 和清单。Windows 安装程序与 Linux 包只在 GitHub。macOS 包在 Gitee 上只保留最新两个版本（`-KeepMacReleases`），以控制 Gitee 存储；从服务器上传一个 39 MB 的 dmg 约 100 秒。
- 读 GitHub 走公开 API 和下载地址，不需要 GitHub 令牌。服务器到 GitHub 的单连接下载只有约 10 KB/s，脚本有 `aria2c` 时用 16 个并发连接，实测约 135 KB/s。
- Gitee 令牌只存在服务器的 `/etc/termfold-mirror/gitee.env`（root 600），由 systemd 读入后交给专用的 `termfold-mirror` 用户运行；服务在令牌写入前不会启动。
- 安装或更新：把仓库（至少 `scripts/` 和 `deploy/gitee-mirror/`）放到服务器上，以 root 运行 `bash deploy/gitee-mirror/install.sh`。改了镜像脚本后重新运行它即可部署新版本。
- 查看运行情况：`systemctl list-timers termfold-gitee-mirror.timer`、`journalctl -u termfold-gitee-mirror -n 100`；立即运行：`systemctl start termfold-gitee-mirror.service`。
- `.github/workflows/mirror-gitee.yml` 改为只能手动触发，用于补传某个版本，避免与服务器同时上传。

## 方案一：国内机器手动运行镜像脚本

发版后，维护者在国内的电脑上运行一个本地脚本（计划为 `scripts/mirror-gitee.ps1`，尚未实现），完成和 `mirror-gitee` job 相同的工作。

### 流程

1. 用 `gh release download vX.Y.Z` 从 GitHub Release 下载这一版的包：
   - Windows 的 `win-x64.zip`、`win-x64-setup.exe` 和对应的 `.sha256`；
   - macOS 的 `osx-arm64.dmg` 和对应的 `.sha256`；
   - 版本的 JSON 清单。
2. 把只含 README 的固定提交推到 Gitee，并推送 `vX.Y.Z` tag；只有在 GitHub 的通道确实推进到这个版本时，才推送 `channel-<channel>` tag。
3. 创建 Gitee Release，或者找到已有的 Release。
4. 一个一个上传文件，失败就重试；已经存在的同名安装包直接跳过，所以重跑时只补没传完的。
5. 先传安装包，全部成功后才传 JSON 清单，最后更新 `channel-<channel>` Release 里的通道清单。

脚本沿用 `release.yml` 中 `mirror-gitee` 已经写好的逻辑（固定提交、跳过已有文件、先删后传改为先传后删、manifest 最后传），只是改在本地运行。

### 判断"通道是否推进"

本地没有流水线的 `channel_advanced` 输出，脚本改为直接比较：从 GitHub 的 `channel-<channel>` Release 下载 `<channel>.json`，只有它的 `version` 等于本次版本时，才同步 Gitee 的通道。这样重跑旧版本不会让 Gitee 的通道回退。

### 凭据

- Gitee 私人令牌从环境变量 `GITEE_TOKEN` 读取，不写进仓库，也不作为命令行参数传入（避免留在 shell 历史里）。
- GitHub 端使用本机已登录的 `gh`。

### 优缺点

- 优点：不需要额外的机器，实现简单；国内网络上传 Gitee 一般很快。
- 缺点：每次发版需要有人手动运行一次，容易忘；Gitee 上的版本可能比 GitHub 晚。

## 方案二：国内自托管 GitHub Actions runner

在一台国内常开的机器或云服务器上安装 GitHub Actions 自托管 runner，让 `mirror-gitee` job 在这台机器上运行，发版后全自动同步。

### 改动

1. 在仓库的 Settings → Actions → Runners 中添加自托管 runner，并打上专用标签，例如 `gitee-mirror`。
2. 把 `mirror-gitee` job 的 `runs-on: ubuntu-24.04` 改为 `runs-on: [self-hosted, gitee-mirror]`，其余步骤不变。
3. `actions/download-artifact` 会从 GitHub 下载本次构建的包。国内访问 GitHub 也可能较慢，如果这一步成为瓶颈，可以改为让 runner 通过代理下载，或者改用 `gh release download`。
4. 把 job 的 `timeout-minutes` 调回与国内速度相符的值（例如 30 分钟），避免卡住时白等 2 小时。

### 机器要求

- 常开、能访问 GitHub 和 Gitee；Linux 最方便，因为现有脚本是 bash。
- 需要 `git`、`curl`、`python3`。
- 体量很小，最低配置的云服务器即可。

### 安全注意事项

- 自托管 runner 会执行工作流里的代码。它只能用于本仓库，并且**不能**让来自外部 fork 的 pull request 在上面运行。
- 用专用标签把这台 runner 限定给 `mirror-gitee` 使用，其他 job 继续用 GitHub 托管的 runner。
- `GITEE_TOKEN` 仍放在仓库的 Actions secrets 里，不要保存在 runner 机器上。

### 优缺点

- 优点：全自动，发版后不需要人工操作。
- 缺点：需要一台常开的国内机器，并负责维护（runner 升级、磁盘清理、机器宕机）。

## 建议

- 短期用方案一：实现成本低，马上就能把 Gitee 上的包补齐。
- 如果发版频率高，或者经常忘记手动同步，再升级到方案二。两个方案上传逻辑相同，可以共用同一份脚本。
- 在落地任一方案之前，应先把 `release.yml` 里的 `mirror-gitee` 改为只能手动触发（或暂时关闭），否则每次发版都会白跑 2 小时然后报红。
