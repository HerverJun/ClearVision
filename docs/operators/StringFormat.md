# 字符串格式化 / StringFormat

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `StringFormatOperator` |
| 枚举值 (Enum) | `OperatorType.StringFormat` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `DataProcessing` |
| 分类 (Category) | 数据处理 |
| 分类顺序 (CategoryOrder) | 11 |
| 版本 (Version) | `1.2.0` |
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
该算子用于按模板生成字符串（支持 4 路输入与数值格式符）。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `占位符模板替换（含标准格式符）、多参数分隔拼接与本地日期时间格式化` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：仅对声明端口 Arg1~Arg4 执行大小写不敏感原位归一化与重键冲突拦截（保留未声明的框架注入参数且绝不混入输出）；按不变文化 Mode 分派 Template 占位符单次扫描替换（支持 {0:F3}、{Arg2:0.00} 等 IFormattable 标准数字格式说明符）、Join 分隔拼接与 Date 当前本地时间格式化，捕获非法格式说明符或 DateFormat 并返回 Failure。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Arg1`、`Arg2`、`Arg3`、`Arg4`。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `StringFormatCore（4路声明端口原位归一化 + InvariantCulture 标准格式说明符 + 共享参数校验）`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Mode` | 格式模式 | `enum` | Template | Template/模板；Join/拼接；Date/日期时间 | Yes | 文本生成方式：按占位符模板替换、按分隔符拼接有效输入参数或输出当前本地日期时间。 |
| `Template` | 模板 | `string` | Result is {0} and {1} | - | Yes | 模板模式下的目标文本模板，支持 {0}~{3}、{Arg1}~{Arg4} 占位符及标准格式说明符（如 {0:F3}、{1:0.00}）；留空时直接无缝拼接有效输入。 |
| `Separator` | 分隔符 | `string` | "" | - | Yes | 拼接（Join）模式下插入在已提供输入参数之间的连接字符串。 |
| `DateFormat` | 日期格式 | `string` | yyyy-MM-dd HH:mm:ss | - | Yes | 日期时间（Date）模式下的 .NET 标准或自定义日期时间格式串（基于本机当前时间 DateTime.Now，按不变文化格式化）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Arg1` | 参数 1 | `Any` | No | 第一路可选输入参数，在模板模式中映射至 {0} 与 {Arg1}（支持 {0:F3} 格式符），在拼接模式中作为第 1 项。 |
| `Arg2` | 参数 2 | `Any` | No | 第二路可选输入参数，在模板模式中映射至 {1} 与 {Arg2}（支持 {1:0.00} 格式符），在拼接模式中作为第 2 项。 |
| `Arg3` | 参数 3 | `Any` | No | 第三路可选输入参数，在模板模式中映射至 {2} 与 {Arg3}（支持 {2:F3} 格式符），在拼接模式中作为第 3 项。 |
| `Arg4` | 参数 4 | `Any` | No | 第四路可选输入参数，在模板模式中映射至 {3} 与 {Arg4}（支持 {3:F3} 格式符），在拼接模式中作为第 4 项。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Result` | 结果 | `String` | 格式化或拼接生成的目标字符串。 |
| `Length` | 结果长度 | `Integer` | 生成结果字符串的字符长度（Result.Length）。 |
| `IsEmpty` | 结果为空 | `Boolean` | 生成结果字符串长度为 0 时输出 true，否则输出 false。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `DateFormat` | metadata; - | visible: -; hidden: ALL(Mode != Date) | enabled: -; disabled: ALL(Mode != Date) | ALL(Mode != Date) | - | - | `STRING_FORMAT_DATE_MODE_ONLY` |
| `Separator` | metadata; - | visible: -; hidden: ALL(Mode != Join) | enabled: -; disabled: ALL(Mode != Join) | ALL(Mode != Join) | - | - | `STRING_FORMAT_JOIN_MODE_ONLY` |
| `Template` | metadata; - | visible: -; hidden: ALL(Mode != Template) | enabled: -; disabled: ALL(Mode != Template) | ALL(Mode != Template) | - | - | `STRING_FORMAT_TEMPLATE_MODE_ONLY` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`005FB82B81460D2CDC2CC7844B841DFF8251C2ED255115D0A87CAA9F8F41044B`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`
- `type:ClearVision.Product.Infrastructure.Operators.StringFormatCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(L)，L 为模板及输入字符串总长度 |
| 典型耗时 (Typical Latency) | < 0.05 ms |
| 内存特征 (Memory Profile) | O(L) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：未发现同名算子测试入口，建议补充关键路径和边界输入验证。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 4 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：拼装通信发送报文、条码比对文本、日志摘要或带时间戳的归档文件名。
- 适合 (Suitable)：将最多四路检测结果按指定分隔符或高精度数值模板（如 {0:F3}）合成为单条结果文本。
- 不适合 (Not Suitable)：需要 6D 机器人坐标安全失败报文与 Seq 透传防复用（请改用 RobotPoseFormat 算子）。
- 不适合 (Not Suitable)：需要 UTC 标准时间而非本机时区时间（DateTime.Now）的跨时区审计时间戳。

## 已知限制 / Known Limitations
1. Template 模式仅支持最多四路声明端口（Arg1~Arg4 / {0}~{3}）；未连线端口对应的占位符会保留原样。
2. 当 inputs 字典本身为 null 时（无任何上游输入上下文）算子将返回执行失败。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.2.0 | 2026-12-31 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
