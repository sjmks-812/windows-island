# 架构与工程约定

> 面向贡献者与想读懂代码的人。功能全貌见 [README](../README.md)；这里讲模块如何配合、数据怎么流、哪些约束不能破坏。细节以源码为准。

## 1. 总览

Windows Island 是一个**单进程、单顶层窗口**的 C# / WPF 桌面应用（.NET 10，`net10.0-windows`）：

- **一个置顶、不抢焦点、透明背景的分层窗口**，承载收起态胶囊、细线、展开面板、提示条与吉祥物「盯盯」；
- **全部界面用 C# 代码构建**（没有 `App.xaml`，没有 XAML 文件；`Island.csproj` 关闭了默认 `ApplicationDefinition`，只编译 `src/**/*.cs`）；
- **数据全部来自本机**：任务进度经 `GET /status` 来自本机桥接（默认 `http://127.0.0.1:8787/status`）；真实 DSH 桥接 [`bridge/bridge.mjs`](../bridge/bridge.mjs) 随仓库交付，只读 `DSH_HOME`（默认 `%USERPROFILE%\.dsh`）的会话日志 / 花费账本 / 工作区映射，并可选复用本机 `dsh-cost-meter` 计价；性能走 Win32 / PDH / DXGI；蓝牙设备与电量走 `bthprops` + SetupAPI 设备属性；微信提醒走窗口信号 + 通知中心只读副本；剪贴板 / 全屏 / 托盘 / 自启走系统 API；
- **不引入 NuGet 包、不使用 WinForms、不联网（除轮询本机桥接地址）**；没有后台服务 / 驱动 / 注入（按需以 `node` 启动一个独立的只读桥接进程，由用户或应用自动拉起）；
- 窗口大小按设置算一次（展开宽度 + 阴影留白；高度取「行数上限 × 行高」与性能页固定内容高的较大值），**不做逐帧/逐页 resize**；内容切换通过几何动画 + 不透明度 + 裁剪外位移完成。

## 2. 启动与单实例

1. `src/Program.cs`：解析命令行之前的进程级初始化 —— 单实例互斥体（`ISLAND_INSTANCE_SUFFIX` 可给测试实例加后缀，与正式实例共存）、Per-Monitor V2 DPI、全局异常日志、创建并显示 `IslandWindow`；
2. `IslandWindow` 构造：建立图层（阴影位图、胶囊、收起层、面板宿主、吉祥物、提示队列、托盘、监听器），构造期把胶囊缩成小点为启动动画做准备；
3. `Loaded`：`MakeNonActivatingTopmost` → 应用调试定位 → `RepositionToTargetScreen("启动")` → shell hook / 剪贴板监听 / 微信监听 → 启动动画 → 恢复上次页面 → 读取调试环境变量（页 / 吉祥物 / 自动操作）→ 启动 `BridgeClient` 轮询；
4. 启动动画结束后预热其余页面与阴影（空闲时执行，悬停/动画期间自动推迟）。

## 3. 目录与职责

