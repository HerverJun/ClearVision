# 循环计数器 / CycleCounter

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `CycleCounterOperator` |
| 枚举值 (Enum) | `OperatorType.CycleCounter` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `FlowControl` |
| 分类 (Category) | 流程控制 |
| 分类顺序 (CategoryOrder) | 12 |
| 版本 (Version) | `1.0.1` |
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
该算子用于获取当前循环次数和统计信息。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `运行上下文循环计数器读写、上限门控自增与进度核算` 为主；元数据未声明更多细分时，以当前源码实现为准。
该类算子主要对上游值、集合或流程状态做判断、转换、聚合或路由，不直接改写图像像素。

## 实现策略 / Implementation Strategy
- 核心实现策略：访问当前工作流运行上下文 IVariableContext 的 64 位循环计数，按 Action 执行只读快照、清零重置或受 MaxCycles 上限门控的单步递增，并同步计算是否达限、剩余次数与百分比进度。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 参数解析覆盖 2 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `IVariableContext.CycleCount / IncrementCycleCount / ResetCycleCount`
- `OperatorBase.Get*Param(...)`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Action` | 操作 | `enum` | Read | Read/读取；Reset/重置；Increment/递增 | Yes | 读取/重置/递增 |
| `MaxCycles` | 最大循环次数 | `int` | 0 | - | Yes | 0表示无限制 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| - | - | - | - | - |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `CycleCount` | 当前次数 | `Integer` | 执行本次读取、重置或递增操作后的当前循环计数值（64 位整数）。 |
| `MaxCycles` | 最大次数 | `Integer` | 回显当前配置的最大循环次数上限（0 表示不限制上限）。 |
| `IsLimitReached` | 是否达到限制 | `Boolean` | 当 MaxCycles > 0 且当前循环次数 >= MaxCycles 时输出 true，否则输出 false。 |
| `RemainingCycles` | 剩余次数 | `Integer` | 距离达到 MaxCycles 还剩余的可循环次数；当 MaxCycles 为 0（无限制）时输出 -1。 |
| `Progress` | 进度(%) | `Float` | 当前循环进度百分比（0~100，封顶 100.0）；当 MaxCycles 为 0 时固定输出 0。 |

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
- 组合指纹 (Generation Fingerprint)：`A18BE9A0CE957CD1DBFE9C390232D99235072EB01758EB61B189307737BAA97A`
- `type:ClearVision.Product.Infrastructure.Operators.FlowTimingCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(1) |
| 典型耗时 (Typical Latency) | < 0.05 ms |
| 内存特征 (Memory Profile) | O(1) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：未发现同名算子测试入口，建议补充关键路径和边界输入验证。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 5 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：在连续循环执行的工作流中监控当前迭代轮次、批次完成进度及剩余次数。
- 适合 (Suitable)：结合条件分支在达到预设最大循环次数（IsLimitReached=true）时触发停机或批次归档。
- 不适合 (Not Suitable)：需要按任意步长（非 +1）或跨多个独立业务名称分别计数的场景（应使用变量递增算子）。
- 不适合 (Not Suitable)：跨应用重启持久保存的生产总产量计数（运行上下文生命周期绑定会话）。

## 已知限制 / Known Limitations
1. 在 Increment 模式下，若配置了 MaxCycles > 0 且当前计数已达到或超过 MaxCycles，计数器将停止继续递增并保持 IsLimitReached=true。
2. 当 MaxCycles=0（无限制）时，RemainingCycles 固定输出 -1 且 Progress 固定输出 0。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.1 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
