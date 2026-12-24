# DSH 工作进度桥接（`bridge.mjs`）

Windows Island 自带的**真实 DSH 桥接**：只读解析本机 DeepSeek Harness（DSH）的会话日志与花费账本，在回环地址上提供一份 JSON（`GET /status`，schema 1），供 Windows Island 显示任务进度、当前动作、审批 / 提问提醒与本轮花费，也可被任何本地 HTTP 客户端直接读取。

- **只读**：不写 DSH 的文件、不改 DSH 配置、不向外部网络发请求、不注入 DSH 进程；
- **零 npm 依赖**：只用 Node.js 内置模块（`node:fs / os / path / zlib / http / url`）；用到 `zlib` 的 zstd，需要 **Node.js 22.15+**（推荐 24 LTS）；
- **仅回环监听**：默认 `127.0.0.1:8787`，不接受外部连接、无认证（不要把端口暴露到不可信网络）；
- **可选花费**：若本机 DSH 配置里装有 `dsh-cost-meter` 插件，桥接会复用它的算法现算本轮花费；找不到时其余功能照常，仅花费字段为 `null`（不会崩）。

协议字段、精度口径与兼容策略见 [`docs/bridge-protocol.md`](../docs/bridge-protocol.md)；设置 / 环境变量总表见 [`docs/configuration.md`](../docs/configuration.md)。

## 快速开始

### 方式 A：由 Windows Island 自动启动（推荐）

从源码构建 / 下载 CI 产物后，`bridge\bridge.mjs` 会随构建输出复制到 `Island.exe` 同目录的 `bridge\` 下。启动 `Island.exe` 后：

1. 轮询默认地址 `http://127.0.0.1:8787/status`；连续离线 2 次且未设置 `ISLAND_BRIDGE_URL` 时，会尝试寻找 `bridge.mjs` 并用 `node "<script>"` 在后台启动；
2. 查找顺序：`ISLAND_BRIDGE_DIR`（显式指定目录或 `.mjs` 文件，设了但无效则不回落）→ `%LOCALAPPDATA%\WindowsIsland\bridge\bridge.mjs` → `Island.exe` 同目录 `bridge\bridge.mjs` → 从仓库 `bin\Release\net10.0-windows\` 运行时的仓库根 `bridge\bridge.mjs`；
3. 需要 `node` 在 `PATH` 中；找不到 Node / 脚本时只在日志里提示，不弹窗（此时仍可用演示桥接或手动启动）。

### 方式 B：手动启动

```powershell
# 在仓库根目录（或构建产物目录）运行；默认 http://127.0.0.1:8787/status
node bridge\bridge.mjs

# 换端口 / 指定 DSH 配置目录
$env:ISLAND_BRIDGE_PORT = '17887'
$env:DSH_HOME = 'D:\path\to\.dsh'
node bridge\bridge.mjs
```

Windows 也可以双击 `bridge\start-bridge.cmd`（默认端口 8787；保持窗口开启，Ctrl+C 停止）。启动后浏览器或 `curl http://127.0.0.1:8787/status` 应返回 JSON；控制台第一行会打印实际地址与 DSH 目录。

> 若改了 `ISLAND_BRIDGE_PORT`，客户端的默认地址仍是 8787，需要同时设置 `ISLAND_BRIDGE_URL=http://127.0.0.1:<端口>/status`（设了自定义地址后，客户端不再自动拉起桥接）。

## 数据来源（全部只读）

默认根目录 `%USERPROFILE%\.dsh`，可用 `DSH_HOME` 覆盖：

| 路径（相对 `DSH_HOME`） | 用途 |
|---|---|
| `sessions\<工作区>\session-*\*.jsonl.zstd` | DSH 会话日志（常见文件名 `session.v4.jsonl.zstd`）。每追加一段就压一帧 zstd，多帧拼接；桥接按帧切分后逐行解析 JSONL 事件 |
| `storages\cost-meter\ledger.json` | 花费账本（`dsh-cost-meter` 写入），提供 `money`（币种 / 符号 / 汇率）与 `cost_day_total`；账本缺失时默认 USD / `$` / 1 |
| `storages\workspace.json` | 工作区 `path → title` 映射，用于 `workspace_name`；缺失时回退路径 basename |
| `profiles\<profile>\node_modules\dsh-cost-meter\lib` | 可选的 DSH 花费插件；自动在此寻找 `turn-cost.js`（另需 `backfill.js`），或用 `ISLAND_COST_METER_LIB` 直接指定 lib 目录 |

