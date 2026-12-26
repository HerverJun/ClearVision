# 类型转换 / TypeConvert

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `TypeConvertOperator` |
| 枚举值 (Enum) | `OperatorType.TypeConvert` |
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
该算子用于在字符串、浮点、整数、布尔等类型之间转换输入数据。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多目标基础标量类型安全转换与格式化` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：仅对声明端口 Input 执行大小写不敏感原位归一化与重键冲突拦截；对非空输入同步计算不变文化字符串（捕获非法格式串并返回 Failure）、单精度浮点、32 位整数及工业布尔值四路结果，严格拦截 NaN/Infinity 及目标数值溢出，并根据 TargetType 输出主端口 Output。
- 先校验必填输入：`Input`；缺失时通常返回失败结果。
- 参数解析覆盖 2 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `TypeConvertCore（IFormattable.ToString(InvariantCulture) + NumberStyles.Float/Integer TryParse + 非有限/溢出拦截 + OperatorValueConverter.TryParseIndustrialBooleanString）`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `TargetType` | 目标类型 | `enum` | String | String/字符串；Float/浮点数；Integer/整数；Boolean/布尔值 | Yes | 决定主输出端口 Output 返回的目标数据类型（不影响 AsString/AsFloat 等派生端口同步输出）。 |
| `Format` | 格式 | `string` | "" | - | Yes | 转换为字符串时可选的 .NET 格式说明符（如 F2、0000、X4）；格式无效时返回失败。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Input` | 输入值 | `Any` | Yes | 待转换的任意非 null 输入值（支持数值、布尔、字符串或实现 IFormattable 的对象）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Output` | 转换输出 | `Any` | 按 TargetType 参数选定的目标类型主转换结果。 |
| `AsString` | 字符串值 | `String` | 输入值转换后的字符串结果；配置了有效 Format 且输入实现 IFormattable 时按不变文化格式化，非法格式串返回失败。 |
| `AsFloat` | 浮点数值 | `Float` | 输入值转换后的单精度浮点数（true 转 1，false 或无法解析的普通文本回退为 0；非有限数或溢出返回失败）。 |
| `AsInteger` | 整数值 | `Integer` | 输入值截断或解析后的 32 位整数（浮点数向零截断，无法解析的普通文本回退为 0；非有限数或溢出返回失败）。 |
| `AsBoolean` | 布尔值 | `Boolean` | 输入值转换后的布尔值（非零数值、true/OK/PASS 及其他非空非假值字符串为 true）。 |
| `OriginalType` | 原始类型 | `String` | 输入对象转换前的原始 .NET 运行时类型短名称（GetType().Name）。 |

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
- 组合指纹 (Generation Fingerprint)：`6FA6502C6CDA587D9061C54A6F232D2FAC4A7FA2E8C72084EB573DC2CB892144`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorValueConverter`
- `type:ClearVision.Product.Infrastructure.Operators.TypeConvertCore`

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
- 执行失败契约：源码中发现 4 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：在弱类型通信报文、JSON 提取值与下游强类型数值或布尔端口之间做桥接转换。
- 适合 (Suitable)：一次性获取同一输入值的字符串、浮点、整型与布尔表示以及原始 CLR 类型名。
- 不适合 (Not Suitable)：要求普通非数值文本在转换数值时也严格报错中断的高精度计量门控（应使用变量读取/写入的 Exact 模式）。
- 不适合 (Not Suitable)：数组、字典或图像等复合结构对象的序列化反序列化。

## 已知限制 / Known Limitations
1. 无法解析为数值且非 NaN/Infinity 的普通文本在 AsFloat 与 AsInteger 上会静默回退为 0，不会触发算子执行失败。
2. 当 TargetType 不是 Float/Integer 时，无关派生数值端口若仅因超出 float/Int32 范围溢出（非 NaN/Infinity）会安全回退为 0；非有限数（NaN/Infinity）在任意模式下均会返回失败。
3. 非空且不属于标准工业假值（false/0/NG/FAIL/NO/OFF）的普通未知字符串在 AsBoolean 上会被判定为 true。
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-26 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
