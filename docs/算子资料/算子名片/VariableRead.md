# 变量读取 / VariableRead

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `VariableReadOperator` |
| 枚举值 (Enum) | `OperatorType.VariableRead` |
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
该算子用于从单次运行变量或项目全局变量读取值。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多作用域变量快照读取、嵌套字段寻址与受控类型转换` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：从单次运行上下文或项目全局变量会话读取快照（支持按 GUID VariableId 或名称寻址），可选通过点号路径提取字典/JSON/对象子字段或对项目变量求值受控表达式，并按指定舍入转换策略强类型化输出及附带版本审计元数据。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 参数解析覆盖 10 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `IVariableContext / IProjectVariableSession.TryGetSnapshot + ProjectVariableValueTransform`
- `OperatorBase.Get*Param(...)`
- `JsonDocument.Parse`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Scope` | 作用域 | `enum` | Run | Run/单次运行；Project/项目全局 | Yes | 读取变量所在的作用域：Run 为单次流程运行临时变量，Project 为项目级受控全局变量。 |
| `VariableId` | 变量ID | `string` | "" | - | Yes | Project 作用域变量的稳定 ID |
| `VariableName` | 变量名 | `string` | "" | - | Yes | 要读取的变量名称 |
| `DefaultValue` | 默认值 | `string` | 0 | - | Yes | 变量不存在时的默认值 |
| `DataType` | 数据类型 | `enum` | String | String/字符串；Int/整数；Double/浮点数；Bool/布尔值；Object/对象 | Yes | 输出端口 Value 的目标数据类型；其中 Object 类型仅支持 Run 单次运行作用域。 |
| `OutputFieldName` | 输出字段名 | `string` | "" | - | Yes | 可选字段路径，用于从变量原始值中读取子字段，例如 ParsedFields.Score。 |
| `FailOnMissingOutputField` | 输出字段缺失时失败 | `bool` | true | - | Yes | 启用后，当配置的 OutputFieldName 路径缺失时直接报错失败，而不是回退为完整变量值。 |
| `ConversionMode` | 转换模式 | `enum` | Exact | Exact/精确转换；Round/四舍五入；Floor/向下取整；Ceiling/向上取整；Truncate/截断 | Yes | 读取并转换为整数（Int）时的数值舍入策略；Exact 模式拒绝任何含小数部分的浮点输入。 |
| `Expression` | 表达式 | `string` | "" | - | Yes | 项目变量读取后可选执行的受控表达式（未配置 OutputFieldName 时生效），使用 value 表示当前变量值。 |
| `FailOnMissingVariable` | 变量缺失时失败 | `bool` | false | - | Yes | 启用后，当运行变量不存在或项目变量尚无快照时直接返回失败，而不是回退返回 DefaultValue。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| - | - | - | - | - |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Value` | 值 | `Any` | 经可选子字段提取、表达式求值及目标 DataType 类型转换后的最终读取值。 |
| `RawValue` | 原始值 | `Any` | 未经子字段裁剪与目标类型转换的变量原始存储值；变量不存在时为 DefaultValue。 |
| `Exists` | 是否存在 | `Boolean` | 目标变量在当前运行上下文或项目变量快照中是否已存在有效值。 |
| `CycleCount` | 循环计数 | `Integer` | 当前工作流运行上下文的循环执行计数值。 |
| `VariableId` | 变量ID | `String` | Project 作用域下命中变量的规范化 GUID 标识符；Run 作用域下为空字符串。 |
| `ValueType` | 值类型 | `String` | Project 作用域下变量定义的强类型名称，Run 作用域下为当前请求的 DataType。 |
| `Version` | 版本 | `Integer` | Project 作用域下当前变量快照的递增版本号（不存在或 Run 作用域下为 0）。 |
| `UpdatedAtUtc` | 更新时间(UTC) | `String` | Project 作用域下变量快照最近一次更新的 ISO-8601 UTC 时间戳（Run 作用域下为空）。 |
| `UpdatedBy` | 更新来源 | `String` | 变量最近一次更新的来源标识（Project 快照更新者枚举名，或 Run）。 |
| `ReadSource` | 读取来源 | `String` | 本次输出值的实际读取来源标识（如 RunVariable、ProjectVariable、*Field 或 DefaultValue）。 |
| `OutputFieldName` | 输出字段名 | `String` | 回显本次读取所配置的 OutputFieldName 子字段提取路径。 |
| `OutputFieldFound` | 输出字段已找到 | `Boolean` | 配置了 OutputFieldName 时是否成功在原始值中定位并提取到目标子字段。 |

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
- 组合指纹 (Generation Fingerprint)：`A02C5DF6239016CDDF0ABFC786BAC956361788816D8D5A92C7CE13FEB8FE2222`
- `type:ClearVision.Product.Infrastructure.Operators.VariableOperatorCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(D)，D 为可选 OutputFieldName 字段路径深度（无路径时 O(1)） |
| 典型耗时 (Typical Latency) | < 0.1 ms |
| 内存特征 (Memory Profile) | O(1) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：未发现同名算子测试入口，建议补充关键路径和边界输入验证。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 9 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：读取跨分支共享的运行态变量或跨周期持久化的项目全局配方参数、标定补偿值与计数快照。
- 适合 (Suitable)：从存储为 JSON 或字典对象的运行变量中按点号路径直接提取子字段并执行整数舍入转换。
- 不适合 (Not Suitable)：在 Project 作用域下读取 Object/Any 复杂引用对象（项目全局变量仅支持基础标量类型）。
- 不适合 (Not Suitable)：同时对同一个项目变量启用 OutputFieldName 子字段提取与 Expression 受控表达式求值（配置子字段路径时跳过表达式）。

## 已知限制 / Known Limitations
1. 当整数转换模式为 Exact 时，带小数部分的数值将拒绝隐式截断并直接报错，需显式选择 Round/Floor/Ceiling/Truncate。
2. Object 数据类型仅允许在 Run 作用域下使用，在 Project 作用域下校验不通过。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
