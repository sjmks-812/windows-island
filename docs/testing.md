# 测试与验证

本文档说明仓库自带的测试 / 回归工具、如何读懂失败证据，以及如何用合成数据生成干净截图。所有测试数据必须是合成的（见 [CONTRIBUTING.md](../CONTRIBUTING.md)）。

## 1. 快速命令

```powershell
# 数据 / 演示桥接自检（零依赖，不需要构建；秒级）
node tests\checks.mjs

# 真实 DSH 桥接的合成 DSH_HOME 自动化测试（需要 Node 22.15+；约 5–10 秒）
node tests\bridge.mjs

# 剪贴板历史回归测试（需要 .NET 10 SDK；约 10–20 秒；只用临时 ISLAND_SETTINGS_DIR）
dotnet run --project tests\ClipboardStoreTests\ClipboardStoreTests.csproj -c Release

# 构建（0 error / 0 warning 为预期）
dotnet build Island.csproj -c Release

# 自动化 UI 回归（可选；需要交互式 Windows 桌面）
node .tools\build-tools.mjs     # 首次编译 .tools/bin/{Shot,Mouse}.dll
node .tools\verify.mjs          # 5 个 case；证据在 shots\verify\<stamp>\

# 本地开发循环
node .tools\dev.mjs build | run | stop
```

`.tools/*.mjs` 只用 Node 内置模块；其中 `verify.mjs` / `dev.mjs` / `build-tools.mjs` 用到了 `import.meta.dirname`，需要 Node 20.11+（推荐 22 / 24 LTS）；`examples/mock-bridge.mjs` 与 `tests/checks.mjs` 仅需 Node 18+；`bridge/bridge.mjs` 与 `tests/bridge.mjs` 需要 **Node 22.15+**（`zlib` zstd；推荐 24 LTS），应用本体不依赖 Node，但没有 Node 时真实任务进度桥接不会自动启动。

## 2. `tests/checks.mjs`（CI 必跑）

零依赖、进程内运行，不需要构建应用、不访问外网：

1. **fixtures 结构与场景**：`idle / multi / pending / question` 可解析；顶层 `schema / generated_at / host / money / agents` 与每个 agent 的必填字段、类型、时间戳、`counts`、`current`、`pending`、`recent` 校验；
2. **场景语义**：`idle` 全部空闲无 pending；`multi` ≥3 个运行中且包含「Plan 等值 / 外部模型 / 官方按量」三种花费样本；`pending` 有待审批；`question` 有待回答；`turn_plan_priced=true` 时两个 Plan 字段齐全；外部模型不声明 priced Plan 等值；
3. **隐私模式**：按解码后的 JSON 字符串检查——fixtures 的绝对路径只允许 `X:\demo\…` 合成目录（其余盘符路径视为回归），并禁止用户主目录、邮箱、微信账号 ID 形态、MAC 地址、疑似 Token / API Key 形态；`host` 固定为 `demo-pc`。与 `.gitignore`、PR 自查一起防止真实快照 / 私人标识回归；
4. **mock 桥接联调**：在**进程内**加载 `examples/mock-bridge.mjs` 的 `createMockServer`（随机端口，不 spawn 子进程），逐个场景请求 `GET /status`，校验 200 / JSON content-type / 字段与场景约束 / 时间戳平移到当前时刻 / 相对时间保留；并测 `GET /`、`POST /poke`、未知路径 404、`HEAD /status`。

预期输出末尾：`all checks passed (34 checks)`。CI 在 `windows-latest` 上先跑它、再跑 `tests/bridge.mjs` 与构建。

> 为什么不用子进程起 mock？受限执行环境里 Node 的子进程管道可能被拒绝（`spawn EPERM`）；进程内起服务让自检在任何沙箱 / CI 中都能跑。真实命令行用法在 `tests/SMOKE.md` 手工验证。

## 3. `tests/bridge.mjs`（真实 DSH 桥接测试，CI 必跑）

零依赖（Node 22.15+，用内置 `zlib.zstdCompressSync` 造多帧 zstd；推荐 24 LTS）。测试**不读取真实 `~/.dsh`**：每次在 `.tools/obj/bridge-test-*` 临时目录构造合成 `DSH_HOME`，用随机端口启动真实 `bridge/bridge.mjs`（共 4 次 spawn，约 5–10 秒），结束时清理临时目录与子进程。

合成 DSH_HOME 包含：`sessions/<合成工作区>/session-*/session.v4.jsonl.zstd`（**多帧** zstd 拼接 JSONL 事件，会话 A/B/C/D 标题均为「合成任务 Alpha…Delta」、路径 `D:\demo\...`）、`storages/cost-meter/ledger.json`（CNY / `¥` / 7.2、今日总额 2.5 USD）、`storages/workspace.json`（标题映射），以及假的 `dsh-cost-meter/lib/{backfill,turn-cost}.js`（只实现动态加载契约，**不是**真实价格插件）。

