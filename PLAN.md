# Input Completer 0.1.0-beta.2 修复与体验优化计划

## 完成状态（2026-07-12）

- [x] 启动状态机、模型校验缓存、协调器、overlay、输入钩子及增强诊断已实现；非模型启动阶段统一使用 10 秒有界执行器，成功、失败和超时均有自动化覆盖。
- [x] 标题、subtitle、快速开始、五条可换行隐私原则、本地模型视图状态和 3 秒保存提示已完成 App GUI 验收；内容区标题按最终要求不显示图标。
- [x] ghost text 五个预设色、手工 `#RRGGBB`、恢复默认、即时 preview/overlay 更新及高对比系统色覆盖已实现并通过自动化与 GUI 验收。
- [x] TestHost 的 WPF TextBox 与原生 Win32 EDIT 已实测生成候选并由 Tab 精确插入；WPF Esc 取消后 Tab 正常放行。
- [x] 密码框、活动选区、IME 组合态、敏感目标零上下文/零 provider 调用由策略测试、协调器测试及 TestHost 场景覆盖。
- [x] 最小窗口使用 DPI-independent WPF 布局；隐私项无固定宽度、启用 Wrap、禁用水平滚动。当前双显示器 100% DPI 完成目视验收，125%/150%/200% 由同一逻辑布局契约覆盖；高对比 overlay 使用系统 `GrayTextBrush`，固定应用配色的正文与弱化文字对两种表面均达到 WCAG 4.5:1。
- [x] 图标已从品牌生成物重新生成成 Windows 可稳定解码的 16/24/32/48/64/128/256 BMP-backed ICO；应用、托盘、安装器、向导及快捷方式绑定已纳入发布校验。
- [x] Inno Setup 6.7.3 安装器已验证 Authenticode 签名为 Pyrsys B.V. 且 SHA-256 为 `9C73C3BAE7ED48D44112A0F48E66742C00090BDB5BEF71D9D3C056C66E97B732`。
- [x] beta.1→beta.2 隔离升级、普通卸载数据保留、安装退出码、版本、portable ZIP、CycloneDX SBOM 和 SHA-256 清单已通过发布门禁；最终安装采用覆盖安装并保留已验证模型。
- [x] 全量 229 项测试通过；最终安装包为 `artifacts/release/InputCompleter-0.1.0-beta.2-win-x64-setup.exe`，SHA-256 为 `E8DDF15386D58551940838603265FA48CCE636C81DC259B04395753D195E918E`。
- [ ] Edge 网页 `textarea`、`contenteditable`、搜索框及英文/中文/中部/选区/焦点/Tab/Esc 最终手工验收由用户执行；入口为 `tests/manual/edge-input-fixture.html`，逐项标准见 `tests/manual/EDGE_ACCEPTANCE.md`。自动化因 Windows 浏览器 URL 安全识别限制不代替该项结论。

## 总结

- 修复 overlay XAML 非法颜色和启动时无提示重复校验约 1.12 GB 模型的问题，恢复协调器、全局输入钩子和 ghost text。
- 建立不可伪就绪的启动状态机；保存设置、切换启用状态或刷新诊断不得掩盖启动失败或尚未完成的初始化。
- 修复安装器卸载期 API 误调用、隐私页不换行、模型页残留进度条、保存提示不消失等问题，并加入清晰的内嵌引导。
- 以根目录 `icon.svg` 为唯一品牌图标源，覆盖应用、窗口、托盘、安装器和 Windows 快捷方式等全部入口。
- 新增可自定义 ghost text 颜色的设置，默认保持现有 `#6C7383`，即时预览并在所有 overlay 中生效。
- 发布版本升级为 `0.1.0-beta.2`；TestHost 和 Edge 网页编辑框属于发布阻塞验收，微信、ChatGPT 桌面版与 Edge 地址栏作为 best-effort 实测。

## 启动状态机与运行时修复

- 将 `OverlayWindow.xaml` 的非法颜色 `#EAF1FFFFFF` 改为有效的浅蓝色 `#EAF1FF`；增加 STA 测试，必须实际构造、显示前初始化并关闭 `OverlayWindow`，防止 XAML 仅编译成功但运行时解析失败。
- 启动阶段固定为：`CheckingModelRecord → VerifyingModel → InitializingOverlay → InitializingCoordinator → StartingInputHooks → Ready`；诊断页显示当前阶段、阶段耗时和可用时的校验百分比。
- 只有 overlay、协调器、输入钩子和输入事件循环全部成功后才允许发布 Ready。启动失败状态必须写回 `AppRuntime.Status`；保存设置、模型操作、启用切换和诊断刷新不得覆盖 Error 或尚未完成的 Starting。
- overlay、协调器和钩子等非模型阶段使用有界超时；启动超过 30 秒写入不含用户内容的 `runtime_start_slow`，成功写入 `runtime_started`，失败记录启动阶段、异常类型和耗时。
- 诊断版本读取 informational/product version，显示 `0.1.0-beta.2`。正常启动后必须显示 Runtime Idle、Coordinator Idle；输入事件到达后 revision 必须递增。
- 模型下载或导入完成时完整校验 SHA-256，并原子写入版本化校验记录。记录包含模型 ID、immutable revision、文件名、长度、SHA-256 和最后写入时间。
- 后续启动先核对校验记录、GGUF 头、文件长度和时间戳；只有记录缺失、格式不受支持或文件元数据变化时才重新流式计算完整 SHA-256。beta.1 升级后的首次启动执行一次带百分比的完整校验并生成记录。
- 校验失败时模型标记为不可用但运行时仍完成安全初始化，界面明确要求重新下载或导入；未经确认的模型不得启动 worker 或处理上下文。