### 可选的 `dsh-cost-meter`

`bridge.mjs` 不打包、不复制 `dsh-cost-meter` 的代码；只在运行时动态 `import()` 本机 DSH 已安装的模块：

- `backfill.js` 的 `replaySessionRecords(...)` 与 `turn-cost.js` 的 `costFromSamples(...)`；
- 找不到目录 / 模块 / 导出时打印 `[cost]` 警告并继续，`turn_cost*`、`turn_plan_cost*` 为 `null` / `false`；`cost_day_total*` 仍从账本读取；
- 两者同时可用时，才按 DSH 同一套算法给出本轮花费；`turn_plan_cost*` 的金额在插件返回 `apiCost` 与 `calls` 拆分时给出（旧版无拆分时为 `null`），是否可展示由 `turn_plan_priced`（本轮 Plan 调用是否全部已核价）决定，客户端仅在 `true` 时显示 Plan 等值。

`dsh-cost-meter` 属于用户本机 DSH 安装，受其自身许可约束；本仓库不包含其源码或价格表。

## 环境变量

全部可选；在启动桥接的进程 / 终端中设置（`$env:NAME='value'`）。

| 变量 | 默认 | 说明 |
|---|---|---|
| `ISLAND_BRIDGE_PORT` | `8787` | 监听端口（改端口时同步设置客户端的 `ISLAND_BRIDGE_URL`） |
| `ISLAND_BRIDGE_HOST` | `127.0.0.1` | 监听地址。仅建议回环地址；改成非回环等于把本机任务标题 / 审批内容暴露给网络 |
| `DSH_HOME` | `%USERPROFILE%\.dsh` | DSH 配置目录 |
| `ISLAND_BRIDGE_DEBUG` | 未设置 | 设为 `1` 时每次刷新 / 请求输出会话数、焦点状态、步数、工具数（不含任务标题）；排查用 |
| `ISLAND_BRIDGE_HOSTNAME` | `os.hostname()` | 覆盖 `/status` 的 `host` 字段（客户端当前不展示；演示 / 测试可设 `demo-pc`） |
| `ISLAND_COST_METER_LIB` | 自动发现 | `dsh-cost-meter/lib` 目录；仅影响本轮花费字段 |

## 接口

| 请求 | 响应 |
|---|---|
| `GET` / `HEAD /status` | `200`，`application/json; charset=utf-8`，`Cache-Control: no-store`，正文为最新快照（约每 2 秒刷新，按请求返回当前缓存） |
| `GET` / `HEAD` 其它路径 | `200`，`text/plain` 一行说明（这就是一个只读进度接口，不提供页面 / `/poke`） |
| 其它方法（POST 等） | `405`，`GET only` |

响应骨架（详见 [`docs/bridge-protocol.md`](../docs/bridge-protocol.md)）：

```json
{
  "schema": 1,
  "generated_at": 1798084800000,
  "host": "demo-pc",
  "money": { "currency": "CNY", "symbol": "¥", "exchange_rate": 7.2 },
  "agents": [
    {
      "provider": "dsh",
      "session_id": "session-demo-0001",
      "workspace": "D:\\demo\\acme-api",
      "workspace_name": "Acme API",
      "title": "合成任务 Alpha",
      "state": "running",
      "model": "deepseek-v4.1-flash",
      "model_provider": "opencode-go",
      "turn": 1, "step": 2,
      "counts": { "turns": 1, "steps": 2, "tools": 2 },
      "pending": { "kind": "approval", "id": "appr-1", "since": 1798084790000, "tool": "shell", "detail": "准备执行发布脚本，是否允许？", "count": 1 },
      "current": { "label": "执行命令", "detail": "npm run deploy", "started_at": 1798084790000 },
      "turn_cost": 3.6, "turn_plan_cost": 2.16, "turn_plan_priced": true,
      "cost_day_total": 18, "cost_day_total_usd": 2.5
    }
  ]
}
```

