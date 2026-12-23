# JSON 提取器 / JsonExtractor

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `JsonExtractorOperator` |
| 枚举值 (Enum) | `OperatorType.JsonExtractor` |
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
该算子用于按 JSONPath 从字符串中提取字段。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于 JsonNode 的轻量级路径寻址与严格类型转换提取` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：原位归一化 Json 端口并拦截大小写冲突，校验 JSONPath 语法（支持 $ 根节点、点号层级、引号转义属性名及非负整数数组下标），使用 JsonNode.Parse 解析 JSON 报文后导航并严格转换输出类型（禁用 AllowThousands，拒绝 NaN/Infinity 与 bool 转数值）。
- 先校验必填输入：`Json`；缺失时通常返回失败结果。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `JsonExtractorCore（端口大小写归一化 + 严格 JSONPath 解析 + InvariantCulture 类型转换）+ JsonNode.Parse`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `JsonPath` | JSON路径 | `string` | $.data | - | Yes | 目标字段提取路径，支持 $ 根节点、点号属性层级、引号属性名（$['a.b']）与非负整数数组索引（如 $.data.items[0].score）。 |
| `OutputType` | 输出类型 | `string` | Any | - | Yes | 提取结果的目标转换类型，支持 Any、String、Float、Double、Integer/Int、Boolean/Bool。 |
| `DefaultValue` | 默认值 | `string` | "" | - | Yes | 当目标路径不存在且 Required 为 false 时使用的回退文本值，会同步按 OutputType 执行类型转换。 |
| `Required` | 是否必需 | `bool` | false | - | Yes | 为 true 时若指定 JSONPath 未找到对应节点或节点为 null，算子直接返回失败而非回退默认值。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Json` | JSON字符串 | `String` | Yes | 待解析的合法 JSON 格式文本输入，不能为空或纯空白字符串。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Value` | 提取值 | `Any` | 按 OutputType 转换后的提取结果；路径未命中且非必需时输出转换后的默认值。 |
| `IsSuccess` | 是否命中路径 | `Boolean` | JSONPath 对应节点存在且非 null 时为 true；未命中回退默认值时为 false。 |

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
- 组合指纹 (Generation Fingerprint)：`3692A5E14F6D3AB7306F81C8D9E362A509D640AFD9FAB480F91255BC2D959947`
- `type:ClearVision.Product.Infrastructure.Operators.JsonExtractorCore`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(L + D)，L 为 JSON 文本长度，D 为路径层级深度 |
| 典型耗时 (Typical Latency) | < 0.3 ms（常规千字节级报文） |
| 内存特征 (Memory Profile) | O(L) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：未发现同名算子测试入口，建议补充关键路径和边界输入验证。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 11 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：从 HTTP 接口响应、MES 报文或 TCP JSON 负载中提取指定业务字段。
- 适合 (Suitable)：将提取出的 JSON 节点直接强类型化为 Float/Double/Integer/Boolean 供下游判定。
- 不适合 (Not Suitable)：包含通配符（*）、递归下降（..）或谓词过滤表达式（?[...]）的复杂标准 JSONPath 查询。
- 不适合 (Not Suitable)：超大流式 JSON 文件的零拷贝增量解析。

## 已知限制 / Known Limitations
1. 不支持通配符、递归下降及过滤表达式。
2. 当路径未命中且 Required=false 时，DefaultValue 也必须能合法转换为所配置的 OutputType，否则仍会返回失败。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-23 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
