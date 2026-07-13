# VISION.md

Input Completer 是 Windows 桌面端的跨应用中英文输入补全工具。用户停止输入后，应用在 caret 附近显示一条不抢焦点的 ghost text；仅在建议仍属于当前窗口、控件、文本版本和 caret 时，用户才能按 Tab 接受。

[Qwen](https://huggingface.co/Qwen/Qwen3.5-0.8B-Base)
[textcompleter](https://www.textcompleter.com/)

---

## 项目定义

- 产品定位：输入补全工具
- 首个交付：`0.1.0-beta.1`，面向日常写作、聊天和办公
- 支持平台：Windows 11 24H2 及以上、x64、普通用户权限
- 界面语言：简体中文与英文，跟随系统并允许手动选择
- 开源许可：MIT；模型和第三方组件保留各自许可证

## 核心目标

- 使用端侧小型语言模型提供默认的离线补全，并允许用户显式配置 OpenAI-compatible 本地或云端端点。
- 首版只显示单行、单候选建议；默认读取 caret 前 2048、后 256 个字符，所有上下文只驻留内存。
- 无建议、IME 组合中、焦点或文本版本不一致时，Tab 必须原样透传。
- 密码框、凭据界面、Secure Desktop、提升权限窗口和用户排除的应用永不读取、上传或记录上下文。
- UI Automation、模型、网络和 overlay 的任何失败都必须静默降级，不得吞键、丢字、破坏剪贴板或阻塞正常输入。

## Beta 支持边界

- 发布阻塞目标：标准 Win32/WPF 文本控件、记事本、Microsoft Word、Edge 的 `textarea`/`contenteditable` 与微软拼音。
- Notepad++、微信和 Electron 应用作为 best-effort 兼容项，实测结果记录在支持矩阵中。
- 不支持终端、游戏/反作弊、独占全屏、canvas/自绘且不暴露 UIA 文本模式的编辑器、Secure Desktop 和管理员权限目标。
- 本项目不是输入法或 TSF text service；对于不暴露 `TextEditPattern` 的应用，只能使用提交后稳定窗口来保守判断中文输入完成。

## 隐私与信任

- 本地模型是默认 provider；云端 provider 默认关闭，启用前必须显示目标地址和发送范围。
- API key 保存到 Windows Credential Manager；设置、日志和诊断报告不得包含密钥或用户文本。
- 默认无遥测、无崩溃上传、无后台内容采集；诊断只记录版本、状态码、耗时、进程名和脱敏错误类别。
- 模型和 runtime 固定 immutable revision、大小与 SHA-256；下载完成并验证后才原子启用，不自动追随上游更新。

## 交付标准

- 提供 self-contained `win-x64` portable ZIP 和无 UAC 的每用户 Inno Setup 安装器。
- 首个 Beta 未签名但提供 SHA-256、SBOM 和第三方声明；获得代码签名证书前不实现自动更新。
- 正确性、安全、性能和兼容门槛以 `PLAN.md` 为验收清单；未通过发布阻塞门槛不得宣称 Beta 完成。