```
src/Program.cs                  入口：单实例、DPI、异常兜底日志
src/Host/
  IslandWindow.cs               外壳：定位 / 悬停 / 钉住 / 拖动 / 全屏细线 / 托盘菜单 / 自启 / 拖放 / 提示队列 / 启动动画 / 完成动画
  IslandAnimator.cs             面板尺寸 / 圆角 / 阴影 / 淡入淡出的唯一动画入口
  PanelHost.cs                  顶部图标 tab 行 + 页面容器 + 切页高度动画 + 滚轮切页
  IslandContext.cs              页面可见的上下文（快照 / 设置 / DPI / 跳转回调）
  TrayIcon.cs                   托盘图标（Shell_NotifyIcon + 原生弹出菜单）
  SettingsWindow.cs             五页设置窗口：外观 / 颜色 / 行为 / 全屏 / 关于
  SettingsTheme.cs              设置窗口专用深色画刷与隐式控件样式
  ColorPicker.cs                HSV + 透明度 + Hex 调色盘
  AppPickerWindow.cs            全屏隐藏名单的「添加应用」选择窗
  PerfCapsuleView.cs            收起态性能胶囊（电池环 + CPU/GPU/内存环形仪表）
  PetView.cs / PetController.cs 吉祥物「盯盯」矢量视图 + 状态机 / 表情调度
src/Pages/
  IPage.cs                      页面接口（Id / Title / Build / Update / IsVisible / DesiredHeight）
  ProgressPage.cs / AgentRowView.cs   任务进度页及单行
  PerfPage.cs / PerfWidgets.cs  系统性能页与自绘仪表（折线 / 点阵 / 环 / 进程条）
  ShelfPage.cs                  置物架页（文件 + 剪贴板 + 拖放遮罩动效）
  WirelessPage.cs / WirelessWidgets.cs  无线设备页与设备卡 / 电量环
  MessagesPage.cs               微信消息历史页
src/Services/
  BridgeClient.cs               BridgeEndpoint（地址解析）+ 1 秒轮询 + 展开时立即刷新 + 离线降级
  PerfSampler.cs / PerfHub.cs   性能采样与调度（页面 / 性能胶囊共用一套采样器）
  FullscreenWatcher.cs          全屏检测（系统通知状态 + 前台窗口几何 + 应用名单，1 秒轮询）
  SettingsStore.cs              settings.json 读写、迁移与默认值
  ShelfStore.cs                 置物架（只存路径、上限 40、拖拽状态）
  ClipboardStore.cs / ClipboardWatcher.cs  剪贴板历史与事件监听 / 敏感格式过滤
  FileIcons.cs                  文件图标与大小文案（SHGetFileInfo，按路径缓存）
  DshLauncher.cs                进度行点击：复制会话 ID / 打开 DSH 首页 / 自定义模板 / 连点保护
  WeChat/                       WeChatWatcher（窗口信号）、WeChatNative、WeChatToastSource（通知中心只读来源）、WeChatStore（内存历史）、WeChatModels
  Wireless/                     WirelessNative（蓝牙枚举 + 设备电量）、WirelessBatterySource、WirelessHub（轮询调度）、WirelessNotifier（事件提示）、WirelessModels
src/Common/
  IslandConfig.cs               可调参数 + 壳开关 + 颜色 + 全屏名单 + 校验/归一化
  Theme.cs                      从设置派生画笔 / 字号 / 动画时长；调色板重建
  Model.cs                      /status 协议模型 + 收起态文案 / 金额 / 时长格式
  AgentVisual.cs                状态色、焦点选择、排序、花费 / 状态文案
  PetModel.cs / PowerStatus.cs / ShelfModel.cs / IslandPosition.cs / IslandNotice.cs
  Native.cs                     全部 Win32 P/Invoke（窗口、托盘、菜单、显示器、前台进程、资源释放等）
  UiKit.cs / ShadowFactory.cs / Log.cs / PerfProbe.cs / WeChatVisual.cs
bridge/
  bridge.mjs                    真实 DSH 桥接（独立 Node 22.15+ 进程；只读 DSH 日志/账本 → 127.0.0.1:8787/status）
  README.md                     数据来源 / 可选 dsh-cost-meter / 环境变量 / 排障
  start-bridge.cmd              Windows 双击启动（默认 8787；ASCII-only 批处理）
examples/
  mock-bridge.mjs               合成演示桥接（零依赖；只读 tests/fixtures；不读真实数据）
tests/
  bridge.mjs                    真实桥接的合成 DSH_HOME 自动化测试（多帧 zstd / 增量 / 花费分支）
```

