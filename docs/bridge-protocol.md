# 桥接协议（`GET /status`，schema 1）

Windows Island 的**任务进度**不直接读取任何 Agent 运行时的内部文件，而是轮询一个本地 HTTP 桥接：

```
GET http://127.0.0.1:8787/status
```

桥接负责把任务会话、当前动作、待审批 / 提问、本轮花费等整理成下面的 JSON。本文档是协议的唯一公开说明；[`examples/mock-bridge.mjs`](../examples/mock-bridge.mjs) 是一个完整可运行的演示实现。

> 本仓库**不包含**真实桥接实现。应用在无桥接时仍可正常使用系统性能、置物架 / 剪贴板、无线设备、设置等功能；任务进度显示为「桥接未启动」。仓库自带的 `tests/fixtures/*.json` 与演示桥接全部是**合成数据**。

## 1. 连接与轮询行为

| 项 | 行为 |
|---|---|
| 默认地址 | `http://127.0.0.1:8787/status`（仅回环地址） |
| 覆盖地址 | 环境变量 `ISLAND_BRIDGE_URL`，必须是 `http` / `https` 绝对地址；非法值回退默认；设置后不再自动拉起本地桥接 |
| 方法 | 仅 `GET`，不带请求体、不发送本地数据、不需要认证头 |
| 轮询间隔 | 1 秒（`PollIntervalMs`） |
| 单次超时 | `max(800ms, 间隔×2)`，默认 2 秒 |
| 离线重试 | 失败后等待 `max(2000ms, 间隔×2)`（默认 2 秒）再试 |
| 展开时 | 调用 `Poke()` 立即重新请求一次（同一时刻只允许一个请求在飞）；等价于额外一次 `GET /status` |
| 应用不会调用 | 除 `/status` 外的任何路径；不会向桥接上传或 POST 数据（`/poke` 是演示桥接预留的端点，本应用不请求） |
| 解码 | UTF-8 JSON，`System.Text.Json` 反序列化；未知字段忽略；字段名大小写不敏感；数字可从字符串读取 |

**失败 / 离线**：HTTP 非成功状态、超时、连接拒绝、空响应、JSON 解析异常，均生成一个本地离线快照（不是桥接协议的一部分），界面显示「桥接未启动」的任务胶囊与担心的盯盯；1 秒后重试（实现为 `max(2s, …)`）。

**自动启动桥接**（`StartBridge`）：当使用默认地址（未设置 `ISLAND_BRIDGE_URL`）且连续 2 次轮询离线时，或用户点托盘 / 右键菜单「启动桥接」时，程序寻找 `bridge.mjs` 并以 `node <script>` 启动：

1. `ISLAND_BRIDGE_DIR`：指向含 `bridge.mjs` 的目录，或直接指向 `.mjs` 脚本文件（设置后**只**认这个路径，无效则放弃，不回落）；
2. `%LOCALAPPDATA%\WindowsIsland\bridge\bridge.mjs`；
3. 程序所在目录 `bridge\bridge.mjs`；
4. 从仓库 `bin\Release\net10.0-windows` 运行时，仓库根目录 `bridge\bridge.mjs`。

`node` 必须在 `PATH` 中。找不到时只写日志、不弹窗；仓库自带的 `examples/mock-bridge.mjs` 不会被自动探测。

## 2. 响应结构

