# Windows 灵动岛（Windows Island）

<p>
  <a href="LICENSE"><img alt="License: MIT" src="https://img.shields.io/badge/License-MIT-3cbf91.svg"></a>
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white">
  <img alt="Windows 10 / 11" src="https://img.shields.io/badge/platform-Windows%2010%20%2F%2011-0078D6?logo=windows&logoColor=white">
  <a href="https://github.com/sjmks-812/windows-island/actions/workflows/build.yml"><img alt="Build" src="https://github.com/sjmks-812/windows-island/actions/workflows/build.yml/badge.svg"></a>
</p>

贴顶的一颗胶囊，悬停展开成一块多页面板 —— 用 **C# / WPF（.NET 10）** 从零实现的 Windows 桌面「灵动岛」。

**一眼看任务进度、系统性能、置物架 / 剪贴板、蓝牙设备电量与微信提醒**；纯本地运行，默认不联网：任务进度只轮询本机 `127.0.0.1:8787` 的桥接，其余数据全部来自本机 Win32 / PDH / DXGI 与 `%LOCALAPPDATA%`。无 Electron、无第三方 NuGet 包，全部界面由 C# 代码构建（没有 XAML）。

> **仓库自带真实 DSH 桥接 [`bridge/bridge.mjs`](bridge/bridge.mjs)**：只读本机 DeepSeek Harness（DSH）的会话日志与花费账本，`Island.exe` 同目录 `bridge\` 随构建产出、离线时自动启动；本机若装有 `dsh-cost-meter`，本轮花费 / Plan 等值也按 DSH 同口径计算（协议见 [`docs/bridge-protocol.md`](docs/bridge-protocol.md)，桥接说明见 [`bridge/README.md`](bridge/README.md)）。如果没装 DSH、或只想看界面，另带零依赖合成演示桥接 [`examples/mock-bridge.mjs`](examples/mock-bridge.mjs)。

## 截图

| 收起态 · 任务胶囊 | 收起态 · 性能胶囊 | 收起态 · 待审批 |
|---|---|---|
| ![收起态：运行中的任务](docs/assets/collapsed-task.png) | ![收起态：性能胶囊](docs/assets/collapsed-perf.png) | ![收起态：待审批](docs/assets/collapsed-approval.png) |

![展开：任务进度页](docs/assets/expanded-progress.png)

![展开：系统性能页](docs/assets/expanded-perf.png)

![展开：置物架页](docs/assets/expanded-shelf.png)

> 截图来自本仓库的**合成演示数据**（`tests/fixtures/`），并使用了更宽的收起胶囊（360 DIP）与深色演示背景；系统性能页的数值是截图机器的本机实时采样。全部为实际运行截图，没有后期合成界面元素。

## 功能

### 收起态：一颗胶囊，两种内容

- 贴顶居中的**胶囊**，不抢焦点、不占任务栏、不进 Alt+Tab；透明区域点击穿透；
- **有任务时 → 任务胶囊**：状态点 + 任务名 + `· 第 N 步 ×N`；待审批琥珀色、待回答蓝色、暂停红色、空闲灰色；多任务带数量；
- **没有任务时 → 性能胶囊**：最左侧是**电池环**（真实电量 + 充电闪电；不充电时按电量四档变色：≥60% 绿 / 40–59% 绿黄 / 20–39% 橙 / <20% 红），后面是 CPU / GPU / 内存三个环形仪表；有任务自动切回任务胶囊；桥接离线时优先显示"桥接未启动"；没有电池的台机自动隐藏电池环；
- **任务完成提示**：有任务从"运行中"消失时，右侧短暂弹出绿色对勾 + 光晕（约 1.7 秒，可关）；
- 左键点一下**钉住**（不再自动收起），再点取消；右键菜单（设置 / 开机自启 / 启动桥接 / 退出）；
- **拖动改位置**：按住胶囊，或按住展开面板顶部 tab 栏空白处拖动；松手落盘，多屏按屏记忆，带顶部居中 / 水平居中磁吸；托盘右键或设置里可「回到顶部居中」。

### 吉祥物「盯盯」

- 胶囊右上角常驻一对**只有眼睛**的小家伙，收起 / 展开都在；性能胶囊时自动为它让位；
- 会跟着光标看、眨眼、发呆打瞌睡，动一下鼠标就醒；
- 7 种状态（Awake / Curious / Waking / Happy / Worried / Dozing / Sleeping）与 12 组表情；**待审批 / 桥接离线**会担心（大小眼 + 感叹号），**任务完成**会随机播一组开心表情；
- 设置 → 行为可整体关掉；运行期只在画面真正变化时重绘，尽量省 CPU；
- 设计与状态/表情体系参考了开源项目 **Daozai**（[xiaotang-daozai](https://github.com/Renly1994/xiaotang-daozai)，MIT），详见[致谢](#致谢与第三方)。

### 展开态：多页面板

悬停后面板拉长并向下展开，内容淡入；光标离开约 0.3–0.4 秒后收回。顶部图标 tab：**任务进度 / 系统性能 / 置物架 / 无线设备 / 消息**。

- **滚轮切页**：在面板上向下滚 = 下一页、向上滚 = 上一页（到头回绕）；列表页优先吃滚轮，列表不溢出才切页。可在设置里关闭。
- **记忆上次停留页**；设置里可另设「默认页」作为无记录时的兜底。

#### 1. 任务进度

列出"运行中 / 待确认"的任务，每行显示：状态点、标题、状态徽标、模型、轮次 / 步数 / 工具次数、本轮花费、当前动作；待审批 / 待回答还显示已等待时长；超过行数上限折成「还有 N 个」。

**本轮花费**的口径：

| 场景 | 显示 | 触发条件 |
|---|---|---|
| 订阅（Plan）用量已按模型价折算 | `本轮 Plan 等值 ¥x.xxxx`（四位小数） | 桥接给出 `turn_plan_priced: true` 且 `turn_plan_cost` 与 `turn_plan_cost_usd` 齐全 |
| 外部通道模型（非 `deepseek*`）且没有可信等值 | `本轮 外部` | `model_provider` 非空且不以 `deepseek` 开头，且未满足上一行 |
| 官方按量 / 老桥接的 `turn_cost` | `本轮 ¥x.xx` | 其余情况；缺失时为 `—` |

「Plan 等值」是订阅用量按模型价格折算出的本轮 API 等值，**不是实际现金扣款**，也不等于 DSH 底部「本会话」的累计口径（岛一行只算当前轮）。

**点一行**：默认把该会话的 `session_id` 复制到剪贴板；在 设置 → 行为 →「进度页 · 点一行跳 DSH 会话」填写 DSH 地址后会"复制会话 ID + 打开 DSH 首页"；填了含 `{base}` / `{session}` 的会话链接模板则直接打开对应会话。当前 DSH Web GUI 不支持按会话 ID 直达，所以两项默认留空、程序不会自己猜路由；1.5 秒内对同一会话连点只开一个窗口。

#### 2. 系统性能

CPU / 显卡 / 内存三张主卡（大数字 + 点阵仪表 + 小折线 + 核心占用 / 专用显存 / 可用内存），磁盘 / 网络速率卡，以及「CPU 最高 / 内存最多」各 4 个进程（真实图标 + 比例条）。数据来自本机 Win32 / PDH / DXGI；**仅当性能页可见或收起态正在显示性能胶囊时采样**，切走即停；GPU 计数器后台预热，首次打开不卡。GPU 计数器在部分驱动/虚拟机下可能不可用，此时显示 0 或空缺。

#### 3. 置物架 / 剪贴板

页内两个分栏：

- **置物架**：从资源管理器把文件 / 文件夹拖到胶囊或面板上，岛自动展开并切页，显示"松手放进置物架"；**只记路径，不复制、不上传文件**；一行 5 个、滚轮翻看；点击打开、右键（打开 / 在文件夹中显示 / 复制完整路径 / 移除）、悬停 ✕、二次确认清空；按住文件还能**拖出去**（同盘移动 / 跨盘复制 / 按 Ctrl 强制复制，移动走后条目自动移除，原路径已不存在也会移除）。
- **剪贴板**：事件驱动地监听系统剪贴板里的**文字**（不轮询）；未固定最多 30 条、固定最多 20 条（固定不占名额、清空保留）；点一下再复制、书签固定、✕ 删除、二次确认清空；只存文字、明文写入本机 `settings.json`；密码管理器等标记为"不进入历史 / 排除格式"的内容自动跳过；可在设置 → 行为关闭记录。

#### 4. 无线设备（只读）

每台已配对蓝牙设备一张卡：电量环 + 设备类型图标 + 百分比 + 设备名；电量按 ≥50 绿 / ≥20 黄 / ≥10 橙 / <10 红，已连接但系统不上报电量时显示「已连接」，未连接显示「未连接」；已连接优先、电量低的靠前，一行最多 4 张；悬停可看名称 / 状态 · 电量来源 / MAC。

数据只用本机 P/Invoke：`bthprops` 枚举已配对设备（不主动扫描广播），SetupAPI 全类枚举读取系统设备属性里的蓝牙电量（与 Windows「设置 → 蓝牙和其他设备」同源）。**只读展示**，不连接/断开/配对；只有无线页可见、或收起态需要显示电量提示时才轮询（4 秒一次，切走即停）。收起态平时不显示设备电量，只在「新设备连上 / 电量跌破 20% / 跌破 10%」时弹出一条提示（同设备同事件 600 秒内去重，断开不提示）。

#### 5. 消息（微信提醒）

- **提示条**：收到微信新消息时，收起胶囊临时变成一条提示（绿色气泡 + 会话名 / 发送人:正文，默认 4.5 秒；可设 3–10 秒），点一下把微信带到前台；整颗胶囊外框同时换成微信绿 `#07C160` 亮边，提示结束立刻恢复；
- **「消息」页**：最多 50 条历史，未读绿点 + `会话 · 发送人` + 正文 + 时间；没有正文的行显示「有新消息」；点一行标已读并打开微信；可全部已读 / 清空；历史**只在内存**，不写入 `settings.json`；
- **未读角标**：消息 tab 右上角绿点，全部已读或逐行点过后消失。

