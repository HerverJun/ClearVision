# 触发模块 / TriggerModule

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `TriggerModuleOperator` |
| 枚举值 (Enum) | `OperatorType.TriggerModule` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `FlowControl` |
| 分类 (Category) | 流程控制 |
| 分类顺序 (CategoryOrder) | 12 |
| 版本 (Version) | `1.0.2` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:FlowControl`, `分类显示:流程控制`, `生命周期:Stable`, `算法类型:自研` |

## 算法原理 / Algorithm Principle
该算子用于生成软件、定时或外部触发信号。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于实例状态隔离的软件、定时间隔与外部电平触发状态机` 为主；元数据未声明更多细分时，以当前源码实现为准。
该类算子主要对上游值、集合或流程状态做判断、转换、聚合或路由，不直接改写图像像素。

## 实现策略 / Implementation Strategy
- 核心实现策略：按算子实例维护上次触发 UTC 时刻与累计触发计数：Software 模式每次调用恒触发；Timer 模式首次调用立即触发，后续根据 AutoRepeat 与距上次触发间隔是否达到 Interval 毫秒决定是否再次触发；ExternalSignal 模式强制校验并解析上游工业布尔信号，空闲超 30 分钟的状态自动回收。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Signal`。
- 参数解析覆盖 3 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `ExecutionStateKey 状态隔离 + UTC 时间戳间隔门控 + OperatorValueConverter.TryParseIndustrialBoolean`
- `OperatorBase.Get*Param(...)`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `TriggerMode` | 触发模式 | `enum` | Software | Software/软件触发；Timer/定时触发；ExternalSignal/外部信号 | Yes | 触发源模式：Software 每次必触发，Timer 按最小时间间隔触发，ExternalSignal 依上游 Signal 真假触发。 |
| `Interval` | 间隔（ms） | `int` | 1000 | [1, 3600000] | Yes | Timer 定时触发模式下两次有效触发之间的最小时间间隔（毫秒，范围 1~3600000）。 |
| `AutoRepeat` | 自动重复 | `bool` | true | - | Yes | Timer 模式下首次触发后是否允许周期性重复触发；设为 false 时仅在首次调用触发一次。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Signal` | 外部信号 | `Boolean` | No | 外部触发信号输入（支持布尔、1/0、OK/NG 等工业布尔值）；在 ExternalSignal 模式下为必填项。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Triggered` | 已触发 | `Boolean` | 本次节点评估是否满足当前触发模式条件并产生有效触发脉冲。 |
| `Timestamp` | 触发时间戳 | `String` | 本次节点执行评估时刻的 ISO-8601 UTC 标准时间戳字符串。 |
| `TriggerCount` | 累计触发次数 | `Integer` | 当前算子实例在会话有效期内累计判定为 Triggered=true 的总次数。 |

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
- 组合指纹 (Generation Fingerprint)：`BFA035D3A0F3A6CEA590BEB29A9A6D98E6EF05A4E7FFFEB55CFB0184F4496FD3`
- `type:ClearVision.Product.Infrastructure.Operators.FlowTimingCore`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `StateKey` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `StateScope` | `Any` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 单次评估 O(1)；每 5 分钟惰性清理过期实例状态 O(M) |
| 典型耗时 (Typical Latency) | < 0.05 ms |
| 内存特征 (Memory Profile) | O(1) 每算子实例 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 4 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：在轮询工作流中以固定最小时间间隔（Timer）节流控制采样、存图或状态上报频率。
- 适合 (Suitable)：接收上游 PLC/IO 布尔读数作为外部触发源（ExternalSignal）并累计有效触发次数与 UTC 时间戳。
- 不适合 (Not Suitable)：独立于流程调用之外主动后台唤醒工作流（本算子需在流程执行到该节点时被动评估触发状态，不自带后台定时线程）。
- 不适合 (Not Suitable)：未触发时自动短路跳过下游（需配合条件分支消费 Triggered 端口实现跳过）。

## 已知限制 / Known Limitations
1. ExternalSignal 模式下必须连接并提供可解析为工业布尔值的 Signal 输入，否则直接返回执行失败。
2. 输出 Triggered=false 时算子本身仍返回 Success，下游若需阻断执行必须显式根据 Triggered 信号做分支判断。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
5. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.2 | 2026-12-23 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