完整示例见 [`tests/fixtures/multi.json`](../tests/fixtures/multi.json)。骨架：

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
      "workspace_name": "acme-api",
      "title": "订单接口分页与排序",
      "state": "running",
      "model": "deepseek-flash",
      "model_provider": "deepseek-official",
      "turn": 3,
      "step": 12,
      "turn_started_at": 1798084708000,
      "step_started_at": 1798084791000,
      "last_event_at": 1798084796000,
      "counts": { "turns": 3, "steps": 48, "tools": 57 },
      "turn_cost": 1.284,
      "turn_cost_usd": 0.1783,
      "turn_plan_cost": 0.8562,
      "turn_plan_cost_usd": 0.1189,
      "turn_plan_priced": true,
      "cost_day_total": 6.42,
      "cost_day_total_usd": 0.8917,
      "pending": null,
      "current": { "label": "运行测试", "detail": "node --test tests/orders.test.js", "started_at": 1798084791000 },
      "recent": [
        { "label": "执行命令", "detail": "npm test -- orders", "state": "succeeded", "at": 1798084785000 }
      ]
    }
  ]
}
```

### 2.1 顶层字段

| 字段 | 类型 | 必填 | 说明 / 当前界面用途 |
|---|---|---|---|
| `schema` | int | 推荐 | 协议版本，当前为 `1`；解析器不强制校验，但请保持 `1` |
| `generated_at` | epoch ms | 推荐 | 快照生成时间；当前版本解析但不用于计算等待时长（等待用本机时钟与 `since`） |
| `host` | string | 可选 | 生成快照的机器标识；解析但不显示，建议用中性名（如 `demo-pc`），勿放敏感主机名 |
| `money` | object | 推荐 | `symbol` 用于金额前缀（如 `¥`）；`currency`、`exchange_rate` 解析但当前不显示 |
| `agents` | array | 是 | 会话 / 任务列表；为空表示无任务 |

### 2.2 `agents[]`

| 字段 | 类型 | 必填 | 说明 / 当前界面用途 |
|---|---|---|---|
| `provider` | string | 可选 | 运行时来源（如 `dsh`）；解析但不显示 |
| `session_id` | string | 是 | 会话 ID；点击进度行时复制 / 拼会话链接 / 打开 DSH 时使用 |
| `workspace` | string | 可选 | 工作区路径；解析，当前进度行不显示（注意勿放敏感路径，日志/调试可能看到） |
| `workspace_name` | string | 推荐 | 工作区名；`title` 缺失时作为标题回退 |
| `title` | string | 推荐 | 会话 / 任务标题；进度行、收起胶囊、审批/提问文案显示。建议简洁（收起态空间有限会截断） |
| `state` | string | 是 | `running` / `idle` / `paused`。进度页只列 `running` 或带 `pending` 的会话；`paused` 在收起态可显示「已中断」；`idle` 用于无任务时的性能胶囊判断 |
| `model` | string | 推荐 | 模型名；界面显示为短名（含 `flash`→`Flash`、`claude`→`Claude`、`gpt`→`GPT`、`gemini`→`Gemini`、`pro`→`Pro`，否则原样/截断 16 字符） |
| `model_provider` | string | 可选 | 模型来源。用于「外部模型」判断：非空且**不以 `deepseek` 开头**（忽略大小写，如 `opencode-go`）视为外部通道；缺省按非外部处理（兼容旧桥接） |
| `turn` | int | 推荐 | 当前轮次（`counts` 缺失时回退显示） |
| `step` | int | 推荐 | 当前步数（`counts` 缺失时回退显示；收起态「第 N 步」用 `step`） |
| `turn_started_at` | epoch ms | 可选 | 本轮开始时间；解析，当前不显示 |
| `step_started_at` | epoch ms | 可选 | 当前步开始时间；解析，当前不显示 |
| `last_event_at` | epoch ms | 推荐 | 最近活动时间；用于同优先级下的排序 |
| `counts` | object | 推荐 | `{ turns, steps, tools }`；进度行显示「第 X 轮 · 第 Y 步 · 工具 Z 次」。缺失时 turns/step 回退 `turn`/`step`，tools 显示 `0` |
| `turn_cost` | number\|null | 可选 | 本轮按量花费（展示币种单位，如人民币元）；用于「本轮 ¥x.xx」，缺失显示 `—` |
| `turn_cost_usd` | number\|null | 可选 | 本轮按量花费（USD）；解析，当前不显示 |
| `turn_plan_cost` | number\|null | 可选 | 本轮已核价的订阅（Plan）API 等值（展示币种单位）；仅在 `turn_plan_priced` 为真且本字段与 `turn_plan_cost_usd` 都有值时显示 |
| `turn_plan_cost_usd` | number\|null | 条件 | Plan 等值（USD）；**参与 `HasTurnPlanCost` 判定**（必须非空），当前不单独显示 |
| `turn_plan_priced` | bool | 条件 | 本轮全部 Plan 调用均已核价时为 `true`；缺省 `false`（不展示 Plan 等值，避免把缺失/0 当金额） |
| `cost_day_total` | number\|null | 可选 | 当日累计花费；解析，当前不显示 |
| `cost_day_total_usd` | number\|null | 可选 | 当日累计花费（USD）；解析，当前不显示 |
| `pending` | object\|null | 是（可为 `null`） | 当前待处理项；见 2.3 |
| `current` | object\|null | 推荐 | 当前动作；`label` 短标签、`detail` 细节、`started_at` epoch ms。进度行显示 `label · detail`（`detail` 为空只显示 `label`）；`current` 缺失时行内不显示动作 |
| `recent` | array | 可选 | 最近动作 `{label, detail, state, at}`；**当前版本解析但不直接显示**，保留用于兼容 / 扩展；可安全置空数组 |

> 金额字段是**展示用数字**（不是字符串），解析器期望 JSON number 或数字字符串；`null` / 缺失按「无值」处理，不会伪装成 `0`。

### 2.3 `pending`（待审批 / 待回答）

```json
"pending": {
  "kind": "approval",
  "id": "demo-approval-1",
  "since": 1798084758000,
  "tool": "shell",
  "detail": "准备执行 npm run build 验证打包结果，是否允许？",
  "count": 1
}
```

| 字段 | 类型 | 说明 |
|---|---|---|
| `kind` | string | `approval` = 待审批（琥珀色，`待你审批`，收起态附带工具名）；`question` = 待回答（蓝色，`待你回答`，收起态附带问题开头）。任何非 `approval` 的 pending 都按待回答处理 |
| `id` | string | 待处理项标识；至少非空，当前仅用于解析 / 未来去重 |
| `since` | epoch ms | 等待开始时间；界面用本机时钟 − `since` 显示「已等待 42s / 3分 / 1小时」。时钟偏差会导致等待时长偏差 |
| `tool` | string | 工具名（如 `shell`、`ask_user_question`）；进度行与收起态显示 |
| `detail` | string | 原因 / 问题文本；`approval` 时用于行内「待审批：…」、收起态在展开后可见；`question` 时用于行内「提问：…」与收起态副文案开头。可放较长文本（单行压缩显示） |
| `count` | int | 同一次等待的计数；`>1` 时状态徽标追加 `×N` |

`pending` 非空即视为「待确认」；优先级高于普通运行中任务。进度行徽标为「待审批 · 42s」「待回答 · 18s」；收起态颜色随 `kind` 变化。

### 2.4 花费显示规则（唯一实现：`AgentRowView.Update`）

按顺序判断：

1. **Plan 等值**：`turn_plan_priced == true` 且 `turn_plan_cost` 与 `turn_plan_cost_usd` 均为数字 → `本轮 Plan 等值 <symbol><turn_plan_cost 四位小数>`。含义是订阅调用按模型价折算的本轮 API 等值，**不是现金扣款**；与 DSH 底部「本会话」累计口径不同。
2. **外部模型占位**：否则，若 `model_provider` 非空且不以 `deepseek` 开头 → `本轮 外部`（即使 `turn_cost` 有值也不展示，表示该通道未核价 / 无现金口径）。
3. **按量**：否则 → `本轮 <symbol><turn_cost 两位小数>`；`turn_cost` 为 `null` 时显示 `本轮 —`。

> 旧桥接没有 `model_provider` / Plan 字段时：`model_provider` 视为空 → 非外部；`turn_plan_priced` 默认 `false` → 回退 `turn_cost`，行为与早期版本一致。不要为了让界面出现数字而把未核价写成 `0` 或伪造 `priced: true`。

### 2.5 焦点与排序

- **进度页**：仅列出 `state == "running"` 或 `pending != null` 的会话；排序：有待处理项优先 → 运行中 → 其余；同档按 `last_event_at` 降序。超过行数上限时折叠为「还有 N 个任务未显示」。
- **收起态焦点**：`pending != null` 优先，其次 `running`，再其次 `last_event_at` 最大的会话；任务胶囊右侧显示焦点任务的「第 N 步」或待处理项；运行中/待确认总数 >1 时显示 `×N`。
- **性能胶囊**：`IdleMinimal` 开启且未离线、没有 `running` / `pending` 的会话时，收起态显示 CPU/GPU/内存胶囊；`idle` 的会话仍留在 `agents` 中不妨碍此判断。
- **「桥接未启动」**：离线是客户端本地状态，不是 `state` 值。

## 3. 兼容性

- 当前 `schema` 值为 `1`；**新增字段应是可选的、有安全缺省值的**；不要改变已有字段的类型 / 单位；
- 迁移期可同时提供新旧字段（如 `turn_cost` 与 Plan 字段并存），由应用按 2.4 的优先级选择；
- 若未来需要破坏性变更，请使用新的 `schema` 值并在文档中说明；应用端目前不校验 `schema`，会尽力按 schema 1 解析；
- `tests/checks.mjs` 会校验四个 fixture 的字段与场景约束；修改协议时请同步更新本文档、fixtures、`tests/checks.mjs` 与 `docs/configuration.md`（若涉及环境变量）。

## 4. 演示桥接 `examples/mock-bridge.mjs`

零依赖 Node 18+ 脚本，仅监听 `127.0.0.1`，不读写用户数据、不访问外网。它读取 `tests/fixtures/<scenario>.json`，并把其中所有时间戳平移到**当前时刻**（保留相对间隔），因此「已等待 42s」「最近动作」等看起来是实时的。

```powershell
node examples\mock-bridge.mjs                            # 默认 scenario=multi，端口 8787
node examples\mock-bridge.mjs --scenario pending          # 待审批场景
node examples\mock-bridge.mjs --scenario idle --port 18787
node examples\mock-bridge.mjs --delay 300                 # 模拟慢响应（毫秒）
node examples\mock-bridge.mjs --help
```

| 选项 | 默认 | 说明 |
|---|---|---|
| `--scenario` | `multi` | `idle`（全部空闲）、`multi`（3 个运行中任务，三种花费显示）、`pending`（待审批）、`question`（待回答） |
| `--port` | `8787`（或环境变量 `PORT`） | 监听端口，`0` 表示由系统分配；只绑定 `127.0.0.1` |
| `--delay` | `0` | 每次响应前的人为延迟（毫秒） |

端点：`GET /status` 返回当前场景快照；`GET/POST /poke` 返回 `{"ok":true,"at":<ms>}`；`GET /` 返回纯文本说明；其它路径 `404`。端口占用时会给出明确错误退出（不会去杀占用者）。

如果 8787 已被真实桥接占用，换端口启动演示桥接后，用环境变量让岛指向它：

```powershell
node examples\mock-bridge.mjs --port 18787 --scenario idle
$env:ISLAND_BRIDGE_URL = 'http://127.0.0.1:18787/status'
.\bin\Release\net10.0-windows\Island.exe
```

不想起 HTTP 服务时，`$env:ISLAND_MOCK = '<JSON 文件绝对路径>'` 可让 `BridgeClient` 直接读文件作为快照（字段格式完全相同，跳过 HTTP；时间戳不会自动平移）。

## 5. 实现一个真实桥接（最小清单）

1. 在 `127.0.0.1:8787` 起一个 HTTP 服务，`GET /status` 返回 UTF-8 JSON，`Content-Type: application/json`；
2. 至少为每个活跃会话提供：`session_id`、`title`、`state`、`model`、`turn`、`step`、`counts`、`last_event_at`、`current`、`pending`、`money`；
3. 有待审批 / 提问时填 `pending`（`kind`、`since`、`tool`、`detail`、`count`），并把 `state` 保持为 `running`；处理完把 `pending` 置 `null`；
4. 花费：官方按量填 `turn_cost`；外部通道填 `model_provider`（非 `deepseek*`）；只有确认本轮订阅调用全部核价时才填 `turn_plan_priced: true` 与两个 Plan 字段；
5. 不要返回真实凭据、文件全文、密钥或与界面无关的隐私；`title` / `detail` 会显示在桌面悬浮层上，请控制长度并避免把整段敏感内容塞进去；
6. 只监听回环地址；如果你必须跨机 / 加认证，请自行确保传输安全并让用户显式设置 `ISLAND_BRIDGE_URL`；
7. 可在 `bridge.mjs` 中按需要实现 `POST /poke`（应用目前不调用；预留给需要「立即刷新」语义的桥接）。

> 提示：应用对 `/status` 文本只做 JSON 解析与界面展示，不执行其中的任何指令 / 脚本 / HTML；把异常长的字段、畸形 JSON 当作常见输入处理（返回 4xx / 截断文本）能获得更好的界面体验。

## 6. 安全注意

- 协议默认无认证，依赖**回环地址**隔离；不要在不可信网络暴露 8787；
- `ISLAND_BRIDGE_URL` 是用户显式配置，可指向其它地址；远程地址的数据同样会出现在桌面悬浮层与任务行中，请自担信任风险；
- 桥接日志与应用日志都应视为敏感数据（可能包含任务标题 / 审批原因 / 工作区名）；公开贴出前请脱敏。