**能读到什么，取决于系统给什么**：Windows 版微信 4.x 是自绘界面，程序**不注入微信、不读/解密聊天库、不 OCR、不截屏、不联网**。默认只通过窗口闪烁 / 弹窗标题拿到"有新消息、什么时候来"；如果手机端通过「手机连接（Phone Link）」把微信通知转发到电脑并进入 Windows 通知中心，程序会**只读**通知中心数据库的副本，解析到会话名 / 发送人 / 正文，用于显示提示内容。设置里可关闭「接收微信消息提醒」或只关「显示消息内容」。

### 设置窗口

右键胶囊 →「设置…」，或托盘右键 →「设置…」：深色主题、左侧五页（外观 / 颜色 / 行为 / 全屏 / 关于），右侧内容滚动，底部「恢复默认 / 关闭」。拖动滑块即时预览并自动保存。

- **外观**：收起宽高、展开宽度、顶部间距、展开圆角、字号缩放、动画速度、任务行数上限、面板不透明度、tab 图标大小；启动展开动画；位置重置；
- **颜色**：背景渐变开关与 7 个调色盘（背景单色 / 背景上端 / 背景下端 / 描边 / 主文字 / 次要文字；另有由主文字自动派生的三级文字色），格式 `#AARRGGBB`，带 HSV + 透明度调色盘；
- **行为**：无任务时显示性能胶囊、任务完成动画、吉祥物、滚轮切 tab、记录剪贴板历史、接收微信提醒、显示消息内容、底部流光、全屏自动隐藏、全屏时弹出提醒、托盘图标、跟随光标所在屏幕，以及默认页、微信提示时长、进度页跳 DSH 的两个文本框；
- **全屏**：自动隐藏总开关 + 「全屏隐藏应用」名单（从运行中的应用里带图标搜索多选；名单内应用**全屏或最大化**时隐藏，名单外仍按通用全屏规则），弹出停留秒数 2–15；
- **关于**：版本、构建时间、设置 / 日志路径、实际桥接地址、导出 / 导入配置（整份 `settings.json`）、打开日志 / 设置目录。