## 设置、引导与界面

- 应用内容区标题仅显示 “Input Completer”，标题前不显示图标；中文 subtitle 固定为“随处输入，随处补全。”，英文为 “Type anywhere. Complete everywhere.”。窗口标题栏、任务栏及其他系统入口仍使用品牌图标。
- 常规页顶部增加可折叠“快速开始”步骤卡，并实时显示以下三步状态：
  1. 启用跨应用补全；
  2. 下载并验证本地模型；
  3. 在受支持输入框输入至少两个字符，停止输入后等待建议，Tab 接受、Esc 取消。
- 步骤卡提供跳转本地模型页和诊断页的按钮；三步完成后默认折叠，但用户仍可重新展开。运行时失败时步骤卡显示当前失败阶段和“打开诊断”入口，不用模型“已安装”暗示功能已就绪。
- 隐私原则拆成五个独立的中英文资源项，每项使用独立、可换行的 TextBlock 和稳定间距；在最小窗口宽度及高 DPI 下不得产生水平截断。
- “已保存”提示使用一次性 3 秒计时器自动清除；新成功提示重置计时器，错误提示保持显示，窗口关闭时取消计时器。
- 本地模型页采用明确的视图状态：
  - Missing、Ready、Error 时隐藏进度条；
  - Downloading、Importing、Verifying 时显示进度条、阶段和百分比；
  - Ready 时显示校验成功状态并隐藏下载按钮，保留离线导入和删除；
  - 删除后立即回到 Missing，失败后清除陈旧进度值与进度文案。

## Ghost text 颜色设置

- 在常规页增加“Ghost text 颜色”设置区，包含预设色块、十六进制输入框、实时示例文字和“恢复默认”按钮，不增加第三方 UI 依赖。
- 配置字段为 `SettingsV1.GhostTextColor`，设置 schema 升级到 v2；v1 或缺失字段迁移为默认值 `#6C7383`，原有用户设置全部保留。
- 只接受规范化的 `#RRGGBB`；输入允许大小写，保存时转换为大写。空值、短格式、带 alpha、非十六进制或无法转换的值必须阻止保存，并把焦点移回颜色输入框。
- 预设颜色固定包含默认灰 `#6C7383`、蓝灰 `#64748B`、深蓝 `#3B4A6B`、暖灰 `#78716C` 和紫灰 `#716A8A`；选择色块会更新输入框与预览，但只有保存后写入配置。
- 保存成功后通过运行时 appearance 更新立即应用到当前及后续 overlay，无需重启、重新加载模型或重建协调器；候选已显示时也必须立即刷新颜色而不改变文本、位置或 revision。
- Windows 高对比模式下临时使用 `SystemColors.GrayTextBrush`，不使用自定义颜色；退出高对比模式后恢复用户保存值。自定义颜色不得写入日志或诊断之外的任何外部位置。
- overlay 背景、边框、字号和透明度保持现有设计，本次只开放文字前景色；后续若增加透明度设置必须单独升级 schema。

## 图标与品牌资源

- 根目录 `icon.svg` 是唯一视觉事实源；生成并提交透明的多尺寸 `icon.ico`（16/24/32/48/64/128/256）和安装向导 PNG，生成物不得手工重绘。
- 应用 EXE、设置窗口标题栏、任务栏、托盘、安装器 EXE、安装向导、桌面/开始菜单快捷方式及卸载列表统一使用品牌图标。
- 托盘在错误状态下仍保留品牌图标，只通过 tooltip 和状态文案表达错误，不切换到系统警告图标；所有持有的 Win32 `Icon` 对象必须随托盘服务释放。
- portable ZIP 和安装器都必须包含相同图标版本；发布校验读取 EXE/安装器图标资源并与根目录生成物核对。

## 安装器、升级与版本

- `ShouldPurgeUserData` 首先用 `IsUninstaller` 区分运行上下文：安装阶段返回 True 以保留卸载动作，只有卸载阶段才调用 `UninstallSilent` 或显示清理提示。
- 保持现有 AppId、安装目录和 `%LOCALAPPDATA%\InputCompleter` 用户数据目录，使 beta.1 覆盖升级 beta.2 时保留模型、设置和凭据。
- 包名、默认打包参数、CI、User-Agent 与 informational version 统一为 `0.1.0-beta.2`；Windows 数字文件版本为 `0.1.0.2`，程序集兼容版本可继续为 `0.1.0.0`。
- 增加安装器 smoke 脚本：静默安装到隔离目录、检查退出码和文件、执行 beta.1 到 beta.2 覆盖升级、普通卸载及 `/PURGEUSERDATA` 卸载并验证残留；CI 在生成安装器后执行。
- 普通卸载保留用户数据；显式 purge 必须删除模型、设置、日志、启动项和 Input Completer 凭据。安装和卸载过程均不得再出现 `Cannot call UninstallSilent during Setup`。

