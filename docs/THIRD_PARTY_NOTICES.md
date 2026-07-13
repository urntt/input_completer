# 第三方声明

实际发布时以锁定依赖和 `artifacts/sbom` 为准。本项目计划分发或下载的主要第三方组件如下：

## Qwen2.5-1.5B-Instruct-GGUF

- 来源：`Qwen/Qwen2.5-1.5B-Instruct-GGUF`
- 固定 revision：`62a8d092b0a1047016f3edbd0fde387598727aa5`
- 默认候选：`qwen2.5-1.5b-instruct-q4_k_m.gguf`
- 许可证：Apache License 2.0
- 模型不会包含在安装器中；用户首次启用时确认许可证后下载。

## llama.cpp

- 来源：`ggml-org/llama.cpp`
- 固定构建：`b9966` / `c749cb041706647f460bb918cccc9d91995205ab`
- 许可证：MIT
- 完整许可证随发行包位于 `licenses/llama.cpp/LICENSE`。

## .NET

- 来源：Microsoft .NET 10
- 许可证与第三方通知随 self-contained 发布目录一并分发。
- 完整文本位于 `licenses/dotnet/LICENSE.txt` 与 `licenses/dotnet/ThirdPartyNotices.txt`。

NuGet 测试依赖不会进入运行时安装包，但仍会记录在开发 SBOM 与依赖锁文件中。
