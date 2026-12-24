# 配置、数据文件与环境变量

本文档分三部分：**设置窗口能改什么**、**`settings.json` 结构与默认值**、**全部 `ISLAND_*` 环境变量**。修改配置前建议先退出正在运行的岛（滑块会即时保存，关窗口后再手动改文件更稳）。

## 1. 数据位置

| 内容 | 默认位置 | 说明 |
|---|---|---|
| 设置 / 历史 | `%LOCALAPPDATA%\WindowsIsland\settings.json` | 不存在时首次保存创建；不可写时回退到程序同目录；`ISLAND_SETTINGS_DIR` 可覆盖 |
| 通知库只读副本 | `%LOCALAPPDATA%\WindowsIsland\wpn\` | 仅在尝试读取微信通知内容时使用；不可写时回落系统临时目录 |
| 运行日志 | 程序同目录 `island.log` | 追加写入；设置 → 关于 显示完整路径 |
| 启动早期异常 | 程序同目录 `debug.log` | 日志系统就绪前的兜底；设置 → 关于可打开日志 |
| 通知库来源（只读） | `%LOCALAPPDATA%\Microsoft\Windows\Notifications\wpndatabase.db` | 系统文件；复制只读副本后查询，不直接改 |

> 公开分享 `settings.json`、`island.log`、截图前请检查其中是否含任务名、工作区路径、剪贴板文本、设备名等。

## 2. 设置窗口

右键胶囊 →「设置…」。左侧五页：**外观 / 颜色 / 行为 / 全屏 / 关于**；底部「恢复默认」只重置 `island` 节点（外观、颜色、行为与全屏开关），**不会**重置拖动位置、置物架、剪贴板历史与 `last_page`。滑块即时预览并保存。

### 外观

| 参数 | JSON 键（`island` 内） | 范围（DIP / 倍率） | 默认 |
|---|---|---|---|
| 收起宽度 | `CollapsedWidth` | 150–560 | 224 |
| 收起高度 | `CollapsedHeight` | 26–80 | 32 |
| 展开宽度 | `ExpandedWidth` | 340–800，且 ≥ 收起宽度 + 60 | 424 |
| 顶部间距 | `TopGap` | 0–24 | 7 |
| 展开圆角 | `CornerExpanded` | 10–40 | 26 |
| 字号缩放 | `FontScale` | 0.85–1.35 | 1.0 |
| 动画速度 | `AnimationScale` | 0.5–2.0 | 1.0 |
| 任务行数上限 | `MaxRows` | 1–8 | 5 |
| 面板不透明度 | `PanelOpacity` | 0.5–1.0 | 1.0 |
| tab 图标大小 | `TabIconSize` | 12–20（取整） | 14 |
| 启动展开动画 | `StartupAnimation` | bool | true |
| 底部流光 | `ActivityGlow` | bool | true |
| 默认页 | `DefaultPage` | `progress` / `perf` / `shelf` / `wireless` / `messages` | `progress` |

- 越界值读取时被 `IslandConfig.Normalize()` 夹回范围；`ExpandedWidth < CollapsedWidth + 60` 会被抬到 `+60`；`DefaultPage` 非法回退 `progress`。
- `DefaultPage` 只是 `last_page` 缺失 / 非法时的兜底；「记住上次停留页」仍由 `last_page` 控制。
- 外观页底部「位置 → 重置到顶部居中」= 清 `position` 并重定位。
- 重启生效：顶部间距、尺寸、圆角、字号、行数、`StartupAnimation`、`ActivityGlow` 等；改完设置会按新参数重建并重算窗口。

### 颜色

格式 `#AARRGGBB`（前两位透明度，后六位 RGB）；解析失败 / 长度不对回退默认，不会崩设置窗口。颜色页每项带 HSV + 透明度调色盘与 Hex 输入框。

| 作用 | JSON 键 | 默认 |
|---|---|---|
| 背景（单色，关闭渐变时用） | `BgColor` | `#FF050507` |
| 使用上下渐变 | `BgGradient` | `true` |
| 背景上端 | `BgTop` | `#FF07070A` |
| 背景下端 | `BgBottom` | `#FF000000` |
| 1px 描边 | `Stroke` | `#14FFFFFF` |
| 主文字 | `TextPrimary` | `#FFF6F6F9` |
| 次要文字 | `TextMeta` | `#FFA6A6B0` |