场景与断言（预期末尾 `bridge tests passed (72 checks)`）：

1. **无 cost-meter**：4 个会话全部列出（按 `last_event_at` 降序 A/B/D/C）；A 运行中待审批（`pending.kind=approval` 的 `id/tool/detail/count/since`、`current`=执行命令、`recent` 状态）；B 待回答（`question`）；C 正常收尾 `idle`；D 超 15 分钟未收尾 `paused`；`title / workspace_name / counts / model_provider` 正确；无插件时花费字段全 `null` / `false`，`cost_day_total` 仍由账本折算（18 / 2.5 USD）；`host` 用 `ISLAND_BRIDGE_HOSTNAME=demo-pc`，不写入测试机主机名；
2. **多帧 + 增量**：A 初始 3 帧、`counts {turns:1, steps:2, tools:2}`；追加第 4 帧（`tool/result` + `approval/decided` + `step/start` + `tool/call read`）后等 ≤2s 刷新 → 4 帧、`{1,3,3}`、审批清除、`current` 切到 `读取文件 README.md`、`recent` 状态更新，未改动的 B 保持；另断言 `GET /` 与其它 `GET` 路径 200 纯文本、`POST /status` 405 `GET only`、`HEAD /status` 200 无正文；调试日志有 `agents=4` 且不含任务标题 / 问题 / 审批原因；
3. **自动发现 + 新版插件拆分**：假 `dsh-cost-meter` 放在临时 `DSH_HOME/profiles/demo/node_modules/.../lib`；`turn_cost=3.6`（0.5 USD × 7.2）、`turn_cost_usd=0.5`、`turn_plan_cost=2.16`（0.3×7.2）、`turn_plan_cost_usd=0.3`、`turn_plan_priced=true`；日志记录已加载插件目录；
4. **`ISLAND_COST_METER_LIB` + 旧版插件（无 `apiCost/calls`）**：`turn_cost` 仍可用，`turn_plan_cost*` 为 `null`、`turn_plan_priced=false`；
5. **坏插件降级**：计价函数抛错被吞，4 个会话仍在、花费 `null / false`、其它字段与 `cost_day_total=18` 正常。

覆盖边界：不验证真实 `dsh-cost-meter` 的价格表 / 某版本 DSH 的完整兼容性（属本机 DSH 安装）；真实 `/status` 仅作人工检查、不纳入 CI。修改 `bridge/bridge.mjs`、协议字段或花费规则时同步更新本测试；**不要**把真实 `.dsh` 日志 / 标题当夹具提交。

## 4. `tests/fixtures/*.json`

全部为**合成演示数据**（`host: demo-pc`、`D:\demo\{acme-api,notes-web,docs-site}`、`session-demo-000N`）；时间戳固定为 `2026-12-24 12:00:00 +08:00` 附近，所以直接用 `ISLAND_MOCK` 时"已等待"会按当前时钟越走越长，这是预期；演示桥接会实时平移时间戳。

| 文件 | 场景 | 用于展示 / 测试 |
|---|---|---|
| `idle.json` | 3 个空闲会话 | 收起态性能胶囊（无运行中任务）、`verify.mjs` 的启动 / 几何 / 设置往返（设置 `ISLAND_MOCK` 为此文件） |
| `multi.json` | 3 个运行中会话 | 任务胶囊、进度页；含 Plan 等值（`turn_plan_cost 0.8562`）、外部通道（`model_provider: opencode-go` → 本轮 外部）、官方按量（`turn_cost 0.3421` → 本轮 ¥0.34） |
| `pending.json` | 1 个运行中 + `pending.kind=approval`（`since` 比基准早 42 秒） | 琥珀色待审批胶囊 / 徽标 / `待审批：…` |
| `question.json` | 1 个运行中 + `pending.kind=question`（早 18 秒） | 蓝色待回答胶囊 / 徽标 / `提问：…` |

改 fixtures 时同步 `tests/checks.mjs` 与 [`docs/bridge-protocol.md`](bridge-protocol.md)。**绝不要**把真实任务 / 快照贴进 fixtures。

## 5. `.tools/verify.mjs`（自动化 UI 回归）

### 前置