工具与测试：`bridge/`（真实桥接，`Island.csproj` 构建时复制到输出 `bridge\`）；`examples/mock-bridge.mjs`（合成演示桥接）；`tests/fixtures/`、`tests/checks.mjs`、`tests/bridge.mjs`、`tests/SMOKE.md`；`.tools/verify.mjs`（5 个自动化回归 case）、`.tools/build-tools.mjs`（编译 Shot/Mouse 辅助工具）、`.tools/dev.mjs`、`.tools/launch.mjs`、`.tools/make-icon.ps1`。

## 4. 数据流

```
bridge/bridge.mjs（只读 DSH_HOME 日志/账本/workspace + 可选本机 dsh-cost-meter）
  或 examples/mock-bridge.mjs（合成演示） / ISLAND_MOCK 文件 / 其它兼容桥接
        │  GET http://127.0.0.1:8787/status（1s 轮询；离线 2s 重试；Poke 立即拉一次）
        ▼
 StatusSnapshot ──► IslandWindow.Render
        │              ├─ 收起层：任务胶囊文案 / 状态色 / 完成动画
        │              ├─ 性能胶囊切换：ApplyMinimal()
        │              ├─ PetController.Apply()：盯盯状态（担心 / 开心 / 离线）
        │              └─ PanelHost.Update() ──► 当前页（ProgressPage / PerfPage / …）
        │