### 全屏隐藏与「细线」

- 检测到全屏应用（游戏 / 全屏视频 / 演示）时，岛不消失，而是收成屏幕顶部一颗 **64×10 DIP 的细线**；退出全屏自动恢复；
- 细线形态仍可悬停展开、往置物架拖文件；
- 细线时遇到后台任务**提问 / 待审批 / 任务完成 / 提示条**，会临时弹出胶囊几秒（停留秒数可设；任务完成只弹完成动画），之后仍在全屏界面就缩回细线；
- 全屏检测 = 系统通知状态 + 前台窗口几何 + 应用名单，1 秒轮询，不挂全局钩子；`QUNS_BUSY` 单独不可信（正常桌面也可能返回 2）。

### 启动 / 重启动画

程序启动时，胶囊从屏幕中间一颗小点向外弹开（宽度带回弹），文字淡入，盯盯睁眼打招呼；整段约 1.4 秒，随「动画速度」缩放，可关。期间悬停 / 钉住 / 全屏等打断都能正确落到目标态。

## 系统要求

- **Windows 10 / 11（64 位）**；WPF 界面与功能仅支持 Windows；
- 从源码构建：**.NET 10 SDK**（含 Windows Desktop 组件；`net10.0-windows`）；
- 运行构建产物：**.NET 10 Desktop Runtime**（或使用 SDK 自带运行时）；
- **Node.js 22.15+**（推荐 24 LTS）：真实 DSH 桥接 `bridge\bridge.mjs` 需要 Node 内置的 zstd（`zlib.zstdCompressSync` / `zstdDecompressSync`），并且自动启动依赖 `node` 在 `PATH` 中。没有 Node 时应用本体仍可运行（任务进度显示「桥接未启动」，其余功能可用）；`examples/mock-bridge.mjs` 与 `tests/checks.mjs` 只需 Node 18+；`.tools/*.mjs` 工具需 Node 20.11+；
- 可选：本机 **DSH（DeepSeek Harness）** 跑过任务并保留会话日志（默认 `%USERPROFILE%\.dsh`，可用 `DSH_HOME` 指定）；可选 `dsh-cost-meter` 插件（只影响本轮花费 / Plan 字段，未安装时其它进度照常）；
- 蓝牙设备页需要系统有蓝牙适配器；没有时页面显示空状态。

