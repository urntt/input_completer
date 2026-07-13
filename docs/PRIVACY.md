# 隐私说明

## 默认行为

- 默认使用本地模型，输入上下文只存在于当前进程和本机 UIA broker/模型 worker 的内存中。
- 默认不启用遥测、崩溃上传或远程日志。
- 日志只包含版本、provider 类型、状态码、耗时、目标进程名和脱敏错误分类，不包含输入、候选、API key、完整 URL 查询参数或 HTTP 响应正文。

## 敏感目标

在发起任何 UI Automation 或 provider 请求前，应用会拒绝：

- UIA `IsPassword=true` 或 Win32 `ES_PASSWORD` 控件；
- Windows 凭据与登录界面、Secure Desktop 和锁屏；
- 完整性级别高于本应用的目标进程；
- 用户在应用规则中禁用的可执行文件。

若无法可靠判断目标是否安全，默认不生成建议。

## 云端 provider

- 云端 provider 默认关闭，启用时显示目标地址和最大上下文范围。
- 非 loopback 地址只允许 HTTPS；`localhost`、`127.0.0.1` 和 `::1` 可使用 HTTP。
- API key 存入当前用户的 Windows Credential Manager，不写入 JSON、日志或环境文件。
- 测试连接使用固定测试内容，不发送用户当前输入。

## 本地文件

- 设置、日志和模型位于 `%LOCALAPPDATA%\InputCompleter`。
- 交互卸载可选择同时清除模型、设置和凭据；静默卸载默认保留用户数据，只有显式传入 `/PURGEUSERDATA` 才彻底清理。
- “导出诊断”生成的报告经过脱敏，用户可在分享前自行检查内容。
