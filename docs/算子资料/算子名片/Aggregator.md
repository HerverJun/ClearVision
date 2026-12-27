# 数据聚合 / Aggregator

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `AggregatorOperator` |
| 枚举值 (Enum) | `OperatorType.Aggregator` |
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
该算子用于将多路输入数据合并为列表，并提取极值与均值。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多路数据列表合并与有限数值统计聚合` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：原位归一化 Value1~Value3 端口并拦截大小写冲突，按序收集非空输入构建合并列表，使用 InvariantCulture（禁用 AllowThousands、拒绝 bool）解析有限双精度数值，拦截显式 NaN/Infinity 浮点值及求和/均值溢出，再按 Mode 路由主结果 Result。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Value1`、`Value2`、`Value3`。
- 参数解析覆盖 1 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `AggregatorCore（端口大小写归一化 + 严格有限双精度解析 + 溢出安全极值与均值计算）`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Mode` | 聚合模式 | `enum` | Merge | Merge/合并列表；Max/提取最大值；Min/提取最小值；Average/计算均值 | Yes | 决定 Result 主输出端口返回合并列表还是极值/均值统计量；数值统计模式要求至少存在一个有效有限数值。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Value1` | 值 1 | `Any` | No | 第一路待聚合输入数据，为空或未连线时自动跳过。 |
| `Value2` | 值 2 | `Any` | No | 第二路待聚合输入数据，为空或未连线时自动跳过。 |
| `Value3` | 值 3 | `Any` | No | 第三路待聚合输入数据，为空或未连线时自动跳过。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Result` | 结果 | `Any` | 按聚合模式输出的主结果：Merge 模式为合并列表，其余模式为对应统计浮点值。 |
| `MergedList` | 合并列表 | `Any` | 按端口顺序收集的所有非空输入对象列表（List<object>）。 |
| `MaxValue` | 最大值 | `Float` | 有效数值输入中的最大值；无有效数值时在 Merge 模式下为 0。 |
| `MinValue` | 最小值 | `Float` | 有效数值输入中的最小值；无有效数值时在 Merge 模式下为 0。 |
| `Average` | 均值 | `Float` | 有效数值输入的算术平均值；无有效数值时在 Merge 模式下为 0。 |
| `NumericCount` | 数值数量 | `Integer` | 成功解析为有限双精度浮点数的有效输入个数。 |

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
- 组合指纹 (Generation Fingerprint)：`4E5950DC3C09F7CDC692EBCFE02D7B5639C52FAF444543B3044A9ACCF2B286C0`
- `type:ClearVision.Product.Infrastructure.Operators.AggregatorCore`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`
- `type:ClearVision.Product.Infrastructure.Operators.StatisticsCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(K)，K 为有效输入端口数（最多 3 路） |
| 典型耗时 (Typical Latency) | < 0.1 ms |
| 内存特征 (Memory Profile) | O(K) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 5 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：汇总多分支测量标量并提取极值或均值。
- 适合 (Suitable)：将最多三路异构输出打包为单列表供下游算子统一消费。
- 不适合 (Not Suitable)：超过三路的大规模动态集合聚合（应使用数组或脚本算子）。
- 不适合 (Not Suitable)：嵌套集合的递归展平统计。

## 已知限制 / Known Limitations
1. 仅遍历顶层 Value1~Value3 标量或对象，不自动展开传入的数组元素。
2. 当 Mode 为 Max/Min/Average 且无任何有限数值输入时将返回失败。
3. 显式传入非有限浮点值（double/float 的 NaN 或 Infinity）或 Average 模式求和溢出时将返回失败。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