## 快速开始

```powershell
# 1) 构建（Release，0 warning / 0 error）
dotnet build Island.csproj -c Release

# 2) 启动
.\bin\Release\net10.0-windows\Island.exe
```

也可以使用仓库里的本地开发辅助脚本（需要 `dotnet` 在 PATH 上）：

```powershell
node .tools\dev.mjs build   # 结束正在运行的 Island.exe 后构建
node .tools\dev.mjs run     # 构建并在后台启动（日志在 bin\Release\net10.0-windows\island.log）
node .tools\dev.mjs stop    # 结束 Island.exe
```

首次启动会生成 `%LOCALAPPDATA%\WindowsIsland\settings.json`。右键胶囊或托盘图标可打开设置、拖动位置、退出。

> **真实进度会自动接上**：构建会把 `bridge\`（`bridge.mjs` 等）复制到 `bin\Release\net10.0-windows\bridge\`。启动 `Island.exe` 后，若默认地址连续离线 2 次且未设置 `ISLAND_BRIDGE_URL`，程序会用 `node` 自动启动程序目录 `bridge\bridge.mjs`（监听 `127.0.0.1:8787`），随后轮询到真实 DSH 进度。也可先手动运行 `node bridge\bridge.mjs` 或双击 `bridge\start-bridge.cmd`。没有 Node / 未找到桥接时，岛显示"桥接未启动"胶囊，系统性能、置物架 / 剪贴板、无线设备、设置等仍可用；排查见 [`bridge/README.md`](bridge/README.md) 或改用下面的合成演示桥接。

## 用演示桥接体验（可选，无需真实 DSH）

演示桥接是一个零依赖 Node 脚本：在本机 `127.0.0.1:8787` 返回 `tests/fixtures/` 里的合成数据，并把时间戳平移到当前时刻（等待时长、最近动作看起来是实时的）。**不含任何真实任务或私人数据。** 它只用于体验界面 / 测试；运行真实 DSH 进度时请用上文的 `bridge\bridge.mjs`，二者都占用 8787，不要同时启动（或按下面换端口 + `ISLAND_BRIDGE_URL`）。

```powershell
# 终端 A：启动演示桥接（默认场景 multi：3 个运行中任务）
node examples\mock-bridge.mjs

# 终端 B：启动岛（默认轮询 http://127.0.0.1:8787/status）
.\bin\Release\net10.0-windows\Island.exe
```

切换演示场景（终端 A 换成对应命令，重启岛或等待下一次轮询即可）：

| 命令 | 看到的界面 |
|---|---|
| `node examples\mock-bridge.mjs`（默认 `--scenario multi`） | 3 个运行中任务：进度页、任务胶囊；含 Plan 等值 / 外部模型 / 官方按量三种花费显示 |
| `node examples\mock-bridge.mjs --scenario idle` | 全部空闲 → 收起态显示性能胶囊 |
| `node examples\mock-bridge.mjs --scenario pending` | 1 个等待审批的任务（琥珀色边框、待审批徽标） |
| `node examples\mock-bridge.mjs --scenario question` | 1 个等待回答的任务（蓝色边框、待回答徽标） |

- 端口被占用（例如已有真实桥接在 8787）：用 `--port 18787` 启动演示桥接，再用环境变量 `ISLAND_BRIDGE_URL=http://127.0.0.1:18787/status` 启动岛；
- `--delay <毫秒>` 可模拟慢响应；`--help` 查看全部参数；`/poke` 返回 `{"ok":true}`（本应用不调用，留给需要"立即刷新"语义的桥接实现）；
- 不想起服务也可以直接把 JSON 文件当快照：`$env:ISLAND_MOCK = 'D:\demo\fixtures\multi.json'`，再启动 `Island.exe`。

