# 变量递增 / VariableIncrement

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `VariableIncrementOperator` |
| 枚举值 (Enum) | `OperatorType.VariableIncrement` |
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
该算子用于递增单次运行变量或项目全局 Int64 变量。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `单次运行与项目全局 Int64 计数器原子递增及阈值重置` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：按 Scope 路由至单次运行变量表或项目全局变量会话（要求变量类型为 Int64），在递增前检查当前值是否触发大于/小于/等于阈值重置条件：触发时置为 ResetValue + Delta，否则原子累加 Delta。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 参数解析覆盖 7 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `IVariableContext.Increment / IProjectVariableSession.IncrementAtomic`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Scope` | 作用域 | `enum` | Run | Run/单次运行；Project/项目全局 | Yes | 计数器所属生命周期作用域：Run 仅在当前执行上下文有效，Project 跨运行周期在项目级会话中原子持久更新。 |
| `VariableId` | 变量ID | `string` | "" | - | Yes | Project 作用域变量的稳定 ID |
| `VariableName` | 变量名 | `string` | counter | - | Yes | 计数器变量名称 |
| `Delta` | 增量 | `int` | 1 | - | Yes | 每次递增的值，可为负数 |
| `ResetCondition` | 重置条件 | `enum` | None | None/不重置；GreaterThan/大于阈值；LessThan/小于阈值；Equal/等于阈值 | Yes | 满足条件时重置计数器 |
| `ResetThreshold` | 重置阈值 | `int` | 100 | - | Yes | 触发计数器重置的比较阈值；在非 None 重置条件下与递增前的当前值进行比较。 |
| `ResetValue` | 重置后值 | `int` | 0 | - | Yes | 重置后的起始值 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| - | - | - | - | - |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `VariableName` | 变量名 | `String` | 实际执行递增操作的目标变量名称。 |
| `PreviousValue` | 前值 | `Integer` | 本次递增或重置发生之前的变量原始 64 位整数值（未初始化运行变量默认为 0）。 |
| `NewValue` | 新值 | `Integer` | 本次递增或触发重置并加上增量后写入的 64 位整数新值。 |
| `Delta` | 增量 | `Integer` | 本次实际应用的步进增量值（正数递增，负数递减）。 |
| `WasReset` | 是否已重置 | `Boolean` | 本次递增前旧值是否命中了 ResetCondition 阈值条件并触发了重置。 |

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
- 组合指纹 (Generation Fingerprint)：`AC4DE5FA03E22E71BAE76B7C2F1D840A9ABB72C549D7E30101CD7D01870485C6`
- `type:ClearVision.Product.Infrastructure.Operators.VariableOperatorCore`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `CycleCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |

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
- 执行失败契约：源码中发现 7 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：统计产线累计检测件数、OK/NG 分类计数或连续 NG 报警计数。
- 适合 (Suitable)：配合重置阈值构建按批次容量自动回卷的循环序号发生器。
- 不适合 (Not Suitable)：浮点型累加器（本算子仅支持 64 位整数步进与阈值比较）。
- 不适合 (Not Suitable)：对非 Int64 类型的项目全局变量执行自增操作。

## 已知限制 / Known Limitations
1. 触发重置条件时，当次输出的新值 NewValue 为 ResetValue + Delta（而非单纯等于 ResetValue）。
2. Project 作用域必须在有效的项目变量执行会话中运行，且目标变量需预先定义为 Int64 类型。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-26 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