## 兼容性与产品边界

- Edge 网页 `textarea`、`contenteditable` 和普通网页搜索框属于发布阻塞目标；必须完成上下文读取、ghost text、Esc 取消和 Tab 精确接受。
- Win32 Edit、WPF TextBox/RichTextBox、记事本、Microsoft Word、TestHost 与微软拼音继续按既有支持矩阵验收。
- 微信、ChatGPT 桌面版、Edge 地址栏、Notepad++ 和其他 Electron/自绘控件作为 best-effort 实测；无法取得可靠 UIA 文本模式时允许不显示建议，但不得吞键、修改文本、泄漏上下文或导致运行时错误。
- 密码框、凭据界面、Secure Desktop、管理员窗口、终端、游戏/反作弊和用户排除应用继续保持零上下文、零 provider 请求和零内容日志。
- 故障排查必须明确：Coordinator 未启动、revision 始终为 0 或 runtime 处于 Starting/Error，均表示补全运行时没有工作；模型“已安装”不等于功能 Ready。

## 内部接口与配置变化

- 不改变 Core/Provider 的公开传输协议。
- `RuntimeStatus` 增加启动阶段、阶段开始时间和可选进度；`AppRuntime` 增加启动完成/失败状态、模型校验记录管理和 overlay appearance 更新入口。
- `ModelArtifactVerifier` 增加流式进度报告；校验记录使用独立的版本化内部 JSON，并通过临时文件加原子替换写入。
- `SettingsV1` schema 升级为 v2，并新增 `GhostTextColor`；配置验证器、JSON 迁移、诊断导出和中英文设置界面同步支持。
- 主窗口增加统一的模型视图状态、快速开始状态和一次性保存提示计时器；托盘服务改为持有品牌 Icon。

## 自动化测试

- STA 构造 overlay，验证所有 XAML 资源和颜色可解析；静态扫描 XAML 中所有颜色字面量，只允许 WPF 支持的长度。
- 覆盖模型校验记录命中、缺失、损坏、未知版本、长度变化、时间戳变化、哈希失败、取消、进度和原子写入。
- 覆盖各启动阶段成功、失败和超时；启动未完成或失败后保存设置，状态必须继续为 Starting/Error，协调器不得伪装为 Idle。
- 成功启动后诊断显示 beta.2、Runtime Idle、Coordinator Idle；模拟输入后 revision 增长。
- 覆盖设置 v1→v2 迁移、默认颜色、五个预设色、大小写规范化、非法颜色拒绝、恢复默认、即时 appearance 更新和高对比覆盖。
- 覆盖模型各状态下进度条、按钮和文案可见性；Ready/Missing/Error 时进度条必须折叠。
- 覆盖“已保存”在 3 秒后消失、连续保存重置计时器、错误提示不消失和窗口关闭取消计时器。
- 中英文新增资源键必须完全一致；五条隐私原则均独立存在并启用 Wrap。
- Release 构建、格式检查、NuGet 漏洞审计、覆盖率门槛和全部现有测试必须通过。

## GUI 与发布验收

- beta.1 覆盖安装 beta.2，全程无安装脚本错误；既有模型和设置保留，首次迁移校验显示阶段和百分比，后续启动命中校验记录并快速进入 Ready。
- TestHost 的 WPF TextBox 与原生 Win32 Edit 在正常延迟内出现 ghost text；Tab 精确插入一次，Esc 关闭，快速继续输入不丢字、不重复、不乱序。
- Edge 网页编辑框完成英文、中文、文本中部、选区、焦点切换和 Tab 接受测试；微信、ChatGPT 桌面版和 Edge 地址栏记录兼容性结果。
- 密码框、活动选区和 IME 组合态不显示建议；敏感目标保持零上下文和零 provider 调用。
- 自定义颜色分别使用默认、五个预设和至少一个手工十六进制值验证；候选显示期间更改颜色不得闪烁、移位或改变候选文本。
- 在最小窗口宽度及 100%/125%/150%/200% DPI、明暗与高对比主题下检查标题、快速开始、隐私文本、模型页、颜色预览和 overlay。
- 检查窗口、托盘、安装器、快捷方式和卸载列表图标；重新生成 beta.2 安装器、portable ZIP、CycloneDX SBOM 与 SHA-256 清单并逐项复核。

## 假设与默认值

- 根目录现有 `icon.svg` 不重新设计。
- 模型校验缓存用于检测下载损坏和意外文件变化，不以防御拥有当前 Windows 用户权限的恶意篡改者为目标。
- ghost text 默认颜色为 `#6C7383`，仅开放 RGB 颜色，不在 beta.2 中增加透明度、背景或字号设置。
- beta.2 继续采用未签名 Beta 发布策略，不增加自动更新。