## 接入真实 DSH 任务进度（仓库自带桥接）

应用默认轮询 `GET http://127.0.0.1:8787/status`（可用 `ISLAND_BRIDGE_URL` 改为其他本机地址）。**真实 DSH 桥接随仓库交付**：[`bridge/bridge.mjs`](bridge/bridge.mjs)、说明 [`bridge/README.md`](bridge/README.md)、双击启动 [`bridge/start-bridge.cmd`](bridge/start-bridge.cmd)。

- **数据来源（只读）**：默认 `DSH_HOME=%USERPROFILE%\.dsh` 下的 `sessions\**\session*.jsonl.zstd`（多帧 zstd 压缩 JSONL 事件）、`storages\cost-meter\ledger.json`（币种 / 汇率 / 今日总额）、`storages\workspace.json`（工作区标题）；不写 DSH 文件、不联网、只监听 `127.0.0.1:8787`（无认证，勿暴露到不可信网络）。
- **本轮花费**：自动在本机 DSH profiles 中寻找 `dsh-cost-meter\lib`（或用 `ISLAND_COST_METER_LIB` 指定），复用其 `replaySessionRecords` + `costFromSamples` 给出 `turn_cost`、Plan 等值与 `turn_plan_priced`；找不到 / 旧版 / 加载失败时只影响花费字段（`null` / `false`），其余进度照常。`dsh-cost-meter` 不随本仓库分发，见 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)。
- **自动启动**：构建会把 `bridge\` 复制到 `Island.exe` 同目录；默认地址连续离线 2 次且未设 `ISLAND_BRIDGE_URL` 时，程序按以下顺序找脚本并以 `node "<script>"` 后台启动一次；点托盘 / 右键菜单「启动桥接」可手动触发。找不到只记日志、不弹窗。

  1. `ISLAND_BRIDGE_DIR`（含 `bridge.mjs` 的目录，或直接指向 `.mjs`；设置后**只**认该路径，无效不回落）；
  2. `%LOCALAPPDATA%\WindowsIsland\bridge\bridge.mjs`；
  3. 程序所在目录 `bridge\bridge.mjs`（构建产物自带 / 便携部署）；
  4. 从仓库 `bin\Release\net10.0-windows` 运行时，仓库根目录的 `bridge\bridge.mjs`。

- **手动启动**：`node bridge\bridge.mjs` 或双击 `bridge\start-bridge.cmd`；看到 `Windows Island · DSH 工作进度桥接已启动：http://127.0.0.1:8787/status` 即就绪。
- **桥接环境变量**（在启动桥接的终端 / 进程设置；自动启动继承 `Island.exe` 的环境）：`ISLAND_BRIDGE_PORT`（默认 `8787`；改端口时客户端同时设 `ISLAND_BRIDGE_URL`）、`ISLAND_BRIDGE_HOST`（默认 `127.0.0.1`）、`DSH_HOME`、`ISLAND_COST_METER_LIB`、`ISLAND_BRIDGE_DEBUG=1`（只输出状态 / 计数，不含标题）、`ISLAND_BRIDGE_HOSTNAME`（覆盖 `/status.host`）。完整表见 [`docs/configuration.md`](docs/configuration.md)。
- **接入其它兼容桥接**：任何按 [`docs/bridge-protocol.md`](docs/bridge-protocol.md) 周期性返回 JSON 的本地程序都可以经 `ISLAND_BRIDGE_URL` 接上（例如 `examples/mock-bridge.mjs`）；协议最小样例见 [`tests/fixtures/multi.json`](tests/fixtures/multi.json)。

## 配置与数据