正文 / 弱化文字与若干派生色由主文字 / 次要文字自动派生；状态色（运行绿、审批琥珀、提问蓝、暂停红）与微信提示绿边为固定语义色，不随主题改（「恢复默认」会把颜色一并还原）。

### 行为

| 开关 / 参数 | JSON 键 | 默认 | 作用 |
|---|---|---|---|
| 无任务时显示性能胶囊 | `IdleMinimal` | true | 没有运行中 / 待确认任务时，收起态显示 CPU/GPU/内存与电池；关闭后显示文字胶囊 |
| 任务完成动画 | `CompletionFlash` | true | 任务从运行中消失时右侧短暂显示绿对勾 |
| 显示吉祥物「盯盯」 | `Mascot` | true | 胶囊右上角一对眼睛；关闭后停止吉祥物定时器 |
| 滚轮切换 tab | `WheelTabs` | true | 面板上滚轮翻页；列表优先吃滚轮 |
| 记录剪贴板历史 | `ClipboardHistory` | true | 关闭后不监听系统剪贴板、不再新增历史（已有历史保留） |
| 接收微信消息提醒 | `WeChatNotify` | true | 关闭后不接收提示与消息页更新 |
| 显示消息内容 | `WeChatShowContent` | true | 关闭后只提示「有新消息」，不显示会话名 / 发送人 / 正文 |
| 微信提示停留 | `WeChatNoticeSeconds` | 4.5（3–10） | 收起态提示条显示时长 |
| 进度页 · DSH 地址 | `DshBaseUrl` | `""` | 例如 `http://127.0.0.1:3080`；仅 http/https 绝对地址，非法清空 |
| 进度页 · 会话链接模板 | `DshSessionUrlTemplate` | `""` | 必须含 `{session}`，可用 `{base}`；不能拼成合法绝对 http(s) 地址或含空白则清空 |
| 全屏自动隐藏 | `HideOnFullscreen` | true | 见「全屏」 |
| 全屏时弹出胶囊提醒 | `PeekOnEvents` | true | 细线状态遇事件临时弹出 |
| 弹出停留 | `PeekSeconds` | 5（2–15） | 弹出后仍在全屏界面则缩回细线 |
| 显示托盘图标 | `TrayIcon` | true | 关闭后只能重启程序恢复（托盘入口） |
| 跟随光标所在屏幕 | `FollowCursorScreen` | false | 关闭时固定在主屏 / 上次位置的显示器 |

**点一行跳 DSH 的降级**：两个文本框留空 → 只复制 `session_id`；只填 DSH 地址 → 复制 `session_id` 并打开首页；地址 + 模板 → 打开 `{base}` 拼 `{session}`（`session_id` 经 URL 转义）。同一会话 1.5 秒内连点只开一个窗口；模板不会由程序猜测，需你按实际支持的 URL 填写。

### 全屏

- `HideOnFullscreen`（通用规则）：任何应用进入全屏（系统通知状态 / 前景窗口铺满且非最大化 / 非 shell 等规则）→ 收成细线；
- `FullscreenApps`：`[exe 完整路径, 显示名]` 数组（最多 30 项，按路径忽略大小写去重）；名单内应用**全屏或最大化**时隐藏为细线，名单外仍按通用规则；
- 设置页可「添加应用…」从运行中窗口多选、移除、清空；
- 相关：`PeekOnEvents`、`PeekSeconds`（见上）。

### 关于

只读信息：版本、构建时间、`settings.json` / 日志路径、**实际**桥接地址（`ISLAND_BRIDGE_URL` 生效后的值）。按钮：导出配置 / 导入配置（整份 JSON，导入前二次确认）、打开日志、打开设置目录。关于页「导出」适合备份 / 换机；导出文件包含剪贴板历史与置物架路径，请妥善保管。

## 3. `settings.json` 结构

UTF-8 JSON；顶层字段：

