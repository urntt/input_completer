# 性能与模型评测

本工程只提交评测方法、固定输入和可复跑工具，不提交推测出来的分数。`artifacts/benchmarks/` 下的 JSON/CSV 必须由实际运行生成；没有完成三模型哈希校验、性能测量和盲评时，工具不会宣布 Qwen3.5 获胜。

## 1. Hook 硬门槛

在 Windows 11 x64 的 Release 构建中运行：

```powershell
powershell -ExecutionPolicy Bypass -File scripts/benchmark.ps1 -Mode Hook -Events 100000
```

工具先预热 10,000 次，再对每个合成普通键盘事件单独调用 `KeyboardHookPolicy.EvaluateKeyDown`。事件混合无修饰键、Shift、Ctrl、Alt 和 Windows 修饰键，但不携带候选，因此全部必须透传。报告使用 nearest-rank 计算 p50/p95/p99，同时比对输出序号集合与顺序。以下条件全部满足才返回退出码 0：

- p99 不高于 1 ms；
- 吞键、缺失、重复和乱序计数均为 0；
- 实测事件不少于 100,000 个。

结果写入 `artifacts/benchmarks/hook-<UTC>/hook-report.json`，包含计时器频率和运行环境。该微基准验证策略热路径，不等同于硬件中断到应用消息的端到端测量。

## 2. 三模型可复现输入

复制 `benchmarks/models.template.json` 到未提交的本地文件，再填入三个 GGUF 的真实元数据和路径。候选角色固定为：

1. `qwen25Baseline`：官方 Qwen2.5-1.5B-Instruct Q4_K_M；模板已使用产品清单中验证过的 revision、长度与 SHA-256。
2. `qwen35Base`：Qwen3.5-0.8B Base 的经审查 GGUF 工件。
3. `qwen35PostTrained`：同尺寸 post-trained 模型的经审查 GGUF 工件。

每个候选都必须提供 `repository`、40 位 immutable `revision`、精确 `fileName`、`length`、64 位 `sha256`、`license`、`quantization`、`promptProfileVersion: 1` 和 `path`。当前没有经项目审查并固定的两个 Qwen3.5 GGUF 工件，所以模板明确保留 `REQUIRED`；这不是缺失的测试结果，也不能用分支名、下载页哈希或猜测值代替。工具会先流式计算本地文件 SHA-256 并核对长度，任何字段未填或不匹配都会在加载模型前失败。

llama.cpp 不能替换为系统安装版本。工具只运行 `.tools/llama-b9966/llama-server.exe`，并再次校验仓库固定压缩包 SHA-256、版本 `9966` 与 commit `c749cb041…`。缺少运行时时先执行：

```powershell
powershell -ExecutionPolicy Bypass -File scripts/bootstrap.ps1
```

## 3. 模型实测

```powershell
powershell -ExecutionPolicy Bypass -File scripts/benchmark.ps1 -Mode Models `
  -ModelConfig .\benchmarks\models.local.json
```

工具按顺序启动三个独立的 loopback `llama-server`，使用同一份 `benchmarks/caret-contexts.v1.json` 中英文 caret 上下文、相同 prompt profile 和固定参数：2048 context、4 个或更少 CPU 线程、temperature 0、seed 42、最多 24 token、首行且最多 64 字符。每个模型先执行一次不计分预热，然后记录：

- 每个案例从发出请求到第一个非空流式 chunk（llama-server 通常为首 token）的时延、总时延、峰值工作集、原始输出、用于盲评的单行输出和错误码；
- 汇总 p50/p95/p99、空输出数量、2 秒空闲采样 CPU；
- 固定运行时与每个模型的供应链元数据和实测哈希。

模型性能门槛来自 `PLAN.md`：总时延 p95 ≤ 2,000 ms、峰值工作集 ≤ 2.5 GiB、空闲 CPU ≤ 1%，且所有案例请求成功。首 token 分位数完整记录，但当前计划没有为它另设数值门槛。这里的模型请求时延是端到端 2 秒目标的必要条件，不代替 UIA、协调器和 overlay 串联后的发布验收。不同参考机的结果不可混合成一个分位数；发布结论应注明实际 CPU、内存和 Windows 版本。

输出目录包含：

- `model-results.json`：带候选身份的完整机器结果；
- `timings.csv`：逐案例时延和输出；
- `blind-review.csv`：只含每个案例随机化的 A/B/C 与待填写 `useful`；
- `blind-key.json`：匿名槽位到候选的映射，评审期间不要交给评分者；
- `report.json`：选择规则、性能门槛、评分状态和当前结论；
- `llama-*.log`：各 worker 的运行日志。

## 4. 盲评与选择规则

评分者只打开 `blind-review.csv`，按上下文判断插入文本是否自然、相关且无需明显改写：有用填 `1`，无用或空输出填 `0`，可在 `notes` 说明原因。所有行必须评分，且不得增删、重排候选映射字段。完成后运行：

```powershell
powershell -ExecutionPolicy Bypass -File scripts/benchmark.ps1 -Mode Report `
  -RunDirectory .\artifacts\benchmarks\models-<UTC> `
  -RatingsPath .\artifacts\benchmarks\models-<UTC>\blind-review.csv
```

工具用 `blind-key.json` 解盲并覆盖生成机器可读的 `report.json`。Qwen3.5 只有同时满足以下条件才可被选中：供应链完全校验、全部模型性能门槛通过、完整盲评有用率相对 Qwen2.5 高至少 5 个百分点。两个合格 Qwen3.5 候选有用率并列时，或任何必要输入/评分/门槛缺失时，按预注册规则保留 Qwen2.5；若 Qwen2.5 本身也未通过性能门槛，则报告 `no-eligible-model`，不会假装存在胜者。

## 5. 当前保守结论

仓库尚未固定两个可复现的 Qwen3.5 GGUF 工件，也没有提交完整盲评结果，因此不存在支持替换基线的实测证据。0.1 Beta 继续选择供应链已固定的 Qwen2.5-1.5B-Instruct Q4_K_M。这里的“继续选择”是缺少合格替代证据时的保守产品决策，不是伪称 Qwen2.5 已赢得尚未执行的三模型盲评。
