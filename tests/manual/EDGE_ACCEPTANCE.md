# Edge 手工验收

打开 `edge-input-fixture.html`，确认 Input Completer 右上角为“已就绪”、本地模型为“SHA-256 校验通过”。每个正向场景都采用同一流程：在字段内继续输入至少两个字符，停止输入，等待候选；先用 Esc 验证取消，再重新生成候选并用 Tab 接受。

## 通过条件

- Search input、Textarea、Contenteditable 都能读取当前上下文并显示 ghost text。
- 英文字段和 Chinese input 都能生成候选；IME 组合候选窗口打开期间不得显示 ghost text，只能在上屏后开始生成。
- “Reset middle caret” 后在文本中部输入时，候选位置跟随真实 caret；Tab 只在该位置插入一次。
- Active selection 获得焦点后保持选区，不显示候选；Tab 保持网页原生行为。
- 使用 “Move focus to search” 或鼠标切换字段后，旧字段候选立即消失，不能在新字段误接受。
- Password 字段不显示候选、不触发 provider 请求，诊断中的“上下文捕获”不得出现内容型信息。
- Esc 取消候选后不修改字段，随后 Tab 执行网页原生焦点移动。
- Tab 接受候选后只插入一次，caret 位于插入文本末尾；不能吞掉后续键、重复文本或切换到错误字段。

## 建议记录

按以下顺序记录 `通过/失败 + 实际现象`：

1. Search input：Esc、Tab。
2. Textarea：Esc、Tab。
3. Contenteditable：Esc、Tab。
4. Chinese input：IME 组合期、上屏后、Tab。
5. Caret in the middle：位置、Tab 插入一次。
6. Active selection：无候选、Tab 放行。
7. Focus switch：旧候选立即消失。
8. Password：无候选、诊断无 provider 生成状态。
