# 变量写入 / VariableWrite

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `VariableWriteOperator` |
| 枚举值 (Enum) | `OperatorType.VariableWrite` |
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
该算子用于写入单次运行变量或项目全局变量。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `带上游状态门控的多作用域变量转换与受控写入` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：先评估可选的上游状态门控字段（RequireInputStatus），若未放行则跳过写入或报错；放行后按 InputFieldName 路径、Value 端口、同名输入键或 StaticValue 解析待写值，经可选项目表达式求值与目标类型转换后写入运行上下文或项目变量会话。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Value`。
- 参数解析覆盖 12 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `EvaluateInputStatusGate + ProjectVariableValueTransform + IVariableContext.SetValue / IProjectVariableSession.SetValue`
- `OperatorBase.Get*Param(...)`
- `JsonDocument.Parse`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Scope` | 作用域 | `enum` | Run | Run/单次运行；Project/项目全局 | Yes | 目标变量所属作用域：Run 写入当次流程内存上下文，Project 写入项目级全局会话并递增版本号。 |
| `VariableId` | 变量ID | `string` | "" | - | Yes | Project 作用域变量的稳定 ID |
| `VariableName` | 变量名 | `string` | "" | - | Yes | 要写入的变量名称 |
| `DataType` | 数据类型 | `enum` | String | String/字符串；Int/整数；Double/浮点数；Bool/布尔值；Object/对象 | Yes | Run 作用域与静态值的目标转换类型（Project 作用域实际按变量定义类型转换，且不支持 Object）。 |
| `UseInputValue` | 使用输入值 | `bool` | true | - | Yes | 优先使用上游输入值，否则使用静态值 |
| `StaticValue` | 静态值 | `string` | 0 | - | Yes | 没有上游输入时使用的值 |
| `ConversionMode` | 转换模式 | `enum` | Exact | Exact/精确转换；Round/四舍五入；Floor/向下取整；Ceiling/向上取整；Truncate/截断 | Yes | 写入整数类型变量时的浮点小数舍入转换策略；Exact 模式拒绝带小数部分的数值。 |
| `Expression` | 表达式 | `string` | "" | - | Yes | 项目变量写入前可选执行的受控转换表达式，使用 value 引用待写入的原始输入值。 |
| `InputFieldName` | 输入字段名 | `string` | "" | - | Yes | 可选上游字段路径，用于从输入字典中提取嵌套子字段写入，例如 ParsedFields.score。 |
| `RequireInputStatus` | 要求输入状态 | `bool` | false | - | Yes | 启用后，仅当配置的上游状态字段值为 true、OK、PASS 或非零数值时才执行写入。 |
| `InputStatusFieldName` | 输入状态字段名 | `string` | Status | - | Yes | 启用状态门控时要检查的上游状态字段路径，例如 Status 或 ResponseAccepted。 |
| `FailOnInputStatusFalse` | 输入状态为否时失败 | `bool` | false | - | Yes | 启用状态门控后，若上游状态为 false、无法解析或字段缺失则直接返回算子失败，而非仅跳过写入。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Value` | 值 | `Any` | No | 待写入变量的上游输入数据；未配置 InputFieldName 且启用 UseInputValue 时优先读取该端口。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `VariableName` | 变量名 | `String` | 目标写入变量的名称。 |
| `Value` | 写入的值 | `Any` | 类型转换与可选表达式计算后实际写入变量的值；当门控跳过写入时为空字符串。 |
| `CycleCount` | 循环计数 | `Integer` | 当前工作流运行上下文的循环执行计数值。 |
| `VariableId` | 变量ID | `String` | Project 作用域下目标变量的 GUID 标识符（Run 作用域下为空字符串）。 |
| `ValueType` | 值类型 | `String` | 实际写入目标变量的数据类型名称。 |
| `Version` | 版本 | `Integer` | Project 作用域写入成功后的最新快照版本号（跳过写入或 Run 作用域下为 0）。 |
| `UpdatedAtUtc` | 更新时间(UTC) | `String` | Project 作用域写入成功后的 ISO-8601 UTC 更新时间戳（跳过写入或 Run 作用域下为空）。 |
| `UpdatedBy` | 更新来源 | `String` | 本次写入记录的更新来源标识（VariableWrite 或 Run；跳过写入时为空）。 |
| `WriteSkipped` | 已跳过写入 | `Boolean` | 因 RequireInputStatus 状态门控未通过且未启用失败中断而跳过本次写入时输出 true。 |
| `SkipReason` | 跳过原因 | `String` | 跳过写入时的具体门控拦截原因说明；正常写入成功时为空字符串。 |
| `InputStatusValue` | 输入状态值 | `String` | 启用 RequireInputStatus 时实际读取到的上游状态字段格式化文本值。 |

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
- 组合指纹 (Generation Fingerprint)：`D8ACA086F43CF67321553A8DD6CC73C6F65E36314299CE5179E7D49DF4B47CCB`
- `type:ClearVision.Product.Infrastructure.Operators.VariableOperatorCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(D)，D 为上游字段路径层级深度（无路径时 O(1)） |
| 典型耗时 (Typical Latency) | < 0.1 ms |
| 内存特征 (Memory Profile) | O(1) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：未发现同名算子测试入口，建议补充关键路径和边界输入验证。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 10 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：将检测测量值、通信解析字段或配方状态写回单次运行变量或跨周期项目全局变量。
- 适合 (Suitable)：配合 RequireInputStatus 仅当通信解析成功（如 ResponseAccepted=true）或检测 OK 时才安全更新全局变量。
- 不适合 (Not Suitable)：高并发多线程无序争用同一变量的复杂累加（数值自增应优先使用变量递增算子的 IncrementAtomic）。
- 不适合 (Not Suitable)：向 Project 作用域写入 Object 任意复杂引用对象。

## 已知限制 / Known Limitations
1. 启用 UseInputValue 且显式配置了 InputFieldName 时，若上游输入中找不到该路径会直接报错而不会回退到 StaticValue。
2. Exact 整数转换模式下拒绝写入含非零小数部分的浮点值。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
