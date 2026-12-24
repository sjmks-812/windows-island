# 更新记录 / Changelog

本项目的显著变更记录在此文件。格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)，版本号遵循 [语义化版本](https://semver.org/lang/zh-CN/)。

## [Unreleased]

### 修复

- **剪贴板历史满 30 条后新复制的内容不再出现**：`ClipboardStore.Trim` 原来从尾部往前数未固定条目，超限时 `RemoveAt(i)` 删掉的其实是刚插入的最前面一条（保持最旧的 30 条）。改为从头数、只淘汰尾部更旧的条目；满额后新复制照常入历史并持久化。
- **剪贴板历史重载后顺序错乱**：`ClipboardStore.Load` 用不稳定的 `List.Sort` 按固定标记排序，会打乱同组内「新 → 旧」的顺序。改为稳定分组（固定在前，组内保持原顺序）。
- **满额且滚到底部时，新复制的内容看不到**：`ShelfPage.RefreshClipboard` 原来用「条数变多」判断新记录；未固定满 30 条后条数不再增长，列表会停在原来的滚动位置。新增 `ClipboardStore.PushVersion`，新复制（含把旧条目重新提到最前）时把最新一条滚进可见范围；固定项较多时滚过固定区再露出新记录。
- **新增 `tests/ClipboardStoreTests` 回归测试（42 checks）**：直接引用真实应用程序集，覆盖数据层淘汰 / 固定 / 重载顺序 / 去重 / `PushVersion`，以及 STA 线程真实 `ShelfPage` 控件的滚动可见性；CI 增加对应步骤。

## [1.1.0] - 2026-12-24

**真实 DSH 进度桥接随仓库交付**：别人克隆 / 下载 CI 产物并运行 `Island.exe`，即可显示本机 DeepSeek Harness（DSH）的真实任务进度，而不是只有客户端与合成演示。

### 新增

- **内置真实桥接 `bridge/bridge.mjs`**（原外部桥接迁入并统一为 Windows Island DSH Bridge）：只读本机 `DSH_HOME`（默认 `%USERPROFILE%\.dsh`）的 `sessions/**/session*.jsonl.zstd`（多帧 zstd JSONL 事件，按帧切分 + 增量读取）、`storages\cost-meter\ledger.json`（币种 / 汇率 / 今日总额）、`storages\workspace.json`（工作区标题），在 `127.0.0.1:8787` 提供 `GET/HEAD /status`（schema 1）；完整保留 716 行原始逻辑（running/idle/paused、待审批 / 待回答、current/recent/counts、多帧增量等）。
- **可选 `dsh-cost-meter` 计价**：自动在 `<DSH_HOME>\profiles\*\node_modules\dsh-cost-meter\lib` 或 `ISLAND_COST_METER_LIB` 查找，并动态加载其 `replaySessionRecords` / `costFromSamples` 给出本轮花费、Plan 等值与 `turn_plan_priced`；未安装 / 旧版 / 加载或计价失败时只影响花费字段，不崩溃；插件代码不随仓库分发。
- **构建随包复制**：`Island.csproj` 将 `bridge\bridge.mjs`、`README.md`、`start-bridge.cmd` 复制到输出目录 `bridge\`；从仓库或 CI artifact 运行 `Island.exe` 时，离线自动启动 / 菜单「启动桥接」可直接找到同目录桥接。
- **桥接环境变量**（新名，替代旧的个人脚本前缀）：`ISLAND_BRIDGE_PORT`（默认 8787）、`ISLAND_BRIDGE_HOST`（默认 127.0.0.1）、`ISLAND_BRIDGE_DEBUG`、`ISLAND_BRIDGE_HOSTNAME`（覆盖 `/status.host`）、`ISLAND_COST_METER_LIB`；`DSH_HOME` 保持。改端口时客户端同时设 `ISLAND_BRIDGE_URL`。
- **`bridge/README.md` 与 `bridge/start-bridge.cmd`**：公开的数据来源、可选插件、环境变量、HTTP 行为、口径与排障；通用 ASCII 批处理启动器（默认 8787）。
- **`tests/bridge.mjs`（72 checks）**：在临时目录构造合成 DSH_HOME（4 个合成会话、多帧 zstd、synth 账本 / workspace、假 `dsh-cost-meter`），以随机端口启动真实 `bridge/bridge.mjs`，覆盖 running / idle / paused、待审批（approval）与待回答（question）、多帧读取 + 追加增量、无插件（花费 null）/ 新版 Plan 拆分 / 旧版无拆分 / 坏插件降级、HTTP 行为与调试日志不含标题；不读取真实 `.dsh`。CI 新增 `setup-node@v4`（Node 24）并运行该测试。

### 变更

- 版本 `1.1.0`；README（中文 + 英文摘要）、`docs/bridge-protocol.md`、`docs/architecture.md`、`docs/configuration.md`、`docs/testing.md`、`tests/SMOKE.md` 更新为「仓库自带真实 DSH 桥接；演示桥接仅合成 / 可选」。
- 客户端 `StartBridge` 的注释与找不到脚本时的日志文案更新为仓库自带 `bridge\bridge.mjs`。
- **运行日志脱敏**：`island.log` 的「状态 ->」只记录状态（可选 `(性能胶囊)`），不再写任务标题；任务完成动画日志不再写标题；提示条日志不写标题 / 正文 / 设备名；微信日志（含 `ISLAND_DEBUG_WECHAT`）不写窗口标题 / 会话 / 发送人 / 正文，toast 样例只记数量；桥接调试仅输出计数与状态。配合文档的隐私承诺。

### 说明

- 真实 DSH 桥接依赖 Node.js 22.15+（内置 zstd；推荐 24 LTS）与 `node` 在 PATH；未安装 Node 时应用仍可用，仅任务进度显示「桥接未启动」。
- 真实桥接不随仓库分发凭据、真实 DSH 日志或真实 `/status`；`tests/fixtures` 与 `tests/bridge.mjs` 的数据全部合成。桥接默认无认证，仅适合回环地址；真实 `/status` 与桥接日志按敏感数据处理。
- `dsh-cost-meter` 与 DSH 本身不随本仓库分发；见 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)。

## [1.0.0] - 2026-12-24

首个公开开源版本（MIT）。在作者本地长期迭代的基础上，面向公开发布做了隐私与工程整理。

### 新增（功能）

- **贴顶胶囊外壳**：收起态任务胶囊 / 性能胶囊两种内容；悬停展开、左键钉住、右键菜单、托盘图标、拖动改位置（多屏按屏记忆 + 磁吸）、开机自启、单实例。
- **任务进度页**：运行中 / 待审批 / 待回答任务列表；模型、轮次、步数、工具次数、本轮动作；本轮花费（Plan 等值与外部模型 / 官方按量降级显示）；任务完成对勾动画；点击行复制会话 ID / 打开 DSH 首页 / 自定义会话链接模板。
- **系统性能页**：CPU / 显卡 / 内存主卡 + 磁盘 / 网络速率 + 进程排行（Win32 / PDH / DXGI，本地采样）。
- **置物架 / 剪贴板**：文件拖入拖出（只存路径）、剪贴板历史（仅文本、去重、固定、排除敏感格式、可关闭）；二次确认清空。
- **无线设备页**：只读枚举已配对蓝牙设备与系统电量；四档配色、低电 / 新连接提示；不扫描广播、不管理设备。
- **消息页与微信提醒**：窗口闪烁 / 弹窗信号 + 通知中心只读来源；微信绿提示条、消息页、未读角标、内存历史（≤50 条）；不注入、不解密、不联网。
- **吉祥物「盯盯」**：一对眼睛，7 状态 / 12 组表情，跟随光标、眨眼、打瞌睡、任务完成反馈；可关闭。
- **启动动画**：胶囊从屏幕中间弹开 + 盯盯睁眼打招呼；可关闭或随动画速度缩放。
- **全屏细线**：全屏自动收成细线，事件（提问 / 审批 / 完成 / 提示条）临时弹出；支持全屏隐藏应用名单。
- **设置窗口**：外观 / 颜色 / 行为 / 全屏 / 关于五页；深色主题、HSV 调色盘、即时预览、导入 / 导出整份配置、恢复默认（保留位置）。

### 新增（示例、工具与文档）

- `examples/mock-bridge.mjs`：零依赖演示桥接，四种合成场景（`idle` / `multi` / `pending` / `question`），支持 `--port`、`--delay`，时间戳实时平移；提供 `--help`。
- `tests/fixtures/*.json`：全部改写为合成演示数据（`host: demo-pc`、`D:\demo\...`），覆盖 idle / 多任务 / 待审批 / 待回答，以及 Plan 等值 / 外部模型 / 官方按量三种花费显示。
- `tests/checks.mjs`：零依赖自检（协议字段、场景覆盖、隐私模式扫描、进程内 mock 桥接联调）。
- `.tools/verify.mjs`：5 个自动化 UI 回归 case（启动 / 几何 / 性能页高度 / 切页时序 / 设置导出-导入-恢复默认）；`.tools/build-tools.mjs` 编译辅助工具；`.tools/dev.mjs` 精简为 build / run / stop。
- 开源工程文件：`LICENSE`（MIT）、`README.md`、`CONTRIBUTING.md`、`SECURITY.md`、`THIRD_PARTY_NOTICES.md`、Issue / PR 模板、GitHub Actions（Release 构建 + 自检）。
- 文档：`docs/architecture.md`、`docs/bridge-protocol.md`、`docs/configuration.md`、`docs/testing.md`、`tests/SMOKE.md`。

### 变更

- **桥接地址 / 启动路径不再硬编码**：新增 `ISLAND_BRIDGE_URL`（覆盖 `/status` 地址，默认 `http://127.0.0.1:8787/status`）与 `ISLAND_BRIDGE_DIR`（指定 `bridge.mjs` 所在目录或脚本），并支持 `%LOCALAPPDATA%\WindowsIsland\bridge\`、程序目录 `bridge\` 等自动探测；找不到时只记日志，不弹窗。自定义桥接地址时不自动拉起本地桥接。
- 应用元数据更新：版本 `1.0.0`、Product / Company / 版权与仓库信息；许可证表达式 MIT。
- 源码注释统一去除个人路径、机器名、内部开发日期与个人决定口吻；第三方设计参考统一注明为 Daozai。
- `.gitignore` 补全本地工作日志、私有提示词目录、`.env`、IDE 文件、日志与构建产物。

### 移除 / 隐私整理

- 不随公开仓库分发内部交接文档、内部调研笔记、私有提示词、开发工作日志与真实运行截图；
- 全部历史截图替换为基于合成数据重新拍摄的干净截图（`docs/assets/`，深色演示背景，无桌面 / 壁纸 / 其他窗口）；
- 第三方参考位图不随仓库分发；致谢与上游 MIT 许可保留在 `THIRD_PARTY_NOTICES.md`。

### 说明

- 1.0.0 仅含客户端与合成演示桥接，真实 DSH 桥接尚未随仓库分发（1.1.0 起已内置 `bridge/bridge.mjs`）；任何版本都不包含真实任务数据。
- 当前版本未提供已签名安装包；请从源码构建或使用 CI 产物。
