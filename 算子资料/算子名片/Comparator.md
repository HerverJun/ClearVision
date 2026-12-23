# 数值比较 / Comparator

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ComparatorOperator` |
| 枚举值 (Enum) | `OperatorType.Comparator` |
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
该算子用于比较两个数值的大小关系，输出布尔判定结果与差值。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `双精度标量关系比较与容差区间判定` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：原位大小写不敏感归一化 ValueA/ValueB 并拦截重键冲突，严格按不变区域文化解析有限双精度浮点数（禁用千分位逗号、禁止布尔值隐式转数值），校验 Tolerance >= 0 与 RangeMin <= RangeMax；未提供 ValueB 时回退至 CompareValue，计算有限差值 Difference = ValueA - ValueB 并按所选关系算子输出布尔结果。
- 先校验必填输入：`ValueA`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`ValueB`。
- 参数解析覆盖 5 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `ComparatorCore (TryNormalizeInputPorts/TryParseParameters/TryConvertToFiniteDouble/Evaluate)`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Condition` | 比较条件 | `enum` | GreaterThan | GreaterThan/大于；GreaterThanOrEqual/大于等于；LessThan/小于；LessThanOrEqual/小于等于；Equal/等于；NotEqual/不等于；InRange/在范围内 | Yes | 数值比较关系类型；等于/不等于结合容差 Tolerance 判定，在范围内检查 [RangeMin, RangeMax] 闭区间。 |
| `CompareValue` | 默认比较值 | `double` | 0 | - | Yes | 当 ValueB 未连线时使用此值 |
| `Tolerance` | 容差 | `double` | 0.0001 | >= 0 | Yes | 等于/不等于判断的非负容差 |
| `RangeMin` | 范围下限 | `double` | 0 | - | Yes | InRange 模式的下限 |
| `RangeMax` | 范围上限 | `double` | 1 | - | Yes | InRange 模式的上限 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `ValueA` | 数值 A | `Float` | Yes | 参与比较的主数值输入（被减数），支持浮点、整数、十进制或可解析为有限数值的 Invariant 字符串。 |
| `ValueB` | 数值 B | `Float` | No | 可选的参考比较数值（减数）；未连线或为 null 时自动使用参数 CompareValue。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Result` | 判定结果 | `Boolean` | 当前比较条件成立时输出 true，否则输出 false。 |
| `Difference` | 差值 | `Float` | 两个操作数的有符号差值（ValueA - ValueB）。 |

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
- 组合指纹 (Generation Fingerprint)：`3FC2A6979272FA0298D882BEFC568A9B09E479293749DE6EE9EA54ABFE2BFC12`
- `type:ClearVision.Product.Infrastructure.Operators.ComparatorCore`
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
- 适合 (Suitable)：尺寸测量值与标准公差上下限或基准值的超限判定。
- 适合 (Suitable)：结合下游逻辑门或条件分支构建轻量级数值门控逻辑。
- 不适合 (Not Suitable)：字符串、枚举或复杂结构字段的多类型条件路由（应使用条件分支或结果判定算子）。
- 不适合 (Not Suitable)：数组或批量测量序列的逐元素向量化比较。

## 已知限制 / Known Limitations
1. InRange 模式仅检查 ValueA 是否落在 [RangeMin, RangeMax] 闭区间内，但 Difference 仍按 ValueA - ValueB 计算。
2. 当 ValueB 显式传入非空但无法解析为有限数值的对象时会直接返回失败而非回退到 CompareValue。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-23 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
