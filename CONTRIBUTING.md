# 参与贡献 / Contributing

感谢愿意改进 Windows Island！这是一个个人维护的开源项目，Issue 和 PR 都欢迎。为了让 review 和验证都轻松一点，请先看下面的约定。

## 开始之前

- 有明确 Bug 或功能建议：先开 Issue（模板会引导你提供版本、Windows 版本、最小复现）；较大的改动建议先讨论方向再动手；
- **安全问题不要公开报**：按 [`SECURITY.md`](SECURITY.md) 走私密渠道；
- 请遵守基本的尊重与包容；不人身攻击、不灌水、不提交广告或与项目无关的改动。

## 开发环境

- Windows 10 / 11（64 位）；
- [.NET 10 SDK](https://dotnet.microsoft.com/download)（含 Windows Desktop 组件）；
- **Node.js 22.15+**（推荐 24 LTS）：真实 DSH 桥接 `bridge/bridge.mjs` 与 `tests/bridge.mjs` 需要内置 zstd；`examples/mock-bridge.mjs` 与 `tests/checks.mjs` 只需 Node 18+；`.tools/*.mjs` 需 Node 20.11+；无任何 npm 依赖；
- 界面全部是 **C# 代码构建的 WPF**（没有 XAML）。入口 `src/Program.cs`，只编译 `src/**/*.cs`。

```powershell
dotnet build Island.csproj -c Release       # 必须 0 error，尽量 0 warning
node tests\checks.mjs                       # fixture / 模拟桥接自检
node tests\bridge.mjs                       # 真实桥接的合成 DSH_HOME 测试（不读真实 ~/.dsh）
node .tools\build-tools.mjs                 # 仅在要跑自动化 UI 回归时需要（编译 Shot/Mouse 辅助工具）
node .tools\verify.mjs                      # 需要交互式 Windows 桌面，详见 docs\testing.md
.\bin\Release\net10.0-windows\Island.exe   # 运行
```

开发时建议用 `node .tools\dev.mjs build|run|stop`；调试与截图请设置 `ISLAND_SETTINGS_DIR` 到临时目录，别污染自己的 `%LOCALAPPDATA%\WindowsIsland\settings.json`（见 [`docs/configuration.md`](docs/configuration.md)）。

## 代码与设计约定

先读 [`docs/architecture.md`](docs/architecture.md)。几个最容易踩的点：

1. **面板尺寸 / 圆角 / 阴影只走 `IslandAnimator`**；不要逐帧改 `Window.Width/Height/Left`，动画期间阴影必须隐藏，圆角按时间插值高度计算；
2. **窗口尺寸只在设置 / DPI 变更时改**；收起 / 展开、切页只改内容与面板高度动画；
3. **展开 / 收起内容用 `Opacity` + `ScaleTransform`**，不做裁剪；渲染用 `UiKit.SetText/SetFill/SetBorder` 做差值赋值，值没变不碰依赖属性；
4. **定位只走 `RepositionToTargetScreen()`**，拖动只走 `Native.MoveWindowPx` 并让 `_dragging` 门挡住其它重定位路径；不要用 `Window.Left/Top` 计算居中，不要 `DragMove()`；
5. **新页面**：实现 `IPage`（`Id/Title/Build/Update/IsVisible/DesiredHeight`），在 `PanelHost` 注册，图标加在 `PanelHost.IconData`；不要自己改窗口尺寸；
6. **新增可调参数**：`IslandConfig` 属性 + `Normalize()` 的 clamp + `Theme` 读取 + `SettingsWindow` 的控件（范围为两处：clamp 与滑块 min/max），并在 `ApplySettings` 链路生效；
7. **颜色**统一走 `IslandConfig.NormalizeHex` / `ParseHex` / `ToHex`，不要绕过它手写 `ColorConverter`；非法值要回退默认而不是抛异常；
8. **样式**：设置窗口画刷集中在 `SettingsTheme.cs`；颜色与字体的默认值在 `Theme` / `IslandConfig`；不要引入 WinForms（托盘用原生 `Shell_NotifyIcon` + 弹出菜单）；
9. **轮询要按可见性启停**：性能采样只在性能页可见或收起态性能胶囊显示时运行；无线设备、剪贴板、微信等都不要无条件常驻轮询；
10. **资源释放**：`Dispose` / 事件解绑要成对；阴影、图标、HICON 注意释放，别把 UI 线程锁死在采样上。

不要求一次 PR 修完所有历史风格问题；但新改动请遵守以上约定，改动到动画 / 几何 / 设置时请跑 `verify.mjs` 并附上结果。

## 提交与 PR

- **提交信息**：第一行说明做了什么，正文补充关键改动 + **怎么验证的**（命令、结果，必要时截图说明）；
- **一个 PR 聚焦一件事**；不要把无关重构、格式化、功能混在一起；
- 提交前请自查：
- [ ] `node tests\checks.mjs` 通过；`dotnet build Island.csproj -c Release` 0 error；
- [ ] 涉及 `bridge/bridge.mjs` / 协议 / 花费规则时 `node tests\bridge.mjs` 通过（72 checks）；确认构建输出 `bin\Release\net10.0-windows\bridge\bridge.mjs` 存在且与源同哈希；
  - [ ] 涉及 UI / 动画 / 几何 / 设置往返时，`node .tools\verify.mjs` 通过（或说明未跑的原因 + 手工验收结果）；
  - [ ] `git diff --stat` / `git status` 只包含预期文件；没有 `settings.json`、`island.log`、`debug.log`、`bin/`、`obj/`、`shots/`、`*.pid` 等；
  - [ ] **隐私检查**：没有真实任务名 / 会话内容 / 用户目录 / 机器名 / 设备 MAC / 剪贴板内容 / 凭据；测试数据放在 `tests/fixtures/` 且为合成数据；
  - [ ] 新增第三方代码 / 素材已在 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) 注明来源与许可，且许可兼容 MIT；
- [ ] 新增环境变量 / 设置项 / 协议字段已更新相应文档（`docs/configuration.md`、`docs/bridge-protocol.md`、`bridge/README.md`）与 `tests/checks.mjs` / `tests/bridge.mjs`（若涉及 fixture 或真实桥接）。

## 测试数据与示例

- `tests/fixtures/*.json` 必须是**合成演示数据**（`host: demo-pc`、`D:\demo\...` 这类占位路径，不含真实姓名 / 学校邮箱 / 账号目录 / 私人任务文本）；`tests/checks.mjs` 会扫描常见隐私模式防回归；
- `tests/bridge.mjs` 的 DSH_HOME 必须**在临时目录合成**（多帧 zstd 日志、账本、工作区、假计价模块）；**绝不**把真实 `~/.dsh` 日志、真实任务标题、真实 `/status` 或真实 `dsh-cost-meter` 源码复制进仓库 / 夹具；
- 添加新场景时请同时更新 `tests/checks.mjs` 的场景约束，并在 [`docs/bridge-protocol.md`](docs/bridge-protocol.md) 说明字段语义；
- 截图请用合成数据 + `docs/configuration.md` 中的调试变量生成，并避免把桌面壁纸、其他窗口、任务栏内容截进去（参考 `docs/testing.md` 的干净背景做法）；
- 不要提交任何真实用户的 `settings.json`、微信消息、设备列表、DSH 会话 / 账本、真实桥接日志、工作日志或内部交接文档；真实 `/status` 含任务标题 / 路径 / 审批内容与 `host`（默认机器名）。

## 许可

提交贡献即表示你同意以 [MIT 许可证](LICENSE) 授权你的贡献，并确认你有权这样做。第三方代码 / 素材必须保留其原始版权与许可声明。