### 口径摘要

- **列出范围**：只列最近 24 小时有活动、且真正跑过回合（`turn/start` 或 `step/start` 计数 >0）的会话，最多 6 个，按 `last_event_at` 降序；`state` 由事件推导；
- **`state`**：`turn/end` 已收尾 → `idle`；有未完成工具调用 / 审批挂起 → 无条件 `running`；否则最后一个事件在 15 分钟内 → `running`；超过 15 分钟且本轮未收尾 → `paused`（DSH 可能已退出）；
- **`pending`**：未决定的 `approval/asked`（`kind:"approval"`，`tool` 为工具名、`detail` 为原因摘要，`count` 为并发审批数）优先；否则挂起的 `ask_user_question` 工具调用（`kind:"question"`，`detail` 为问题文本）。`approval/decided`、`tool/result`、`turn/start`、`turn/end` 会清除对应项；桥接绝不会替用户做决定；
- **`current`**：有挂起工具调用时是最后一个挂起调用的动作摘要；否则运行中是「等待模型输出」，中断是「会话中断」，空闲是「空闲」；
- **`model` / `model_provider`**：最近一次 `assistant/message` 或 `request/header` 的模型与 DSH provider id（会话中途切模型只代表最近一次）；
- **花费**：`turn_cost` 等以 `money.symbol` 展示币种给出（账本内部 USD，按 `money.exchange_rate` 折算）；`*_usd` 为原始 USD；「Plan 等值」是订阅用量按模型价折算的 API 等值，不是实际扣款，也不等于 DSH 侧栏的「本会话」累计；缺失 / 未核价时不要显示成 0。

## 排障

- **`/status` 返回 `agents: []`**：最近 24 小时没有真正执行过回合的 DSH 会话；先用 DSH 跑一轮，或确认 `DSH_HOME` / `DSH_HOME` 下的 `sessions` 路径是否正确。
- **一直显示「已中断」（`paused`）**：DSH 已退出而会话没有 `turn/end`；重新在 DSH 里继续会话后恢复。
- **端口被占用**：已有桥接在跑（默认 8787）；不要重复启动。要并存时给新进程设 `ISLAND_BRIDGE_PORT`，并让客户端用 `ISLAND_BRIDGE_URL` 指向它。
- **所有会话没有本轮花费**：日志里找 `[cost] 未找到 dsh-cost-meter` 或 `[cost] 加载 ... 失败`。确认 DSH profile 的 `node_modules\dsh-cost-meter\lib` 存在，或设 `ISLAND_COST_METER_LIB`；旧版插件 / 未核价时 Plan 字段为空是预期。
- **`Cannot read properties of undefined (reading 'zstdDecompressSync')` / 解不出会话**：Node 版本过旧，需要 22.15+（推荐 24）；`node -v` 确认。
- **启动即退出且无输出**：用终端直接运行 `node bridge\bridge.mjs` 查看错误；`start-bridge.cmd` 失败时会 `pause`。
- **隐私**：`/status` 含任务标题、工作区路径、审批原因 / 提问文本与花费；仅用于本机回环展示。不要将真实 `/status`、日志或含真实任务的截图贴到公开 Issue（参考 [`SECURITY.md`](../SECURITY.md) 与 [`tests/SMOKE.md`](../tests/SMOKE.md)）。

## 自检

```powershell
node tests/bridge.mjs      # 合成 DSH_HOME、多帧 zstd 增量、审批/提问/暂停与花费分支（不读取真实 DSH）
node tests/checks.mjs      # 协议 fixtures 与演示 mock 桥接
```

测试在临时目录构造合成 DSH 日志（`tests/bridge.mjs`），不读取、不复制真实 `.dsh` 数据。
