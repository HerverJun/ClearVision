# 计时统计 / TimerStatistics

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `TimerStatisticsOperator` |
| 枚举值 (Enum) | `OperatorType.TimerStatistics` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `DataProcessing` |
| 分类 (Category) | 数据处理 |
| 分类顺序 (CategoryOrder) | 11 |
| 版本 (Version) | `1.1.0` |
| 生命周期 (Lifecycle) | 稳定 `Stable` |
| 生命周期说明 (Lifecycle Note) | - |
| 默认隐藏 (Default Hidden) | No |
| AI 默认推荐 (Default AI Recommendation) | Yes |
| AI 必须披露状态 (Requires Disclosure) | No |
| Execution | `Implemented` |
| AlgorithmQuality | `Unknown` |
| ProductionReadiness | `Unknown` |
| FieldValidation | `NotValidated` |
| Quality Evidence Refs |  |
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:DataProcessing`, `分类显示:数据处理`, `生命周期:Stable`, `算法类型:自研` |

## 算法原理 / Algorithm Principle
该算子用于统计耗时和周期时间。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于 Stopwatch、Neumaier 补偿累加与实例状态隔离的触发周期计时统计` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：前置严格执行 Trigger 端口原位大小写归一化与重键冲突拦截，拒绝非有限浮点 Trigger 与非法/越界参数（零静默夹紧）；按 ExecutionStateKey 隔离维护独立 Stopwatch 状态机，Cumulative 模式使用 Neumaier 补偿求和累加总耗时与平均节拍（CT）并校验输出有限性，TTL 清理采用无锁原子时间戳快照 + 单条目锁双检 + 条件 TryRemove。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Trigger`。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `TimerStatisticsCore / TimerStatisticsStore / System.Diagnostics.Stopwatch / ExecutionStateKey`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Mode` | 模式 | `enum` | SingleShot | SingleShot/单次间隔；Cumulative/累计统计 | Yes | 计时统计模式：SingleShot 仅输出相邻两次触发间隔，Cumulative 持续累加总耗时与平均节拍。 |
| `ResetInterval` | 重置间隔 | `int` | 0 | [0, 1000000] | Yes | Cumulative 模式下的自动清零周期次数（0~1000000）；填 0 表示不自动清零，达到设定次数当帧输出后归零。 |
| `StateTtlMinutes` | 状态保留时间（分钟） | `int` | 120 | [0, 10080] | Yes | 计时器内存状态的空闲保留时长（分钟，0~10080），超时未访问的其他实例状态将被自动清理。 |
| `Reset` | 重置历史 | `bool` | false | - | Yes | 为 true 时立即移除当前节点的计时器历史状态并输出全零统计结果。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Trigger` | 触发信号 | `Any` | No | 可选上游触发数据；连接后确保算子按数据流顺序触发，并将原值透传至输出字典 Trigger 键。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `ElapsedMs` | 单次间隔(ms) | `Float` | 距该节点上一次触发所经过的时间间隔（毫秒）；首次触发或重置当次输出 0。 |
| `TotalMs` | 累计耗时(ms) | `Float` | Cumulative 模式下累计的总间隔毫秒数；SingleShot 模式下等于本次 ElapsedMs。 |
| `AverageMs` | 平均间隔(ms) | `Float` | Cumulative 模式下累计总耗时除以触发次数的平均周期（毫秒）；SingleShot 模式下等于 ElapsedMs。 |
| `Count` | 触发次数 | `Integer` | Cumulative 模式下的当前周期累计触发次数（含首次启动帧）；SingleShot 模式下恒为 1，重置当次为 0。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`F7AED71408E1EC96C8987082FD3FC7AE24563829F6FB265A423BEB24E2A8CB36`
- `source:ClearVision.Product/src/ClearVision.Product.Core/Services/ExecutionAuthorityContext.cs`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`
- `type:ClearVision.Product.Infrastructure.Operators.StatisticsCore`
- `type:ClearVision.Product.Infrastructure.Operators.TimerStatisticsCore`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Diagnostics` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `ResetApplied` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `StateKey` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `StateScope` | `Any` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 单次计时 O(1)；附带惰性扫描过期实例状态 O(M) |
| 典型耗时 (Typical Latency) | < 0.05 ms |
| 内存特征 (Memory Profile) | O(1) 每算子实例 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 4 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：在线测量工作流相邻两次循环触发之间的产线节拍时间（Cycle Time）与平均吞吐耗时。
- 适合 (Suitable)：按固定批次间隔（ResetInterval）统计阶段性总耗时与平均间隔。
- 不适合 (Not Suitable)：测量单个算子内部执行耗时（本算子测量的是该节点前后两次被调用的时间差，首次调用恒为 0）。
- 不适合 (Not Suitable)：需要持久化跨会话节拍日志的审计归档。

## 已知限制 / Known Limitations
1. 首次执行（或 Reset=true 清空状态后的首次执行）因尚无前序参考时刻，ElapsedMs 固定输出 0。
2. 当 Reset=true 时本次执行直接移除状态并返回全 0 计数，需恢复为 false 后才重新开始计时。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
5. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-23 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
