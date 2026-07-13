# 发布流程

1. 从干净工作树执行 `scripts/build.ps1` 与 `scripts/test.ps1`。
2. 完成 Windows 24H2/25H2、Tier-1 应用、微软拼音和 DPI 人工矩阵。
3. 执行 `scripts/package.ps1 -Version <semver>` 生成 portable ZIP、安装器、SBOM 和 SHA-256。
4. 在干净虚拟机验证 fresh install、覆盖升级、失败升级回滚、普通卸载和 purge 卸载。
5. 核对第三方声明、模型清单、哈希、版本号与 Git commit。

首个 Beta 未签名，不包含自动更新。发布说明必须明确 SmartScreen 风险并提供 SHA-256 校验方式。获得可信代码签名证书后，发布门禁必须增加 EXE/DLL/安装器签名和 RFC 3161 时间戳反向验证。

静默卸载默认保留 `%LOCALAPPDATA%\InputCompleter`；要删除模型、设置、日志和当前用户的全部 Input Completer 凭据，调用卸载器时同时传入 `/VERYSILENT /PURGEUSERDATA`。