| 位置 | 内容 |
|---|---|
| `%LOCALAPPDATA%\WindowsIsland\settings.json` | 外观 / 颜色 / 行为 / 全屏名单 / 位置 / 置物架路径 / 剪贴板历史（明文）/ 上次停留页；UTF-8 JSON，可整体导出 / 导入 |
| `%LOCALAPPDATA%\WindowsIsland\wpn\` | 读取通知中心数据库时的临时只读副本（用于微信通知内容） |
| 程序同目录 `island.log` | 运行日志（追加）；异常也会记录在此 |
| 程序同目录 `debug.log` | 启动早期（日志系统就绪前）的异常兜底 |

- 设置目录不可写时会回退到程序同目录；可用 `ISLAND_SETTINGS_DIR` 指到临时目录做隔离测试；
- 完整参数表、环境变量表见 [`docs/configuration.md`](docs/configuration.md)；
- 界面语言为简体中文；常用色与尺寸均可在设置里调整。

### 常用环境变量

| 变量 | 作用 |
|---|---|
| `ISLAND_BRIDGE_URL` | 覆盖桥接 `/status` 地址（默认 `http://127.0.0.1:8787/status`）；用于换端口的演示 / 其他本机桥接 |
| `ISLAND_BRIDGE_DIR` | 托盘「启动桥接」要启动的目录（含 `bridge.mjs`）或脚本文件 |
| `ISLAND_BRIDGE_PORT` / `ISLAND_BRIDGE_HOST` | 桥接自身监听端口（默认 `8787`）/ 地址（默认 `127.0.0.1`）；改端口时同步设 `ISLAND_BRIDGE_URL` |
| `DSH_HOME` | 桥接读取的 DSH 配置目录（默认 `%USERPROFILE%\.dsh`） |
| `ISLAND_COST_METER_LIB` | 可选：指定 `dsh-cost-meter\lib` 目录（自动发现失败或非默认位置时） |
| `ISLAND_BRIDGE_DEBUG` / `ISLAND_BRIDGE_HOSTNAME` | 可选：桥接调试日志（状态 / 计数，不含标题）/ 覆盖 `/status.host`（默认机器名） |
| `ISLAND_MOCK` | 不请求 HTTP，直接读指定 JSON 文件作为快照（演示 / 截图 / 回归） |
| `ISLAND_SETTINGS_DIR` | 把设置目录指向临时目录（自动化 / 隔离调试，避免污染真实配置） |
| `ISLAND_INSTANCE_SUFFIX` | 让测试实例与正在运行的正式实例共存（单实例互斥名加后缀） |
| `ISLAND_PAGE` / `ISLAND_FORCE_EXPAND` | 启动时直接切到某页 / 强制展开（`progress` / `perf` / `shelf` / `wireless` / `messages`） |

`ISLAND_BRIDGE_PORT` 起的桥接侧变量由桥接进程读取（自动启动时继承 `Island.exe` 的环境，手动启动时在当前终端设置）；更多调试 / 截图用变量（`ISLAND_DEBUG_*`、`ISLAND_TEST_*`）集中列在 [`docs/configuration.md`](docs/configuration.md)，正式使用不需要设置。

## 隐私与安全边界

**这是一个纯本机桌面工具：没有账号、没有遥测、没有自动更新、没有云端，也没有任何统计上报。** 唯一的网络访问是轮询本机桥接地址（默认 `127.0.0.1:8787`）；把 `ISLAND_BRIDGE_URL` 改成远程地址属于用户自选行为。

- **DSH 桥接（`bridge/bridge.mjs`）**：只读本机会话日志、花费账本与工作区映射；不写 DSH 文件、不改 DSH 配置、不注入 DSH 进程、不发起任何出站网络请求；仅在回环地址提供无认证的 `GET /status`（内容含任务标题、工作区路径、当前动作、审批原因 / 提问、花费与 `host`）；不要改到非回环地址或暴露到不可信网络；`ISLAND_BRIDGE_DEBUG=1` 的调试输出只含会话数 / 状态 / 步数 / 工具数，不打印标题；`ISLAND_BRIDGE_HOSTNAME` 可覆盖真实机器名（演示 / 截图的 `/status` 使用合成 `host`）；真实 `/status`、桥接日志与含真实任务的截图请勿公开粘贴；
- **剪贴板历史**：只记录文本，跳过密码管理器等声明"不进入历史 / 排除格式"的内容；明文保存在本机 `settings.json`，可在设置或 `settings.json` 的 `clipboard` 节点关闭 / 清空；请把 `settings.json` 当作敏感文件对待；
- **置物架**：只存绝对路径，不复制文件、不上传；文件移动 / 复制只在你把它拖出时由系统执行；
- **微信**：不注入、不读/解密聊天数据库、不 OCR、不截屏、不联网；只使用窗口闪烁 / 弹窗标题，以及 Windows 通知中心里由「手机连接」等系统功能写入的微信通知（只读副本）；消息历史只在内存，最多 50 条，不落盘；日志（含 `ISLAND_DEBUG_WECHAT` 调试）不写窗口标题 / 会话 / 发送人 / 正文；可关闭内容显示；
- **蓝牙设备**：只读枚举已配对设备及系统电量，不发起扫描广播、不连接 / 断开 / 配对；设备名 / MAC 只在界面内存展示，不写日志、不持久化（提示条日志也不写设备名）；
- **系统性能**：只读本机计数器、磁盘 / 网络速率与进程名 / 图标；只在相关页面可见时采样；
- **全屏检测**：读取前台窗口矩形 / 类名与进程路径（用于通用全屏判断和名单匹配），不记录窗口内容；
- **桥接数据**：任务标题、工作区名、当前动作、待审批 / 提问文本、花费等来自本机 `GET /status`；应用只用于显示、不上传；`island.log` 的「状态 ->」只记状态不记标题，提示条 / 完成动画 / 微信日志均不写标题 / 正文 / 设备名（仍可能含路径、状态、布局诊断）；桥接不写 DSH 文件、不持久化快照，`ISLAND_BRIDGE_DEBUG=1` 只输出计数 / 状态 / 请求 UA；`/status.host` 默认是机器名（界面不显示，可用 `ISLAND_BRIDGE_HOSTNAME` 覆盖）；
- **凭据**：应用不保存任何 API Key / Token / 密码；桥接与模型提供方的凭据由它们自己管理；
- **配置 / 截图**：`settings.json` 与截图可能包含任务名、文件路径、剪贴板文本等；运行日志已脱敏任务标题 / 提示正文 / 微信内容 / 设备名，但仍可能含本机路径、状态与诊断信息（桥接启动 / 调试输出可能含 DSH 目录、机器名、请求 UA）。分享前请自行检查 / 脱敏。