- Windows + 已成功 `dotnet build Island.csproj -c Release`（产物 `bin\Release\net10.0-windows\Island.exe`）；
- 已运行 `node .tools/build-tools.mjs` 生成 `.tools/bin/Shot.dll`（窗口矩形测量 / 截图）与 `Mouse.dll`（SendInput 辅助工具）；
- **交互式桌面会话**（窗口需要真实显示器；远程/无头会话可能测不到矩形）；建议在普通终端里运行，避免受限沙箱拒绝子进程管道或窗口枚举；
- 脚本自己用 `ISLAND_INSTANCE_SUFFIX` + 临时 `ISLAND_SETTINGS_DIR` 起独立实例，`ISLAND_MOCK` 指向 `tests/fixtures/idle.json`，`ISLAND_NO_TRAY=1`；**不点击、不移动鼠标**。

### 5 个 case

| case | 断言（摘要） |
|---|---|
| `startup` | 读取日志 `配置: 收起 …` 与自动生成的 `settings.json`：收起宽高、展开宽度、行数、字体缩放、吉祥物开关一致；日志无 `[ERR]`；进程存活 |
| `geometry` | 用 `ISLAND_DEBUG_LAYOUT=1` 取 `定位(启动) monitor=… scale=… 偏移=…`，用 `Shot.dll --rect <pid>` 读窗口物理矩形，核对宽度 = `(ExpandedWidth + 24×2) × scale`、高度 = `(面板 chrome + max(行数×74, 364) + 阴影留白×2 + 8) × scale`、顶边 = `monitorTop + (TopGap − 24 + offsetY) × scale`（±2 px） |
| `perf_page` | `ISLAND_FORCE_EXPAND=1 + ISLAND_PAGE=perf + ISLAND_TEST_TABS=1` 触发一次真实高度请求，核对 `高度请求 h ≈ chrome 61 + PerfPage.ContentHeight 364 = 425`（±3）且 `h` 与总高一致 |
| `tab_timing` | `ISLAND_TEST_TABS=1` 每 2.2 秒在 `perf ↔ shelf` 切页；统计「测试切页 → 高度请求」日志时间差，要求 ≥3 组 `< 20ms` |
| `settings_roundtrip` | ① `ISLAND_OPEN_SETTINGS=1 + ISLAND_SETTINGS_EXPORT` 导出 → 改小 `ExpandedWidth` → `ISLAND_SETTINGS_IMPORT` 导入，核对生效；② 写入一个 `position (96,48)` → `ISLAND_SETTINGS_RESET=1` 恢复默认，核对 `island` 回到导出时默认、而 `position` 保留 |

### 读结果

```powershell
node .tools\verify.mjs                          # 全部 case
node .tools\verify.mjs --only=geometry,startup  # 只跑指定 case
node .tools\verify.mjs --json                   # stdout 只留 JSON（进度走 stderr）
```

- 成功：退出码 0，`5 passed, 0 failed`，并确认**真实** `%LOCALAPPDATA%\WindowsIsland\settings.json` 的 mtime / 大小 / sha256 未变（"真实配置保护"）；
- 证据目录：`shots/verify/<yyyyMMdd-HHmmss>/`（已 gitignore）：`report.md`、每个 case 的 `cmd.txt`（阶段与环境白名单）、`log-tail.txt`、`rect.txt`（如测量）、`settings*.json` 副本、`export-*.json`；
- 失败：退出码 1；先看 `report.md` 的「失败原因」，再对照 `log-tail.txt` / `rect.txt`。/ 已知不覆盖：像素级 / OCR / 色彩比对，鼠标点击、拖拽、托盘菜单、微信 / 无线真实硬件事件（这些走 `SMOKE.md`）;
- 脚本会清理自己遗留的 `shots/verify/**/*.pid` 实例（按 pid 文件 + 进程镜像路径确认），不会杀其他 `Island.exe`；异常中断时请自行检查是否有测试实例残留。

## 6. `tests/SMOKE.md`（手工冒烟）

每次改动 UI / 交互 / 数据源后，按 [`tests/SMOKE.md`](../tests/SMOKE.md) 过一遍相关项并记录结果。它覆盖自动化不测的部分：悬停 / 钉住、拖动与磁吸、文件拖入拖出、剪贴板、托盘菜单、全屏细线、设置页滑块 / 调色盘 / 导入导出、吉祥物表情、微信 / 无线（真实或调试数据）。建议配合 `ISLAND_SETTINGS_DIR` 与 `examples/mock-bridge.mjs`，避免污染真实配置。

## 7. 生成干净截图（README / 文档用）

**截图里不能出现真实桌面、壁纸、其他窗口、真实任务 / 路径 / 设备名。** 仓库 `docs/assets/` 的当前截图做法：

