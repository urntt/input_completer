# 支持矩阵

## 发布阻塞范围

| 类别 | 目标 | 验收要求 |
| --- | --- | --- |
| 系统 | Windows 11 24H2、25H2 x64 | 普通权限、100%–200% DPI |
| 原生文本 | Win32 Edit、WPF TextBox/RichTextBox、记事本 | 上下文、caret、overlay、Tab 接受完整通过 |
| Office | Microsoft Word | 普通文档编辑区完整通过 |
| Chromium | Edge `textarea`、`contenteditable` | 单行建议和中英文输入完整通过 |
| 中文输入 | 微软拼音 | 组合态不建议，提交并稳定后再触发 |

## Best-effort

Notepad++、微信、ChatGPT 桌面版、Edge 地址栏和其他 Electron 应用会纳入人工实测，但其自绘控件或不完整的 UIA provider 可能只能获得部分能力。无法可靠取得上下文或 caret 时，应用不显示建议。

## 明确不支持

- 终端、控制台、游戏、反作弊进程和独占全屏应用；
- 提升权限的目标窗口、UAC 与 Secure Desktop；
- 密码框、凭据输入和用户排除的应用；
- canvas、自绘编辑器或未暴露 UIA TextPattern/标准 Win32 Edit 接口的控件。

## 通用行为保证

- 无当前可接受建议时，Tab 必须原样透传。
- 焦点、selection、caret、文本或窗口变化会立即作废旧建议。
- provider/UIA/overlay 失败不会弹出打断输入的对话框，也不会修改目标文本。