```json
{
  "schema": 5,
  "last_page": "progress",
  "island": {
    "CollapsedWidth": 360,
    "CollapsedHeight": 32,
    "ExpandedWidth": 424,
    "TopGap": 7,
    "CornerExpanded": 26,
    "FontScale": 1.0,
    "AnimationScale": 1.0,
    "MaxRows": 5,
    "PanelOpacity": 1.0,
    "TabIconSize": 14,
    "ActivityGlow": true,
    "DefaultPage": "progress",
    "BgColor": "#FF050507",
    "BgGradient": true,
    "BgTop": "#FF07070A",
    "BgBottom": "#FF000000",
    "Stroke": "#14FFFFFF",
    "TextPrimary": "#FFF6F6F9",
    "TextMeta": "#FFA6A6B0",
    "IdleMinimal": true,
    "CompletionFlash": true,
    "StartupAnimation": true,
    "Mascot": true,
    "ClipboardHistory": true,
    "WeChatNotify": true,
    "WeChatShowContent": true,
    "WeChatNoticeSeconds": 4.5,
    "DshBaseUrl": "",
    "DshSessionUrlTemplate": "",
    "WheelTabs": true,
    "HideOnFullscreen": true,
    "PeekOnEvents": true,
    "PeekSeconds": 5,
    "TrayIcon": true,
    "FollowCursorScreen": false,
    "FullscreenApps": []
  },
  "position": { "monitor": "", "offset_x": 0, "offset_y": 0 },
  "shelf_tab": 0,
  "shelf": { "items": ["D:\\demo\\release-notes.md"] },
  "clipboard": {
    "items": [
      { "text": "npm run build && npm test", "at": "12:24", "pinned": false }
    ]
  }
}
```

| 顶层键 | 说明 |
|---|---|
| `schema` | 配置版本，当前 `5`；低于 5 或命中旧默认色时触发一次颜色迁移（重置 5 个基础色为当前默认） |
| `last_page` | 上次停留页 id；缺失 / 非法时回落 `DefaultPage` → `progress` |
| `island` | 可调参数（键为 **PascalCase**，见上表）；读取时 `Normalize()`；缺失字段用默认值 |
| `position` | `monitor`：`MONITORINFOEX.szDevice`（如 `\\.\DISPLAY1`），空 = 主屏 / 跟随光标；`offset_x` 相对该屏水平中心的 DIP 偏移（正 = 右）；`offset_y` 相对默认贴顶位置的 DIP 偏移（正 = 下）；`NaN` / 无穷 / 绝对值 > 20000 归零 |
| `shelf_tab` | 置物架页最后停留分栏：`0` 置物架 / `1` 剪贴板，非法回 0 |
| `shelf.items` | 置物架文件 / 文件夹的**绝对路径**字符串数组；最多 40 条；不复制 / 移动文件；路径失效时界面显示「已丢失」 |
| `clipboard.items` | 剪贴板文本历史 `{text, at, pinned}`：未固定 ≤30、固定 ≤20，单条 ≤4000 字，`at` 为本地 `HH:MM`；**明文保存**；清空二次确认、固定项在清空最近记录时保留 |

- 手改文件后重启生效；非法 JSON 时 `SettingsStore.Load` 记录日志并回退默认（原文件可能被下一次保存覆盖，建议先备份）。
- 「恢复默认」只写回 `island` 节点；`position`、`shelf`、`clipboard`、`last_page`、`shelf_tab` 保留。
- 导入配置会覆盖以上整份内容并重建界面。

## 4. 环境变量（全量）

所有变量均为**进程级**（PowerShell 示例：`$env:NAME='value'; .\bin\...\Island.exe`；清除：`Remove-Item Env:NAME`）。日常使用一般只需 `ISLAND_BRIDGE_URL` / `ISLAND_BRIDGE_DIR`（客户端侧）与 `DSH_HOME`、`ISLAND_BRIDGE_PORT` / `ISLAND_COST_METER_LIB`（桥接侧）；其余为调试 / 截图 / 自动化用途，正式运行不要设。

### 4.1 常用 / 集成