PerfHub ──► PerfSampler（后台线程采样 + 历史）──► PerfPage（仅可见时）/ PerfCapsuleView（仅收起态显示性能胶囊时）
WirelessHub ──► WirelessNative / WirelessBatterySource（4s）──► WirelessPage；WirelessNotifier ──► 提示队列
ClipboardWatcher（WM_CLIPBOARDUPDATE）──► ClipboardStore ──► ShelfPage；写回 settings.json
ShelfStore（拖入 / 拖出 / 打开 / 移除）──► ShelfPage；写回 settings.json
WeChatWatcher / WeChatToastSource ──► WeChatStore ──► MessagesPage + 未读角标；新消息事件 ──► 提示队列
FullscreenWatcher（1s）──► IslandWindow：细线 / 恢复 / 事件弹出
```

`IslandWindow.Render` 是每秒快照的唯一入口；页面只消费已解析好的 `StatusSnapshot` 或自己的服务，不直接发 HTTP。`IslandContext` 把设置、DPI、跳转动作传给页面。

## 5. 外壳与几何

- **窗口尺寸**：宽 = `ExpandedWidth + 2×24 DIP`（24 为阴影留白）；高 = `ceil(面板 chrome + max(行数×74, 性能页内容高) + 阴影留白×2 + 8)`。仅在设置 / DPI 变化时按新参数重算；**不要在切页、展开、收起时改窗口尺寸**。
- **定位**：`RepositionToTargetScreen()` 用目标显示器物理像素 + 该屏 DPI 计算（`MonitorFromWindow` / `GetDpiForMonitor` + `SetWindowPos`），不要用 WPF `Window.Left/Top` 算居中。
- **位置模型**：`settings.json.position` 存相对偏移（`offset_x` 相对屏水平中心、`offset_y` 相对默认贴顶、按显示器 `monitor` 分记）；默认 `0,0` = 顶部居中。「恢复默认」只清 `island`，不重置位置；「回到顶部居中」清位置并重定位。
- **拖动**：按下胶囊或 tab 行空白 → `_dragging` 为真 → 移动只走 `Native.MoveWindowPx`（不调用 `DragMove()`、不赋 `Window.Left/Top`、拖动中禁止 `RepositionToTargetScreen`）；松手才把位置落盘；靠近屏幕水平中心（≤10px）/ 默认贴顶（≤6px）有磁吸；提示条与页面内容/按钮上按下不触发拖动。
- **全屏细线**：`HideOnFullscreen` 开启时检测全屏；不 `Hide()` 窗口，而是切换为 `64×10 DIP` 细线（`ApplyThinVisuals()` 等），保持可展开 / 可拖入文件；另有 `PeekOnEvents` 在事件发生时临时弹出胶囊，`PeekSeconds` 到点或提示结束缩回。
- **显隐**：托盘「隐藏 / 显示灵动岛」走窗口 `Hide()/Show()`（不销毁、不改尺寸）；全屏与事件弹出不改变用户手动隐藏状态。

## 6. 动画与渲染约定（踩过坑，请遵守）

- 面板的宽度 / 高度 / 圆角 / 阴影变化**只能由 `IslandAnimator.SetState` 驱动**；它会作废上一段动画并做 generation 校验。任何时候不要逐帧改 `Window.Width/Height/Left`。
- **动画期间阴影隐藏**（`_shadow.Opacity = 0`，结束再淡回）：不要把上一态的阴影位图拉伸到新尺寸，否则会看到黑边。
- **圆角按动画当帧的插值高度算**，不要用 `ActualHeight`（布局会晚一帧，出现方角）。
- 展开 / 收起内容用 `Opacity` + `ScaleTransform.ScaleY`，**不要裁剪**（`ClipToBounds` 在尺寸动画期间会留下缩小版残影）。
- 阴影快照按**目标宽高**生成；特效（呼吸光晕、拖放遮罩）用定时器手写相位，且只在可见时运行；不要用无限 WPF 动画拖高透明窗口的合成开销。
- 渲染只做差值赋值（`UiKit.SetText / SetFill / SetBorder / SetVisible`），值没变不碰依赖属性；吉祥物 `PetView` 只在帧真的变化时 `InvalidateVisual`。
- `Theme` 派生颜色/字号/动画时长（`Theme.Anim(ms)` 应用「动画速度」）；颜色统一经 `IslandConfig.NormalizeHex / ParseHex / ToHex`，非法值回退默认；新增颜色项要跑通 `Config → RebuildPalette → ApplyPaletteToShell` 全链路。
- 字号、行高、圆角、窗口高度之间有固定公式（`Theme` 与 `.tools/verify.mjs` 中的常量互为校验）；改这些常量时同步更新 verify 的期望值。

## 7. 收起态与状态提示

- 收起态同一时刻只有一种内容：**任务胶囊**（有运行中/待确认任务，或桥接离线）或**性能胶囊**（`IdleMinimal` 且无任务）。切换走 `ApplyMinimal()`，两者尺寸相同，不动几何。
- **状态色**唯一决策在 `AgentVisual` / `Theme`：运行绿、待审批琥珀、待回答蓝、暂停红、空闲灰；**全屏细线不跟随状态变色**（保持固定描边）；微信提示期间外框换微信绿 `#07C160`，由 `IslandWindow.CollapsedBorder()` 唯一决策，提示结束立即恢复。
- **完成动画**：每秒快照对比活跃任务集合；有任务消失时冻结左侧文案、右侧短暂换成绿对勾（约 1.7 秒）再恢复；`CompletionFlash` 可关。
- **提示队列**（微信 / 无线事件）：收进 `IslandNotice` 队列；细线状态遇到提示会先弹成常规胶囊，提示结束立刻缩回细线；提示期间收起层由提示条独占，结束按当前快照恢复；已被提示顶掉的任务 / 性能切换要按最新状态重新计算。
- **无线设备**只读；收起态平时不显示设备电量，只在新连接 / 低电事件时提示；同设备同事件 600 秒去重，断开不提示。
- **吉祥物**：`PetController` 是唯一状态机（Awake / Curious / Waking / Happy / Worried / Dozing / Sleeping + 12 组表情）；Worried = 桥接离线或待审批 / 待回答；Happy = 任务完成；位置在胶囊右上角（`_petSpace`），各收起态布局与 perf capsule 都要为它让位。只在需要时启动定时器，隐藏 / 关闭 / 切性能胶囊时不空转。

## 8. 轮询、调度与资源