1. **合成数据**：用 `tests/fixtures/{multi,idle,pending}.json` 经 `ISLAND_MOCK`（`pending` 用 `node examples/mock-bridge.mjs --scenario pending --port 18787` + `ISLAND_BRIDGE_URL` 保留 42 秒等待）启动；置物架截图额外在临时设置目录里 `shelf.items` 指向临时生成的占位文件、`clipboard.items` 填占位文本；
2. **隔离设置**：`ISLAND_SETTINGS_DIR=<临时目录>`、`ISLAND_INSTANCE_SUFFIX=-shot-<name>`、`ISLAND_NO_TRAY=1`、`ISLAND_NO_FULLSCREEN=1`、`ISLAND_NO_HOVER=1`、`ISLAND_PET_STATE=awake`、`ISLAND_POS=0,170`（把岛挪到屏幕中上部，避开真实顶部区域；不落盘）；
3. **干净背景**：启动一个置顶（TopMost）的无边框全屏 WinForms / WPF 窗体，画深蓝渐变 + 柔和光晕；它盖住桌面壁纸与其他窗口，岛本体置顶在其上。**不要**直接截真实桌面；
4. **裁切**：用 `.tools/bin/Shot.dll --rect <pid>` 取窗口物理矩形，再 `Shot.dll <out> x y w h` 截取「胶囊 + 阴影」或「面板 + 少量留白」；胶囊截图可裁 `560×96` 左右（含四周背景留白），展开面板 `622×374`（进度，3 行）/ `622×641`（性能）/ `622×440`（置物架）；
5. **检查**：逐张 `read_image` 确认无真实内容、无其他窗口；性能页显示的是当前机器实时采样（硬件型号、`Island` / `msedge` / `ChatGPT` 等进程名为正常本地采样；若介意可换一台干净演示机截图）；
6. 截图完成后的临时设置目录、占位文件、调试进程全部清理（`shots/`、`bin/`、`obj/` 本来就被 gitignore）。

> 当前 README 截图使用：`CollapsedWidth: 360`（演示设置，比默认 224 宽，便于展示完整任务名）、`ISLAND_PET_STATE=awake`；性能页三项数值为截图机器实时数据，胶囊中的电池 / CPU / GPU / 内存为实时或 `ISLAND_DEBUG_BATTERY=85` 强制演示值。全部界面元素来自实际运行的应用，无后期拼接。

## 8. CI 与本地差异

`.github/workflows/build.yml` 在 `windows-latest` 执行：

1. `actions/setup-node@v4`（Node 24）；
2. `node tests/checks.mjs`（数据 / mock 自检）；
3. `node tests/bridge.mjs`（真实 `bridge/bridge.mjs` 合成 DSH_HOME 测试，72 checks）；
4. `dotnet build Island.csproj -c Release --nologo`（Release 构建；`bridge\bridge.mjs` 等由 csproj 复制到输出 `bridge\`）；
5. `dotnet run --project tests/ClipboardStoreTests/ClipboardStoreTests.csproj -c Release`（剪贴板历史回归测试，42 checks）；
6. 上传 `bin/Release/net10.0-windows/` 为 artifact（未签名；内含 `bridge\`，解压/下载后即可由 `Island.exe` 自动启动真实桥接）。

`verify.mjs` **不在 CI 运行**（需要交互式桌面、真实窗口矩形与屏幕 DPI）；请在提交涉及动画 / 几何 / 切页 / 设置往返的改动时本地跑并在 PR 中贴出结果（`5 passed, 0 failed` 与耗时 / 关键数值）。`tests/SMOKE.md` 同理人工执行；在 PR 描述里写清验证方式与未验证项即可。

## 9. `tests/ClipboardStoreTests/`（剪贴板历史回归测试）

C# 控制台测试工程（`net10.0-windows`、`UseWPF`），通过 `ProjectReference` 引用真实应用程序集（`Island.csproj` 以 `InternalsVisibleTo` 开放内部类型给测试），**不读取也不写入真实 `settings.json`**（仅用临时 `ISLAND_SETTINGS_DIR`，结束后删除）。共 42 checks，覆盖：

- **数据层 `ClipboardStore`**：未固定满 30 条后新复制保留最新 30 条、淘汰最旧的（不再是旧实现那样保留最旧 30 条并删掉新记录）；`settings.json` 重载后顺序不变；固定 2 条 / 固定满 20 条时固定项不占未固定名额；满额时再次复制已有条目提到最前、去重、不丢失；`PushVersion` 只在成功记入时递增。
- **界面层 `ShelfPage.RefreshClipboard`**：在 STA 线程创建真实 WPF 控件（不显示窗口、不抢焦点），验证未固定满 30 条且滚到底部后新复制 c-31 会滚回顶部并显示在首行；满额时再次复制已有条目同样可见；固定 20 条 + 未固定 30 条时滚到底部再复制会滚过固定区、让最新未固定项出现在首行。这是对「新复制的内容无法出现在粘贴板上」的回归保护。
