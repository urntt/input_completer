# Input Completer

> [!WARNING]
> **Work in progress：** 本项目仍处于早期开发阶段，当前构建仅供开发与测试，不代表正式发布版本。已知问题和剩余验收项见 [PLAN.md](PLAN.md)。

Input Completer 是一个面向 Windows 11 的中英文跨应用 ghost text 输入补全工具。它在用户停止输入后读取有限的 caret 上下文，通过本地小型语言模型生成单行建议，并且只在建议仍属于当前输入位置时允许按 Tab 接受。

## 当前目标

- Windows 11 24H2+、x64、普通用户权限
- 端侧 Qwen 模型默认离线运行
- 可配置 OpenAI-compatible 本地或云端端点
- 单行、单候选 ghost text；Tab 接受、Esc 取消
- 密码框和敏感目标零采集，默认无遥测
- 安装器与 portable ZIP 两种交付

完整产品边界见 [VISION.md](VISION.md)，实施与验收项见 [PLAN.md](PLAN.md)。

## 开发构建

本仓库固定使用 .NET SDK 10.0.301。首次执行：

```powershell
powershell -ExecutionPolicy Bypass -File scripts/bootstrap.ps1
powershell -ExecutionPolicy Bypass -File scripts/build.ps1
```

构建产物写入 `artifacts/`。详细依赖、测试和打包方式见 [开发文档](docs/DEVELOPMENT.md)。

## 隐私与兼容性

本地模型不会把上下文发送到网络。只有用户显式启用远端 provider 后，有限上下文才会发送到显示的 HTTPS 地址。日志不记录输入文本或密钥。详见 [隐私说明](docs/PRIVACY.md) 与 [支持矩阵](docs/SUPPORTED_APPS.md)。

## 许可证

项目代码以 [MIT License](LICENSE) 发布。模型、llama.cpp 和其他依赖的许可见 [第三方声明](docs/THIRD_PARTY_NOTICES.md)。