发现安全问题请按 [`SECURITY.md`](SECURITY.md) 私下报告，不要公开贴出敏感内容。

## 架构速览

```
src/Program.cs                  入口：单实例、Per-Monitor V2 DPI、未处理异常日志
src/Host/IslandWindow.cs        外壳：定位 / 悬停 / 钉住 / 拖动 / 全屏细线 / 托盘菜单 / 自启 / 拖放 / 提示队列 / 启动动画
src/Host/IslandAnimator.cs      面板尺寸 / 圆角 / 阴影 / 淡入淡出的唯一动画入口
src/Host/PanelHost.cs           tab 行 + 页面容器 + 切页高度动画 + 滚轮切页
src/Host/{TrayIcon,SettingsWindow,SettingsTheme,ColorPicker,AppPickerWindow}.cs
src/Host/{PetView,PetController,PerfCapsuleView}.cs   盯盯 / 收起态性能胶囊
src/Pages/*.cs                  IPage 实现：ProgressPage / PerfPage / ShelfPage / WirelessPage / MessagesPage（+ 自绘控件）
src/Services/BridgeClient.cs    桥接地址解析（BridgeEndpoint）+ 1 秒轮询 + 展开时立即刷新
src/Services/*.cs               PerfSampler / PerfHub / ShelfStore / ClipboardStore / ClipboardWatcher / FileIcons / FullscreenWatcher / SettingsStore / DshLauncher
src/Services/WeChat/*.cs        微信窗口信号 / 通知中心只读来源 / 内存存储 / 提示调度
src/Services/Wireless/*.cs      蓝牙设备枚举 / 系统电量属性 / 轮询调度 / 通知
src/Common/*.cs                 Theme / IslandConfig / Model / Native / AgentVisual / PetModel / ShelfModel / IslandPosition / IslandNotice 等
bridge/bridge.mjs               真实 DSH 桥接：只读 ~/.dsh 日志/账本 + 可选 dsh-cost-meter → 127.0.0.1:8787/status
examples/mock-bridge.mjs        合成演示桥接（可选；无真实 DSH 时体验界面）
bridge/README.md                真实桥接的数据来源 / 环境变量 / 排障
```

数据流：`bridge/bridge.mjs`（读本机 DSH 日志，或演示桥接 / `ISLAND_MOCK` 文件）→ `BridgeClient` → `StatusSnapshot` → `IslandWindow.Render` → 收起层 / `PanelHost`；系统性能、无线设备、微信、剪贴板、全屏监听各有独立服务，按可见性启停。所有外部调用都是只读 P/Invoke / HTTP GET；写操作仅限本机设置文件、开机自启注册表项与可选的应用内动作（打开文件 / 文件夹 / 微信 / DSH 链接、置物架拖出）。

更详细的模块职责、数据流与不可破坏的工程约束见 [`docs/architecture.md`](docs/architecture.md)；桥接协议见 [`docs/bridge-protocol.md`](docs/bridge-protocol.md)。

## 测试与验证