- **桥接（客户端）**：1 秒轮询；失败后离线快照 + 2 秒重试；展开时 `Poke()` 立即取一次（同刻只允许一个在飞）；`ISLAND_BRIDGE_URL` 可覆盖地址；自定义地址时不自动拉起本地桥接；默认地址下连续离线 2 次会尝试 `StartBridge()` 一次。`ResolveBridgeScript()` 顺序：`ISLAND_BRIDGE_DIR`（目录或脚本；设了无效不回落）→ `%LOCALAPPDATA%\WindowsIsland\bridge\bridge.mjs` → 程序目录 `bridge\bridge.mjs`（构建产物 / 便携）→ 仓库根 `bridge\bridge.mjs`（从 `bin\Release\net10.0-windows` 运行时）；用 `node "<script>"`、`CreateNoWindow` 启动，找不到只写日志。
- **内置真实 DSH 桥接（`bridge/bridge.mjs`）**：独立 Node 22.15+ 进程（zlib zstd）；只读 `DSH_HOME/sessions/<ws>/session-*/*.jsonl.zstd`（多帧 zstd，按帧切分并缓存 offset/size/mtime 做增量）、`storages/cost-meter/ledger.json`、`storages/workspace.json`；动态加载本机 `dsh-cost-meter` 的 `replaySessionRecords` + `costFromSamples`（缺失 / 旧版 / 抛错仅影响花费字段）；每 2 秒 `refreshSnapshot()`，`GET/HEAD /status` 直接返回缓存；只监听 `ISLAND_BRIDGE_HOST:ISLAND_BRIDGE_PORT`（默认 `127.0.0.1:8787`）；`ISLAND_BRIDGE_DEBUG=1` 摘要只含状态 / 步数 / 工具数，不打印标题。协议细节见 [docs/bridge-protocol.md](bridge-protocol.md)，桥接说明见 [bridge/README.md](../bridge/README.md)。
- **性能**：`PerfHub` 统一调度 —— 性能页可见时全量采样（1 秒；进程排行 2 秒），收起态显示性能胶囊时轻量采样；都不可见即停。GPU 计数器在后台预热（首次 1–3 秒），避免展开瞬间卡顿。PDH 多实例名必须在 `FreeHGlobal` 前复制为字符串，否则可能访问违例。
- **无线设备**：仅无线页可见、或收起态显示性能胶囊 / 细线时按 4 秒轮询；电量扫描最小间隔 10 秒；都不可见即 `Stop()`。
- **剪贴板**：事件驱动（`AddClipboardFormatListener` + `WM_CLIPBOARDUPDATE`），不轮询；同条只留一条、未固定 ≤30、固定 ≤20、单条 ≤4000 字；程序自己写剪贴板（复制会话 ID / 剪贴板再复制）要打标记跳过，避免自激；`COMException` 记录后吞掉。
- **微信**：窗口闪烁（`HSHELL_FLASH`）/ 弹窗轮询为主，通知中心数据库副本（只读、带节流 / 唤醒门限）用于补内容；微信在前台不弹；短时连闪合并为一条；历史仅在内存（≤50 条）。
- **全屏**：1 秒轮询，不挂全局钩子；`QUNS_BUSY` 单独不可信；通用规则排除最大化窗口。
- **线程**：性能采样在后台线程；UI 更新 dispatch 回 UI 线程；不要持锁做慢操作或在 UI 线程做重活。

## 9. 设置与持久化

