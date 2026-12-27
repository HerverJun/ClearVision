# 条件分支 / ConditionalBranch

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ConditionalBranchOperator` |
| 枚举值 (Enum) | `OperatorType.ConditionalBranch` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `FlowControl` |
| 分类 (Category) | 流程控制 |
| 分类顺序 (CategoryOrder) | 12 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:FlowControl`, `分类显示:流程控制`, `生命周期:Stable`, `算法类型:自研` |

## 算法原理 / Algorithm Principle
该算子用于根据数值/字符串/布尔条件执行 True/False 两路分支，常用于 OK/NG 判定路由。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多模态字段路径寻址与二路互斥分支短路路由` 为主；元数据未声明更多细分时，以当前源码实现为准。
该类算子主要对上游值、集合或流程状态做判断、转换、聚合或路由，不直接改写图像像素。

## 实现策略 / Implementation Strategy
- 核心实现策略：支持从输入对象、字典或 JSON 中按点号与数组下标路径提取实际值与动态比较值，针对数值容差、区间、分隔列表、子串、正则、工业布尔及空值执行求值，并将原始输入引用安全地透传至命中的 True 或 False 分支（另一侧置 null 以驱动下游短路跳过）。
- 先校验必填输入：`Value`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Compare`。
- 参数解析覆盖 12 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `TryResolveFieldPath 点号/下标寻址 + EvaluateCondition 19 类谓词求值 + True/False 互斥输出`
- `JsonDocument.Parse`
- `OperatorScalarInputHelper.UnwrapJsonScalar`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Condition` | 条件 | `enum` | GreaterThan | GreaterThan/大于；GreaterThanOrEqual/大于等于；LessThan/小于；LessThanOrEqual/小于等于；Equal/等于；NotEqual/不等于；InRange/范围内；Between/介于；NotInRange/范围外；InList/列表内；NotInList/列表外；Contains/包含；StartsWith/开头是；EndsWith/结尾是；Matches/正则匹配；IsTrue/为真/OK；IsFalse/为假/NG；IsEmpty/为空；IsNotEmpty/非空 | Yes | 分支路由判定条件，涵盖数值大小与区间、集合归属、字符串前后缀/包含/正则以及布尔/空值检查。 |
| `CompareValue` | 比较值 | `string` | 0 | - | Yes | 未连线动态 Compare 端口时使用的静态基准值、正则模式、分隔列表或形如 min~max 的区间文本。 |
| `CompareListDelimiter` | 比较列表分隔符 | `string` | , | - | Yes | 列表条件使用的主分隔符。 |
| `CompareListDelimiters` | 附加比较列表分隔符 | `string` | "" | - | Yes | 列表条件使用的附加分隔符，多个值用 \| 分隔。 |
| `FieldName` | 字段名 | `string` | "" | - | Yes | 可选的实际值提取路径（如 Score 或 Items[0].Label），用于从复合 Value 输入中定位待比较子字段。 |
| `CompareFieldName` | 比较字段名 | `string` | "" | - | Yes | 从 Compare 输入或当前 Value 中读取比较值的字段路径。 |
| `FailOnMissingField` | 字段缺失时失败 | `bool` | false | - | Yes | 启用后，FieldName 字段缺失时执行失败。 |
| `FailOnEvaluationError` | 判定错误时失败 | `bool` | false | - | Yes | 启用后，条件计算错误时执行失败。 |
| `NumericTolerance` | 数值容差 | `double` | 0 | >= 0 | Yes | 数值比较允许的绝对误差。 |
| `IgnoreCase` | 忽略大小写 | `bool` | false | - | Yes | 启用后，字符串比较和正则匹配忽略大小写。 |
| `RangeMin` | 范围下限 | `double` | 0 | - | Yes | 范围判断的默认下限。 |
| `RangeMax` | 范围上限 | `double` | 1 | - | Yes | 范围判断的默认上限。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Value` | 判断值 | `Any` | Yes | 待判定的上游主输入数据（标量、字典、JSON、对象或图像），判定完成后将原值透传至命中的分支端口。 |
| `Compare` | 比较值 | `Any` | No | 可选的动态比较基准输入；连线且非 null 时优先于静态参数 CompareValue。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `True` | True分支 | `Any` | 条件判定为 true 时透传原始 Value（图像自动增加引用计数）；条件为 false 时置为 null。 |
| `False` | False分支 | `Any` | 条件判定为 false（或求值失败且未启用报错中断）时透传原始 Value；条件为 true 时置为 null。 |
| `EvaluationSuccess` | 判定成功 | `Boolean` | 条件表达式本身是否无类型或语法错误地完成了有效求值。 |
| `EvaluationError` | 判定错误 | `String` | 条件求值发生类型不兼容或正则错误时的诊断文本；正常求值时为空字符串。 |
| `ActualSource` | 实际值来源 | `String` | 本次参与比较的实际值来源标识（Value、Field 或字段未命中回退时的 ValueFallback）。 |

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
- 组合指纹 (Generation Fingerprint)：`D5384E23648E22C4B28426CAC05F56FE438E6A76DDEC7E8154641164A5F1D454`
- `type:ClearVision.Product.Infrastructure.Operators.ConditionalBranchCore`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `ActualValue` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `CompareSource` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `RangeSource` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `Result` | `Any` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 常规比较 O(D + L)，列表匹配 O(M)，正则匹配取决于模式复杂度 |
| 典型耗时 (Typical Latency) | < 0.15 ms |
| 内存特征 (Memory Profile) | O(1)（列表切分时 O(M)） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 9 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：依据上游 OK/NG 结果、尺寸范围、类别白名单或通信状态码将工作流路由至合格或异常处理分支。
- 适合 (Suitable)：不增加前置提取节点，直接按点号/数组路径提取上游字典或 JSON 子字段完成分支判断并透传原对象。
- 不适合 (Not Suitable)：超过两路的多路 Switch-Case 分发（需级联多个条件分支算子）。
- 不适合 (Not Suitable)：不依赖分支短路、仅需汇总多个子项合规统计指标的纯业务判定（应使用结果判定算子）。

## 已知限制 / Known Limitations
1. 当 FailOnEvaluationError=false（默认）时，类型不匹配等求值错误不会中断算子，而是返回 EvaluationSuccess=false 并走 False 分支。
2. 未命中的分支端口在输出字典中值为 null，依赖 FlowExecutionService 识别 True/False 端口语义跳过未激活下游。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
