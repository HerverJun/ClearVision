# 双模态投票 / DualModalVoting

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `DualModalVotingOperator` |
| 枚举值 (Enum) | `OperatorType.DualModalVoting` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `DefectDetection` |
| 分类 (Category) | 缺陷检测 |
| 分类顺序 (CategoryOrder) | 6 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:DefectDetection`, `分类显示:缺陷检测`, `生命周期:Stable`, `算法类型:自研` |

## 算法原理 / Algorithm Principle
该算子用于融合深度学习与传统视觉检测结果，输出最终判定。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `深度学习与传统视觉双模态决策融合` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：通过 DetectionResultAdapter 将深度学习与传统视觉两路异构输出统一适配为带置信度的 OK/NG 决策，换算为 OK 概率（缺失或失败支路按中性概率 0.5 处理），再依据 VotingStrategy（加权平均、全票一致、多数/高置信度优先或单模态优先）生成最终布尔判定、决策置信度与可配置通信字符串。
- 先校验必填输入：`DLResult`、`TraditionalResult`；缺失时通常返回失败结果。
- 参数解析覆盖 6 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `DetectionResultAdapter 决策归一化 -> OK 后验概率映射 -> 多策略加权/一致性/置信度择优融合`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `VotingStrategy` | Voting strategy | `enum` | WeightedAverage | WeightedAverage/加权平均；Unanimous/全票一致；Majority/多数/高置信度优先；PrioritizeDeepLearning/深度学习优先；PrioritizeTraditional/传统算法优先 | Yes | 双模态决策融合策略：支持概率加权平均、双路全票一致放行、分歧时高置信度优先或指定单路优先。 |
| `DLWeight` | Deep learning weight | `double` | 0.6 | [0, 1] | Yes | WeightedAverage 模式下深度学习分支的投票权重（0.0~1.0，与传统权重之和须约等于 1.0）。 |
| `TraditionalWeight` | Traditional weight | `double` | 0.4 | [0, 1] | Yes | WeightedAverage 模式下传统视觉分支的投票权重（0.0~1.0，与深度学习权重之和须约等于 1.0）。 |
| `ConfidenceThreshold` | Confidence threshold | `double` | 0.5 | [0, 1] | Yes | WeightedAverage 模式下加权 OK 概率判定为良品（IsOk=true）所需的最低阈值（0.0~1.0）。 |
| `OkOutputValue` | OK output value | `string` | 1 | - | Yes | 当最终融合判定 IsOk 为 true 时写入 JudgmentValue 输出端口的字符串值（默认 1）。 |
| `NgOutputValue` | NG output value | `string` | 0 | - | Yes | 当最终融合判定 IsOk 为 false 时写入 JudgmentValue 输出端口的字符串值（默认 0）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `DLResult` | 深度学习结果 | `Any` | Yes | 深度学习分支的判定结果（支持布尔值、DetectionResult、检测列表或含 IsOk/Confidence 的结果字典）。 |
| `TraditionalResult` | 传统视觉结果 | `Any` | Yes | 传统视觉分支的判定结果（支持布尔值、DetectionResult、检测列表或含 IsOk/Confidence 的结果字典）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `IsOk` | 最终判定OK | `Boolean` | 双模态投票融合后的最终良品判定布尔值（true 为 OK，false 为 NG）。 |
| `Confidence` | 判定置信度 | `Float` | 与最终 IsOk 结论方向一致的融合决策置信度（范围 0.0~1.0）。 |
| `JudgmentValue` | 判定输出值 | `String` | 供下游 PLC 或通信算子直接消费的判定字符串（OK 时输出 OkOutputValue，NG 时输出 NgOutputValue）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `ConfidenceThreshold` | metadata; - | visible: -; hidden: ALL(VotingStrategy != WeightedAverage) | enabled: -; disabled: ALL(VotingStrategy != WeightedAverage) | ALL(VotingStrategy != WeightedAverage) | - | - | `DUAL_MODAL_THRESHOLD_ONLY_IN_WEIGHTED_AVERAGE` |
| `DLWeight` | metadata; - | visible: -; hidden: ALL(VotingStrategy != WeightedAverage) | enabled: -; disabled: ALL(VotingStrategy != WeightedAverage) | ALL(VotingStrategy != WeightedAverage) | - | - | `DUAL_MODAL_WEIGHT_ONLY_IN_WEIGHTED_AVERAGE` |
| `TraditionalWeight` | metadata; - | visible: -; hidden: ALL(VotingStrategy != WeightedAverage) | enabled: -; disabled: ALL(VotingStrategy != WeightedAverage) | ALL(VotingStrategy != WeightedAverage) | - | - | `DUAL_MODAL_WEIGHT_ONLY_IN_WEIGHTED_AVERAGE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`D573873AD41CD4224C2AC3E8ADD6286DC40A39C6F76112D4849EDCECE404B64A`
- `source:ClearVision.Product/src/ClearVision.Product.Core/Services/DetectionResultAdapter.cs`
- `type:ClearVision.Product.Infrastructure.Operators.DualModalVotingCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(1)（输入为单组聚合判定字典或列表摘要） |
| 典型耗时 (Typical Latency) | < 0.05 ms（纯内存逻辑决策运算） |
| 内存特征 (Memory Profile) | O(1)（常数级结果字典） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 3 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：AI 深度学习缺陷检出与传统规则算法并行复核的双保险质检工位。
- 适合 (Suitable)：高严苛零漏检场景（使用 Unanimous 全票一致放行）或互补置信度融合场景（使用 WeightedAverage）。
- 不适合 (Not Suitable)：两路模态在像素级掩膜或边界框空间坐标层面的 IoU 合并（本算子仅融合工位级 OK/NG 决策与置信度）。
- 不适合 (Not Suitable)：三路及以上多传感器/多模型任意路数的动态投票。

## 已知限制 / Known Limitations
1. 当两路输入同时缺失或均无法被 DetectionResultAdapter 解析时，算子直接返回执行失败；仅单路缺失时缺失路按失败（OK 概率 0.5、标签置信度 0）参与计算。
2. 在 WeightedAverage 策略下，参数校验与执行期均要求 DLWeight + TraditionalWeight 之和与 1.0 的偏差不超过 0.01。
3. 若任一已解析分支的置信度为非有限值（NaN 或 ±Infinity），算子立即失败并返回错误诊断。
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-21 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
