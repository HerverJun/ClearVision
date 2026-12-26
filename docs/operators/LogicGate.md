# 逻辑门 / LogicGate

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `LogicGateOperator` |
| 枚举值 (Enum) | `OperatorType.LogicGate` |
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
该算子用于布尔逻辑运算 (AND, OR, NOT, XOR, NAND, NOR)。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `布尔代数单目与双目逻辑门求值` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：原位大小写不敏感归一化 InputA/InputB 并拦截重键冲突，将布尔值、有限数值（非零为 true）以及 true/false/yes/no/on/off/整数文本归一化为布尔标量，拒绝 NaN/Infinity 及非法文本；对 NOT 单目运算忽略 InputB，其余二元门校验两路输入后执行真值表求值。
- 先校验必填输入：`InputA`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`InputB`。
- 参数解析覆盖 1 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `LogicGateCore (TryNormalizeInputPorts/TryParseParameters/TryConvertToBool/Evaluate)`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Operation` | 逻辑操作 | `enum` | AND | AND/与(AND)；OR/或(OR)；NOT/非(NOT)；XOR/异或(XOR)；NAND/与非(NAND)；NOR/或非(NOR) | Yes | 布尔逻辑门类型；选择 NOT 时仅对 InputA 取反，其余模式对 InputA 与 InputB 执行双目运算。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `InputA` | 输入 A | `Boolean` | Yes | 第一路必填逻辑输入，支持布尔、有限数值（非0为true）及 true/false/yes/no/on/off/1/0 文本。 |
| `InputB` | 输入 B | `Boolean` | No | 第二路逻辑输入；NOT 模式下忽略，AND/OR/XOR/NAND/NOR 二元运算模式下必须提供有效值。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Result` | 输出 | `Boolean` | 按所选逻辑门真值表计算得到的布尔结果。 |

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
- 组合指纹 (Generation Fingerprint)：`CAB2A949DF097C2E41E1DC9ECD92947C25CD93403C378D43FC803A7EF2745AB8`
- `type:ClearVision.Product.Infrastructure.Operators.LogicGateCore`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`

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
- 适合 (Suitable)：组合多路 OK/NG 判定输出以形成工位综合放行或报警信号。
- 适合 (Suitable)：对触发信号或状态标志执行取反（NOT）或互斥（XOR）控制。
- 不适合 (Not Suitable)：超过两路输入的批量布尔归约（需级联多个逻辑门或使用脚本算子）。
- 不适合 (Not Suitable)：整数按位掩码（Bitwise）运算。

## 已知限制 / Known Limitations
1. 除 NOT 运算外，其余五种二元逻辑操作均强制要求提供可转换为布尔值的 InputB，缺失时直接返回失败。
2. 非有限浮点数（NaN/Infinity）及普通非布尔语义字符串将触发类型校验失败。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-26 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