```powershell
# 1) 数据 / 演示桥接自检 + 真实桥接合成测试（零依赖、不需要构建；约 10 秒）
node tests\checks.mjs        # 34 项：fixtures / 隐私模式 / 演示 mock（Node 18+）
node tests\bridge.mjs        # 72 项：合成 DSH_HOME 多帧 zstd / 审批 / 提问 / 暂停 / 花费分支（Node 22.15+）

# 2) 构建（0 warning / 0 error）
dotnet build Island.csproj -c Release

# 3) 自动化 UI 回归（可选；需要交互式 Windows 桌面）
node .tools\build-tools.mjs   # 编译 .tools\src\{Shot,Mouse}.cs → .tools\bin（一次性）
node .tools\verify.mjs        # 5 个 case：启动 / 几何 / 性能页高度 / 切页时序 / 设置导出导入恢复；证据在 shots\verify\

# 4) 手工验收清单
#    见 tests\SMOKE.md
```

- 演示 / 测试数据全部为**合成数据**：`tests/fixtures/{idle,multi,pending,question}.json`；`tests/checks.mjs` 会校验字段、场景覆盖与隐私模式（禁止真实路径 / 私人标识回归）；
- `tests/bridge.mjs` 在临时目录构造**合成 DSH_HOME**（多帧 zstd 日志、账本、工作区、假 `dsh-cost-meter`）并启动真实 `bridge/bridge.mjs`，不读取真实 `.dsh`、不把真实日志 / 标题放进仓库；
- `.tools/verify.mjs` 使用临时设置目录、不触碰真实 `%LOCALAPPDATA%\WindowsIsland\settings.json`，只断数值 / 时序、不做像素比对；断言与证据格式见 [`docs/testing.md`](docs/testing.md)；
- CI（`.github/workflows/build.yml`）在 `windows-latest` 上用 Node 24 执行 `tests/checks.mjs` 与 `tests/bridge.mjs`，再 Release 构建并上传包含 `bridge\` 的产物。

## 参与贡献

欢迎 Issue / PR：请先读 [`CONTRIBUTING.md`](CONTRIBUTING.md)。特别提醒：提交测试数据、截图或日志前请确认不含真实任务内容、个人路径、设备名 / MAC、剪贴板文本等；本项目测试夹具必须保持合成。安全问题请走私密渠道（[`SECURITY.md`](SECURITY.md)）。

## 致谢与第三方

- **Daozai**（[Renly1994/xiaotang-daozai](https://github.com/Renly1994/xiaotang-daozai)，MIT）：本项目的界面布局思路、配色参考、吉祥物「盯盯」的状态 / 表情体系与若干交互语义（滚轮切页、置物架 / 剪贴板、全屏 / 性能页布局等）致敬并参考了 Daozai；具体实现是独立的 C# / WPF 代码，仓库不包含 Daozai 的源代码或位图资源（吉祥物以矢量绘制）。其 MIT 许可证与版权声明完整收录于 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)。
- **DeepSeek Harness（DSH）**：`bridge/bridge.mjs` 读取本机 DSH 的会话日志与账本格式，并在本机已安装 `dsh-cost-meter` 时动态复用其计价模块（均不随本仓库分发）；DSH 及其插件、DeepSeek 等名称与商标归其权利人所有。本项目是独立开源项目，与 Daozai、DeepSeek 官方均无隶属、赞助、合作或背书关系。
- 感谢所有开源社区的工具与文档；本项目自身采用 **MIT** 许可证。

## 许可证

[MIT](LICENSE) © 2026 sjmks-812。第三方归属与许可文本见 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)。

---

**English summary**

Windows Island is a lightweight Windows desktop "dynamic island" built with C# / WPF on .NET 10: a top-anchored capsule that expands into a multi-page panel for task progress, live system performance, a file shelf & clipboard history, Bluetooth device battery, and WeChat notifications — with a two-eyed mascot, themes, and a multi-monitor / DPI-aware shell. Everything runs locally; there is no telemetry and no cloud. It ships a **real DeepSeek Harness (DSH) bridge** in [`bridge/bridge.mjs`](bridge/bridge.mjs): the build copies it to `bridge\` next to `Island.exe`, the app auto-starts it when offline, and it reads local DSH session logs (`~/.dsh`, or `DSH_HOME`) read-only on `127.0.0.1:8787/status`; when a local `dsh-cost-meter` plugin is installed, per-turn and Plan-equivalent costs use the same calculation. A zero-dependency synthetic demo bridge (`examples/mock-bridge.mjs`) is also included for UI trials without DSH. Node.js 22.15+ (24 LTS recommended) is required for the real bridge. See [`docs/bridge-protocol.md`](docs/bridge-protocol.md) for the protocol and [`docs/architecture.md`](docs/architecture.md) for the architecture. UI and mascot design are inspired by the MIT-licensed [Daozai](https://github.com/Renly1994/xiaotang-daozai) project; see [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md). Licensed under MIT.
