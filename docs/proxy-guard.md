# 单端口代理策略预检（实验性）

仅适用于本地受信任的 Mihomo 兼容控制器。TermFold 不切换代理、不改系统设置。先更新并重启 SessionHost，旧宿主不识别此功能。分别在 Claude、Codex 工具预设的环境变量栏填入以下示例，按你的规则替换端口、目标域名、策略组和节点。此处的域名只是示例，不是完整域名清单。配置随会话保存，修改后需新建会话，历史重启使用创建时的配置。

Claude 示例：

```text
TERMFOLD_GUARD_MODE=strict
TERMFOLD_GUARD_PORT=7890
TERMFOLD_GUARD_API_PORT=9090
TERMFOLD_GUARD_DOMAINS=api.anthropic.com
TERMFOLD_GUARD_GROUP=Claude
TERMFOLD_GUARD_NODE=NodeA
```

Codex 示例：

```text
TERMFOLD_GUARD_MODE=strict
TERMFOLD_GUARD_PORT=7890
TERMFOLD_GUARD_API_PORT=9090
TERMFOLD_GUARD_DOMAINS=api.openai.com,chatgpt.com
TERMFOLD_GUARD_GROUP=Codex
TERMFOLD_GUARD_NODE=NodeB
```

移除所有 `TERMFOLD_GUARD_` 变量才关闭预检。任何残缺配置均拒绝。只影响带上述预设的启动和输入，不识别从普通 Shell 手动运行的工具。子进程使用 127.0.0.1 的 HTTP 或 mixed 端口，覆盖 HTTP_PROXY、HTTPS_PROXY、ALL_PROXY 并清除 NO_PROXY。

启动、恢复重启和每次 PTY 输入帧前检查控制器 `127.0.0.1` 的 `/configs`、`/rules`、`/proxies/{组名}`、`/proxies/{节点名}`。仅发 GET，不访问目标网站，不读取连接历史或订阅文件。只支持 rule 模式，按顺序处理 Domain、DomainSuffix、DomainKeyword。每个域名必须首次命中同一指定 Selector，所选节点必须为指定的受支持叶节点且 alive。前置 RuleSet、进程规则、嵌套组、鉴权失败、返回异常、超时 1.2 秒均拒绝。不要为了使用此功能关闭现有接口鉴权，也不要把密钥写入工具预设。控制器不提供兼容接口时请勿依赖此功能。

这是控制器策略快照，不验证真实出口 IP，不能保证网络隔离。CLI 可能忽略代理环境变量，输入前后的策略可能变化，已运行的请求、自动重试和后台任务不会被拦截。拒绝时该输入帧不转发、不重放，多帧输入已发送的部分无法撤回。每帧预检有额外开销，严格模式下可能影响输入流畅性。

离线回归：`dotnet run --project tests/ProxyChecks -c Release`。使用内存模拟接口，不连接任何本机控制器或外部服务。

## 待办：按 CLI 配置的启动前出口 IP 地区检测

拟在现有控制器策略预检之外（或作为更通用的默认方案），增加面向用户的**可视化地区检测设置**：

- **按工具独立配置**：在 `ToolProfile` 上支持「开启/关闭地区检测」及「允许的国家/地区代码白名单」（如 `TW`、`US`、`JP`、`SG`），并为常用 CLI（如 Claude Code 等）提供预设默认值，其余默认关闭。
- **启动前真实出口探测**：在启动 CLI 前，严格按照该工具最终合并后的代理环境变量（`HTTPS_PROXY` / `HTTP_PROXY` / `ALL_PROXY`，无则直连）探测真实出口 IP 归属国家/地区；不在允许列表内、检测失败或超时均阻止启动（Fail-Closed，不跨启动缓存结果），并明确提示当前检测到的地区与代理地址。
- **设置 UI**：在设置中提供「地区检测设置」弹窗/面板，按工具卡片展示检测开关、已选地区标签（支持移除）、代码/中英文模糊搜索添加以及预设默认说明。
- **已知边界**：仅作用于通过 TermFold 工具入口启动的会话（普通 Shell 内手动敲命令默认不拦截，如需覆盖需额外 shim/wrapper）；分流规则下通用探测域名与目标 API 域名可能存在出口差异，后续可评估支持自定义探测 URL。
