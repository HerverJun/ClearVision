# 结果判定 / ResultJudgment

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ResultJudgmentOperator` |
| 枚举值 (Enum) | `OperatorType.ResultJudgment` |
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
该算子用于对数值、字符串等结果执行业务判定，输出条件检查结果。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `带置信度门限与绝对/相对双容差的工位业务 OK/NG 综合判定` 为主；元数据未声明更多细分时，以当前源码实现为准。
该类算子主要对上游值、集合或流程状态做判断、转换、聚合或路由，不直接改写图像像素。

## 实现策略 / Implementation Strategy
- 核心实现策略：优先按 FieldName（精确大小写优先，未命中再忽略大小写，仍未命中时回退至 Value 键）从输入字典提取待判值并归一化 JsonElement，先核验可选的 Confidence 是否为有限数值且满足最低置信度门限，再按布尔、有限双精度浮点（无溢出绝对/相对容差）或精确字符串比较规则评估条件，统一产出 OK/NG 文本、布尔标志与 1/0 字符串码。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Value`、`Confidence`。
- 参数解析覆盖 8 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `MinConfidence 前置门控 + NearlyEqual(absTol, relTol) 无溢出浮点容差比对 + 布尔/字符串相等判定`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `FieldName` | Field Name | `string` | Value | - | Yes | 优先从输入字典中查找的顶层键名（精确大小写优先，未命中再忽略大小写）；找不到对应非空值时自动回退读取 Value 端口。 |
| `Condition` | Condition | `enum` | Equal | Equal/等于；NotEqual/不等于；GreaterThan/大于；LessThan/小于；GreaterOrEqual/大于等于；LessOrEqual/小于等于；Range/范围内 | Yes | 业务合规比较条件；等于/不等于兼容布尔、数值容差及精确字符串，其余大小与区间条件要求有限数值输入。 |
| `ExpectValue` | Expected Value | `string` | 1 | - | No | 非 Range 模式下的期望目标值（支持数值、true/false/1/0/yes/no 布尔字面量或精确匹配文本）。 |
| `ExpectValueMin` | Expected Min | `string` | "" | - | No | Range 范围判定模式下的数值下限文本（含容差闭区间），需可解析为有限浮点数。 |
| `ExpectValueMax` | Expected Max | `string` | "" | - | No | Range 范围判定模式下的数值上限文本（含容差闭区间），需可解析为有限浮点数。 |
| `MinConfidence` | 最小置信度 | `double` | 0 | [0, 1] | Yes | 前置最低置信度阈值（0.0~1.0）；大于 0 时若 Confidence 端口缺失或低于此值将直接判为 NG。 |
| `NumericAbsTolerance` | Numeric Absolute Tolerance | `double` | 0.0001 | [0, 1000000] | Yes | 数值相等与边界比较允许的最大绝对误差阈值（\|a - b\| <= AbsTol 即视为相等）。 |
| `NumericRelTolerance` | Numeric Relative Tolerance | `double` | 1E-06 | [0, 1] | Yes | 数值相等与边界比较允许的最大相对误差比例（\|a - b\| <= max(\|a\|,\|b\|) * RelTol 即视为相等）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Value` | 判定值 | `Any` | No | 待判定的主输入值；当输入字典中未找到 FieldName 指定键名时回退读取该端口值。 |
| `Confidence` | 置信度 | `Float` | No | 可选的检测或识别置信度（0.0~1.0）；当参数 MinConfidence > 0 时必须提供且不低于该阈值才允许判定为 OK。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `JudgmentResult` | 判定结果 | `String` | 标准工业文本判定结论，合格输出 OK，不合格输出 NG。 |
| `IsOk` | 是否合格 | `Boolean` | 最终业务判定布尔结果（通过置信度门限且满足条件时为 true，否则为 false）。 |
| `ConditionResult` | 条件结果 | `Boolean` | 与 IsOk 同步的布尔判定标志，供下游结果输出或逻辑门直接消费。 |
| `JudgmentValue` | 判定数值 | `String` | 方便 PLC/串口报文直接拼装的数字字符串码：合格为 1，不合格为 0。 |
| `Details` | 判定详情 | `String` | 描述本次比较表达式求值过程或未通过原因（如置信度不足、实际值缺失）的可读诊断说明。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `ExpectValue` | optional; - | visible: -; hidden: ALL(Condition == Range) | enabled: -; disabled: ALL(Condition == Range) | ALL(Condition == Range) | - | - | `RESULT_JUDGMENT_EXPECT_VALUE_NOT_USED_IN_RANGE` |
| `ExpectValueMax` | optional; - | visible: -; hidden: ALL(Condition != Range) | enabled: -; disabled: ALL(Condition != Range) | ALL(Condition != Range) | - | - | `RESULT_JUDGMENT_EXPECT_MAX_ONLY_IN_RANGE` |
| `ExpectValueMin` | optional; - | visible: -; hidden: ALL(Condition != Range) | enabled: -; disabled: ALL(Condition != Range) | ALL(Condition != Range) | - | - | `RESULT_JUDGMENT_EXPECT_MIN_ONLY_IN_RANGE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`234C55F33097398A902B2EAC6758FDBC7E9B0E9CEDE084FD54436E85652822A5`
- `type:ClearVision.Product.Infrastructure.Operators.ResultJudgmentCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(K)，K 为输入字典键数量（通常为常数级 O(1)） |
| 典型耗时 (Typical Latency) | < 0.05 ms |
| 内存特征 (Memory Profile) | O(1) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 1 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：工位末端将测量尺寸、检测数量、分类标签及推理置信度统一收敛为标准 OK/NG 与 1/0 通信状态码。
- 适合 (Suitable)：对跨数量级浮点测量值同时应用绝对容差与相对容差执行稳健相等或闭区间公差判定。
- 不适合 (Not Suitable)：需要按 True/False 互斥激活不同下游子链路的物理分支短路路由（应使用条件分支算子）。
- 不适合 (Not Suitable)：深层嵌套 JSON/对象的点号路径提取（FieldName 仅匹配顶层输入字典键名）。

## 已知限制 / Known Limitations
1. 当 MinConfidence > 0 但未提供有效有限数值 Confidence 输入时，算子不会抛错中断，而是直接判定为 NG（Details 提示置信度缺失或过低）。
2. 字符串相等比较区分大小写（Ordinal），且仅在双方均无法解析为布尔或有限数值时才退化为纯文本比较。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-21 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
