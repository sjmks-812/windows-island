## 做了什么

<!-- 一句话说明目的；关联 Issue 用 Fixes #123。
涉及 UI 外观 / 几何 / 动画 / 设置的改动，建议附合成数据截图（不要真实桌面 / 任务 / 剪贴板 / 设备信息）。 -->

## 怎么验证的

- [ ] `node tests/checks.mjs` 通过（fixtures / mock 桥接）
- [ ] `dotnet build Island.csproj -c Release`：`0 warning / 0 error`
- [ ] 涉及动画 / 几何 / 切页 / 设置往返时运行 `node .tools\verify.mjs`：
      <!-- 贴结果，例如 `5 passed, 0 failed`、耗时与关键数值；未运行请写明原因与替代验证 -->
- [ ] 按 `tests/SMOKE.md` 人工过了一遍相关项（列出项与结果；未验证项请说明）
- [ ] 若新增 / 修改协议字段、环境变量、设置项或调试钩子：已同步文档与 `tests/checks.mjs`

## 隐私、安全与许可自查

- [ ] 改动、提交的测试数据、截图、日志里**没有**真实任务 / 会话内容、工作区路径、剪贴板文本、蓝牙设备名 / MAC、微信消息、主机名、账号、Token 或完整 `settings.json`
- [ ] 新增的 fixtures / 截图全部基于合成演示数据，且 `tests/checks.mjs` 的隐私扫描通过
- [ ] `git status` 没有混入 `bin/`、`obj/`、`shots/`、`settings.json`、`island.log`、`debug.log`、`*.pid`、临时脚本或工作日志
- [ ] 新增第三方代码 / 素材来源明确、许可兼容 MIT，并已更新 `THIRD_PARTY_NOTICES.md`
- [ ] 新的数据源 / 网络请求 / 持久化 / 权限需求已在 PR 描述中说明，并尽量做成可关闭 / 只读 / 本地

## 备注 / 未完成项

<!-- 例如：需要真实蓝牙硬件 / 微信环境才能验证的部分；对其它平台 / 旧 Windows 版本的影响；后续计划。 -->