- 设置文件默认 `%LOCALAPPDATA%\WindowsIsland\settings.json`（不可写时回退 exe 同目录；`ISLAND_SETTINGS_DIR` 可覆盖）。
- `SettingsStore` 顶层：`schema`（当前 5）、`last_page`、`island`（`IslandConfig`，PascalCase 键）、`position`、`shelf_tab`、`shelf`、`clipboard`。
- `IslandConfig.Normalize()` 把所有越界值夹回范围、颜色归一化、全屏名单去重、`ExpandedWidth ≥ CollapsedWidth + 60`；**范围在 `Normalize()` 与设置窗口滑块两处维护**，新增/调整参数必须两处同步，并让 `ApplySettings()` 重建界面、重算窗口、重启相关监听。
- 读取异常不抛到 UI：`Load` 捕获后回退默认；旧的半透明默认色 / 历史写坏的描边有迁移自愈（`LooksLikeBrokenColors`）；旧的 `last_page` 非法时回落到 `DefaultPage`，`DefaultPage` 非法时回落 `progress`。
- 导入 / 导出是整份 `settings.json` 的 JSON；导入会先二次确认、原子替换并整体重建 UI 与外壳。
- 新增参数的标准路径：`IslandConfig` 属性 + 默认值 → `Normalize()` clamp → `Theme` 读取属性 → `SettingsWindow` 控件 → 若参与几何则更新窗口计算与 `verify.mjs` 常量。

## 10. 新增一个页面

1. 实现 `IPage`：`Id`、`Title`、`Build(context)`（只建一次视觉树）、`Update(snapshot)`（每秒快照，可不处理）、`IsVisible`（用于启停自己的采样）、`DesiredHeight`（内容高度）；
2. 在 `PanelHost` 构造函数里注册（`Register(() => new XxxPage())`）——注册顺序就是 tab 顺序与滚轮循环顺序；
3. 需要新图标在 `PanelHost.IconData` 加一条 Path 数据，tab 槽宽按图标尺寸自动算；
4. 需要新数据源时写独立 Service，并按可见性启停；页面实现 `IDisposable` 时 `Rebuild()` 会负责释放；
5. 不要自己改窗口尺寸或动画面板；需要变高时通过 `DesiredHeight` 让 `PanelHost` / 外壳发起高度动画。

## 11. 隐私与安全边界

实现层面坚持「最小读取、只读优先、按需启用、可关闭」：

- 桥接数据只用于显示；`bridge/bridge.mjs` 只读 DSH 文件，不持久化快照；应用写盘的只有设置文件（含可选剪贴板历史明文、置物架路径）、运行日志（已脱敏：不写任务标题 / 提示正文 / 微信会话 / 发送人 / 正文 / 设备名；仍含状态、路径、布局 / 排查信息）、通知中心库只读临时副本；
- 微信消息历史仅在内存；蓝牙设备名 / 电量仅内存展示；调试日志（`ISLAND_DEBUG_WECHAT=toast`、`ISLAND_BRIDGE_DEBUG=1`）也不写标题 / 正文；公开粘贴日志 / 截图前仍需检查路径、机器名与 UA 等；
- 剪贴板 / 微信 / 无线设备 / 性能都可在设置关闭或随页面不可见自动停；
- 不注入、不解密、不 OCR、不发送本地数据；唯一出站请求是 `GET` 桥接地址；
- 详见 [README · 隐私与安全边界](../README.md#隐私与安全边界) 与 [SECURITY.md](../SECURITY.md)。改动涉及新数据源 / 新网络请求 / 新持久化时，必须在 PR 里明确说明并更新文档。

## 12. 测试入口

- `node tests/checks.mjs`：数据 / 演示桥接零依赖自检；
- `node tests/bridge.mjs`：真实 `bridge/bridge.mjs` 的合成 DSH_HOME 测试（多帧 zstd、增量追加、审批 / 提问 / 暂停、无插件 / 新版拆分 / 旧版 / 坏插件降级；不读真实 `.dsh`）；
- `node .tools/build-tools.mjs` + `node .tools/verify.mjs`：自动化 UI 回归（5 case，需交互式 Windows 桌面）：启动配置一致性、窗口几何、性能页高度、切页时序、设置导出-导入-恢复默认往返；断言与证据见 [docs/testing.md](testing.md)；
- `tests/SMOKE.md`：人工冒烟清单；`docs/configuration.md`：全部设置项与环境变量。