| 变量 | 取值 | 说明 |
|---|---|---|
| `ISLAND_BRIDGE_URL` | http(s) 绝对地址 | 覆盖桥接 `/status` 地址；默认 `http://127.0.0.1:8787/status`。非法值回退默认；设置后会禁用「离线自动启动桥接」，手动菜单「启动桥接」仍按 `ISLAND_BRIDGE_DIR` 等规则查找 |
| `ISLAND_BRIDGE_DIR` | 目录或 `.mjs` 文件路径 | 「启动桥接」/ 离线自动启动时使用的桥接；目录则找其中 `bridge.mjs`；设置后只认该路径，无效即放弃 |
| `ISLAND_BRIDGE_PORT` | 端口整数，默认 `8787` | **桥接进程**监听端口；只设它不会改客户端地址，须同时设 `ISLAND_BRIDGE_URL=http://127.0.0.1:<端口>/status` |
| `ISLAND_BRIDGE_HOST` | 地址，默认 `127.0.0.1` | **桥接进程**监听地址；只建议回环（改非回环会把任务标题等暴露到网络） |
| `DSH_HOME` | 目录，默认 `%USERPROFILE%\.dsh` | **桥接**读取的 DSH 配置目录（`sessions` / `storages` / `profiles`）；DSH 目录非默认位置时设置 |
| `ISLAND_COST_METER_LIB` | 目录 | **桥接**可选的 `dsh-cost-meter\lib` 路径（自动发现失败或非标准安装时）；仅影响本轮花费 / Plan 字段 |
| `ISLAND_BRIDGE_DEBUG` | `0` / `1` | **桥接**调试：每次刷新 / 请求输出会话数、焦点状态、步数、工具数与请求 UA，不含任务标题 |
| `ISLAND_BRIDGE_HOSTNAME` | 字符串 | **桥接**覆盖 `/status.host`（默认 `os.hostname()`；演示 / 测试可设 `demo-pc`） |
| `ISLAND_MOCK` | JSON 文件路径 | 不请求 HTTP，直接读取该文件作为快照（每次轮询重读，可用于实时造状态）；相对路径按程序工作目录解析，建议绝对路径 |
| `ISLAND_SETTINGS_DIR` | 目录路径 | 把设置目录指到临时 / 独立目录（自动化隔离）；不可用时回落正常逻辑 |

