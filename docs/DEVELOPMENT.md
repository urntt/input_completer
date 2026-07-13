# 开发与构建

## 环境

- Windows 11 24H2+ x64
- .NET SDK 10.0.301
- Inno Setup 6.7.3（正式打包必需；安装程序的 SHA-256 与 Authenticode 签名方固定在 `eng/dependencies.json`；只验证 portable 时可显式传 `-SkipInstaller`）

仓库不依赖系统安装的 SDK。`scripts/bootstrap.ps1` 会把固定 SDK 安装到被忽略的 `.tools/dotnet`，并验证版本。

## 命令

```powershell
powershell -ExecutionPolicy Bypass -File scripts/bootstrap.ps1
powershell -ExecutionPolicy Bypass -File scripts/build.ps1
powershell -ExecutionPolicy Bypass -File scripts/test.ps1
powershell -ExecutionPolicy Bypass -File scripts/package.ps1
```

`build.ps1` 执行 restore、格式验证和 Release 构建；`test.ps1` 执行单元/集成测试并生成覆盖率；`package.ps1` 发布 self-contained x64 文件、portable ZIP、安装器、SBOM、第三方声明和 SHA-256 清单。缺少 Inno Setup 时正式打包会失败，避免误把不完整产物当作发布版本。

## 代码约束

- 文档和 README 使用中文；代码注释和 docstring 使用英文。
- Core 不引用 WPF、Win32 或网络实现。
- 低级 hook 回调只能做常量时间判断、原子状态领取和入队。
- 所有 UIA 调用都在 broker 中，所有跨进程消息都带协议版本与长度限制。
- 用户文本、候选和密钥不得进入日志或测试快照。

## 目录

- `src/InputCompleter.Core`：状态机、契约、规则和纯逻辑。
- `src/InputCompleter.WindowsInterop`：hooks、Win32、overlay 和插入。
- `src/InputCompleter.UiaBroker`：可重启 UIA 子进程。
- `src/InputCompleter.Providers`：本地模型、下载与 OpenAI-compatible provider。
- `src/InputCompleter.App`：WPF 生命周期、托盘、设置和协调器。
- `tests`：单元、集成与测试宿主。
- `packaging`、`scripts`：安装和可复现交付。
