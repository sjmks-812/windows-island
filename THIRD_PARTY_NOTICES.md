# 第三方致谢与许可 / Third-Party Notices

本项目 **Windows Island** 自身以 [MIT 许可证](LICENSE) 发布（Copyright (c) 2026 sjmks-812）。

## 岛仔 · Daozai

- **上游项目**：[Renly1994/xiaotang-daozai](https://github.com/Renly1994/xiaotang-daozai)（Rust + egui 的 Windows 桌面信息岛）
- **许可**：MIT License
- **上游版权声明**：`Copyright (c) 2026 小唐的Token and Daozai contributors`
- **与本项目的关系**：本项目的界面布局思路、配色取向、吉祥物「盯盯」的"只有一对眼睛"形象、7 种状态 / 12 组表情的体系，以及若干交互语义（滚轮切页、置物架与剪贴板、全屏细线、性能页卡片布局、收起态性能胶囊等）参考并致敬 Daozai；本项目是**独立的 C# / WPF 实现**，仓库不包含上游的 Rust 源代码或位图资源，吉祥物与图标均由本仓库的矢量 / 绘制代码生成。
- **许可义务**：上游采用 MIT 许可，要求在下游副本中保留其版权声明与许可声明。以下完整收录上游 MIT 许可证文本。

### 上游 MIT 许可证全文

```text
MIT License

Copyright (c) 2026 小唐的Token and Daozai contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

> Daozai 项目名称、图标与品牌标识的相关权利归其作者所有；MIT 许可不授予商标权，本项目的名称与图标均为自己的实现。

## 运行时与开发工具

- **.NET 10 / WPF / Windows Desktop Runtime**：Microsoft，MIT License；作为运行与构建环境使用，不随本仓库分发其源代码。
- **Node.js**：仅用于运行演示桥接 `examples/mock-bridge.mjs` 与测试脚本（需用户自行安装），不随仓库分发；Node.js 采用其自身的 MIT 风格许可证。
- 本项目未引用任何 NuGet 包；运行时仅依赖 .NET 10 框架自带程序集、Windows 系统库（Win32 / PDH / DXGI / SetupAPI / winsqlite3 等，均为操作系统组件）。

## 名称与商标

DeepSeek、DeepSeek Harness（DSH）等名称与商标归其权利人所有。本项目是独立的社区开源项目，与 Daozai 上游、DeepSeek 官方均无隶属、赞助、合作或背书关系；对 DSH 生态的兼容仅指通过公开的本机 HTTP 桥接协议交换任务进度 JSON。
