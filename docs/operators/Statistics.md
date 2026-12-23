# 统计分析 / Statistics

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `StatisticsOperator` |
| 枚举值 (Enum) | `OperatorType.Statistics` |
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
该算子用于基于滚动历史计算均值、标准差和 Cpk 统计结果。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于平移双遍 Neumaier 补偿求和的滚动窗口 SPC 过程能力统计` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：前置严格执行输入端口原位大小写归一化与重键冲突拦截，并使用 InvariantCulture 严格校验 USL/LSL、WindowSize、StateTtlMinutes、Reset 与输入 Value（拒绝非有限值、bool 与越界参数，零静默夹紧）；按 ExecutionStateKey 隔离维护滑动窗口缓冲，基于首样本平移双遍 Neumaier 补偿求和计算均值、无偏样本标准差与极值，彻底消除大偏移滑窗淘汰漂移与负方差 NaN；仅当同时配置合法 USL > LSL、Count >= 2 且 StdDev > 0 时计算并校验有限的 Cp/Cpk 指标。TTL 清理采用无锁时间戳快照 + 单条目锁双检 + 条件 TryRemove，杜绝锁序反转。
- 先校验必填输入：`Value`；缺失时通常返回失败结果。
- 参数解析覆盖 5 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `StatisticsCore / RollingStatisticsStore / ExecutionStateKey`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `USL` | 规格上限 | `double` | "" | - | Yes | 可选规格上限（需严格大于 LSL）；仅当 USL 与 LSL 同时配置且有效样本数 >= 2 时计算 Cpk。 |
| `LSL` | 规格下限 | `double` | "" | - | Yes | 可选规格下限（需严格小于 USL）；仅当 USL 与 LSL 同时配置且有效样本数 >= 2 时计算 Cpk。 |
| `WindowSize` | 窗口大小 | `int` | 1000 | [2, 50000] | Yes | 滚动历史统计窗口保留的最大样本容量（范围 2~50000），超出后按先进先出淘汰最旧样本。 |
| `StateTtlMinutes` | 状态保留时间（分钟） | `int` | 120 | [1, 10080] | Yes | 算子内存统计状态的空闲存活时长（分钟，范围 1~10080），超时未触发将被后台自动回收。 |
| `Reset` | 重置历史 | `bool` | false | - | Yes | 为 true 时在写入本次样本前先清空该节点的全部滚动历史累计数据。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Value` | 输入数值 | `Float` | Yes | 当前检测周期追加进滚动统计窗口的样本测量数值。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Mean` | 均值 | `Float` | 当前滑动窗口内所有有效历史样本的算术平均值。 |
| `StdDev` | 标准差 | `Float` | 当前滑动窗口样本的无偏样本标准差（分母为 N-1）；单样本时输出 0。 |
| `Count` | 样本数 | `Integer` | 当前滑动窗口内累计的有效样本数量（不超过 WindowSize）。 |
| `Min` | 最小值 | `Float` | 当前滑动窗口内历史样本的最小值。 |
| `Max` | 最大值 | `Float` | 当前滑动窗口内历史样本的最大值。 |
| `Cpk` | Cpk指数 | `Float` | 制程能力指数 min(CPU, CPL)，四舍五入保留 4 位小数；未同时配置 USL/LSL 或样本不足/零方差时不输出此键。 |
| `IsCapable` | 过程能力达标 | `Boolean` | 制程能力是否达标（Cpk >= 1.33 时为 true）；仅在成功计算出 Cpk 时包含此输出键。 |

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
- 组合指纹 (Generation Fingerprint)：`17D18CE543DB7DEB034242541D251A315F6073F6E02E6C8FDB1AFF4492F43782`
- `source:ClearVision.Product/src/ClearVision.Product.Core/Services/ExecutionAuthorityContext.cs`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`
- `type:ClearVision.Product.Infrastructure.Operators.StatisticsCore`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `CPL` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `CPU` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `Cp` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `Range` | `Any` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 单次样本更新与统计快照 O(W)，W 为当前窗口有效样本数（<= WindowSize） |
| 典型耗时 (Typical Latency) | < 0.1 ms |
| 内存特征 (Memory Profile) | O(W)，W 为滚动窗口容量 WindowSize |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 4 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：产线关键尺寸在线 SPC 滚动监控、均值漂移跟踪与 Cpk 过程能力实时评估。
- 适合 (Suitable)：高偏移量级微波动场景（如 1e12 + delta）下的高精度滑动窗口方差统计。
- 不适合 (Not Suitable)：需要跨进程重启持久化的历史统计（内存状态在应用重启后清空）。

## 已知限制 / Known Limitations
1. 仅当同时配置合法 USL > LSL、样本数 Count >= 2 且 StdDev > 0 时，输出字典中才会包含 Cpk 与 IsCapable 字段。
2. Reset 参数若保持为 true，每次执行都会先清空历史队列，导致窗口样本数始终为 1 且无法产出 Cpk。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
6. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-23 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