> `ISLAND_BRIDGE_PORT` 起的六个桥接侧变量由 `bridge/bridge.mjs` 进程读取：手动启动时在当前终端设置；应用自动启动桥接时继承 `Island.exe` 的环境。真实桥接需要 Node.js 22.15+（内置 zstd；推荐 24 LTS），构建时会随 `bridge\` 复制到程序目录；详细说明见 [`bridge/README.md`](../bridge/README.md) 与 [`docs/bridge-protocol.md`](bridge-protocol.md)。

### 4.2 启动 / 截图 / 调试

| 变量 | 取值 | 说明 |
|---|---|---|
| `ISLAND_INSTANCE_SUFFIX` | 任意短字符串 | 单实例互斥名加后缀，让测试实例与正在运行的正式实例共存；正式运行不要设 |
| `ISLAND_PAGE` | `progress` / `perf` / `shelf` / `wireless` / `messages` | 启动后切到指定页 |
| `ISLAND_FORCE_EXPAND` | `1` | 启动后自动展开并钉住 |
| `ISLAND_NO_TRAY` | `1` | 不创建托盘图标 |
| `ISLAND_NO_HOVER` | `1` | 关闭悬停自动展开 / 收起（截图保持收起态） |
| `ISLAND_NO_FULLSCREEN` | `1` | 忽略全屏检测（前台全屏 / 最大化时仍显示正常胶囊） |
| `ISLAND_NO_STARTUP_ANIM` | `1` | 跳过启动展开动画 |
| `ISLAND_NO_PET` | `1` | 启动即关闭吉祥物（量 CPU 基线用） |
| `ISLAND_ANIM_SCALE` | 浮点，如 `8` | 所有动画放慢 N 倍（逐帧截图用；不影响正式设置） |
| `ISLAND_POS` | `x,y`（DIP，可负） | 临时位置偏移：相对默认顶部居中，`x` 右为正、`y` 下为正；只改内存不落盘 |
| `ISLAND_TOP` | 浮点（DIP） | 临时把窗口向下挪；只改内存不落盘（`ISLAND_POS` 的旧替代） |
| `ISLAND_SHELF_DRAG` | `1` | 启动约 0.9 秒后强制显示置物架「拖放悬停」遮罩 |
| `ISLAND_OPEN_SETTINGS` | `1` | 启动后打开设置窗口 |
| `ISLAND_SETTINGS_PAGE` | `0`–`4` | 配合打开设置：0 外观 / 1 颜色 / 2 行为 / 3 全屏 / 4 关于 |
| `ISLAND_SETTINGS_EXPORT` | 文件路径 | 配合打开设置：加载后无对话框导出整份配置到该文件 |
| `ISLAND_SETTINGS_IMPORT` | 文件路径 | 配合打开设置：无对话框导入该配置并重建界面 |
| `ISLAND_SETTINGS_RESET` | `1` | 配合打开设置：无对话框恢复默认（只重置 `island`，不动 `position`） |

### 4.3 吉祥物 / 各数据源调试

| 变量 | 取值 | 说明 |
|---|---|---|
| `ISLAND_PET_STATE` | `awake` / `curious` / `waking` / `happy` / `worried` / `dozing` / `sleeping` | 固定盯盯状态（截图） |
| `ISLAND_PET_EXPRESSION` | `wink` / `smug` / `blush` / `delighted` / `side-glance` / `praised` / `heart` / `giggle` / `shy-peek` / `scan` / `peek` / `search` | 固定表情（截图） |
| `ISLAND_PET_PHASE` | 浮点 | 固定表情进度（`ISLAND_PET_EXPRESSION` 时配合） |
| `ISLAND_TEST_PET` | `1` | 每 1.2 秒触发一次"任务完成"开心反馈（看表情轮播） |
| `ISLAND_DEBUG_PET` | `1` | 吉祥物状态机日志 |
| `ISLAND_DEBUG_BATTERY` | `0`–`100`、`<n>c`、`none` | 强制电量 / 充电 / 无电池，如 `85`、`85c`、`none`（性能胶囊截图） |
| `ISLAND_DEBUG_WIRELESS` | `fake` / `empty` / `noradio` | 强制无线页：假设备快照 / 空列表 / 无蓝牙适配器 |
| `ISLAND_WIRELESS_INTERVAL_MS` | 整数毫秒 | 覆盖无线轮询间隔（压测 / 量 CPU） |
| `ISLAND_DEBUG_WECHAT` | `1`、`toast` | 微信调试日志；`toast` 额外把通知库读取过程打到日志 |
| `ISLAND_DEBUG_LAYOUT` | `1` | 输出定位 / 切页 / 高度请求等布局日志 |
| `ISLAND_DEBUG_DRAG` | `1` | 输出拖动判定日志 |
| `ISLAND_DEBUG_PERF` | `1` | 性能采样值 / 分段耗时日志 |
| `ISLAND_PERF` | `1` | 帧率 / 切页耗时探针（`PERF[...]` 日志） |
| `ISLAND_TRAY_DIAG` | `1` | 托盘图标添加 / 诊断日志 |

### 4.4 自动化测试钩子（`ISLAND_TEST_*`，正式运行不要设）

| 变量 | 说明 |
|---|---|
| `ISLAND_TEST_COLLAPSE` | 启动约 2 秒后展开，再约 1.5 秒后收起（抓时序） |
| `ISLAND_TEST_COMPLETE` | 启动约 2.5 秒后模拟一次任务完成（对勾动画） |
| `ISLAND_TEST_FULLSCREEN` | 2.5 秒后模拟进入全屏，约 3 秒后退出；`ISLAND_TEST_FULLSCREEN_HOLD=<ms>` 改停留 |
| `ISLAND_TEST_PEEK` | `1`：每 20 秒模拟事件弹出（仅细线时生效）；`2`：只弹完成动画 |
| `ISLAND_TEST_RESET_POS` | `1` 或毫秒数：启动后延迟执行「回到顶部居中」 |
| `ISLAND_TEST_ROW_CLICK` | `<延迟ms>[x<次数>]`，如 `4000x3`：启动后模拟点击进度页第一行（验证复制 / 打开 / 连点保护） |
| `ISLAND_TEST_STARTUP` | 每 6 秒重播启动动画 |
| `ISLAND_TEST_TABS` | 每 2.2 秒在「系统性能 ↔ 置物架」来回切页（`verify.mjs` 的页高 / 时序 case 用） |
| `ISLAND_TEST_WECHAT` | `card` / `content` / `multi` / `seed` / `activate`：2.2 秒后灌入假微信消息 / 多账号 / 初始历史 / 触发打开窗口；`ISLAND_TEST_WECHAT_AT=<ms>` 可改触发时机 |
| `ISLAND_TEST_WIRELESS_NOTICE` | `connected` / `low` / `critical` / `flow`：模拟无线事件提示（`flow` 连喂假快照给真实 Notifier） |

> 这些钩子只用于复现 / 截图 / `.tools/verify.mjs` 自动化；行为以源码与 `docs/testing.md` 为准。它们不会在未设置时生效，也不改变正常数据路径。

## 5. 调参时的两处同步

`IslandConfig.Normalize()` 的 clamp 与 `SettingsWindow` 的滑块 `min/max` 是两份范围；**改上限 / 下限必须两处一起改**，否则会出现「滑块拖到 560 但启动被夹回旧值」。颜色项走 `Normalize()` 的 `NormalizeHex`；全屏名单上限 `MaxFullscreenApps = 30`；动画速度、提示时长同理。新增 / 调整后运行 `tests/checks.mjs` 与 `node .tools/verify.mjs`（涉及几何时同步 verify 的常量与期望）。
