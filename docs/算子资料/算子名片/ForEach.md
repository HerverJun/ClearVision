# ForEach 循环 / ForEach

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ForEachOperator` |
| 枚举值 (Enum) | `OperatorType.ForEach` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `FlowControl` |
| 分类 (Category) | 流程控制 |
| 分类顺序 (CategoryOrder) | 12 |
| 版本 (Version) | `1.0.2` |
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
该算子用于对集合中的每个元素执行子图。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `受控权限快照绑定的集合迭代子图并行/串行调度` 为主；元数据未声明更多细分时，以当前源码实现为准。
该类算子主要对上游值、集合或流程状态做判断、转换、聚合或路由，不直接改写图像像素。

## 实现策略 / Implementation Strategy
- 核心实现策略：校验外层不可变执行快照、子图哈希绑定与副作用能力清单（ExecutionCapabilityManifest），为每个迭代项注入 CurrentItem/CurrentIndex/TotalCount 独立作用域快照；Parallel 模式通过 Parallel.ForEachAsync 并发调度纯计算子图，Sequential 模式逐项串行调度含外部 I/O 子图，最终按原始顺序聚合各子图的 Result 输出与通过率。
- 先校验必填输入：`Items`；缺失时通常返回失败结果。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `NestedExecutionFlowCatalog + ExecutionAuthorityMatrix + Parallel.ForEachAsync / IFlowExecutionService.ExecuteWithSnapshotAsync`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `IoMode` | 执行模式 | `enum` | Parallel | Parallel/并行(纯计算)；Sequential/串行(含通信) | Yes | 子图调度策略：纯图像/数值计算选 Parallel 并发加速；子图内含 PLC/串口/HTTP/数据库等外部 I/O 时必选 Sequential 串行保护连接。 |
| `MaxParallelism` | 最大并行度 | `int` | 8 | [1, 64] | Yes | Parallel 并行模式下同时执行子图的最大并发度上限（1~64）；Sequential 模式下忽略此参数。 |
| `Timeout` | 超时(ms) | `int` | 30000 | - | Yes | 单次迭代基准超时时间（毫秒，有效校验范围 1000~300000）；串行模式作用于单次迭代，并行模式乘以元素数作为批次总超时。 |
| `FailFast` | 遇错即停 | `bool` | true | - | Yes | 为 true 时任一元素子图执行失败或抛异常即刻取消/中断后续尚未执行的迭代项。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Items` | 集合 | `Any` | Yes | 待遍历的输入集合（支持除 string 外的任意 IEnumerable），每个元素将作为 CurrentItem 注入子图。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Results` | 结果列表 | `Any` | 按迭代顺序收集的各子图输出 Result 字段列表（List<object>，子图未产出 Result 或失败时对应项为 false）。 |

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
- 组合指纹 (Generation Fingerprint)：`6B3EECC3068B37D88F1F849D3DBD56F8F9C34A76EE4DF6054B22B6C7721F2BB0`
- `type:ClearVision.Product.Infrastructure.Operators.ForEachCore`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `AllPass` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `AllSucceeded` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Count` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `FailureCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `PassCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `SuccessCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 串行 O(N * T_sub)；并行理想 O((N / P) * T_sub)，N 为元素数，P 为最大并行度 |
| 典型耗时 (Typical Latency) | 取决于集合规模 N、并行度及子图单次执行耗时 |
| 内存特征 (Memory Profile) | O(N + P * S_sub)，每并发迭代创建独立 DI Scope 与不可变子快照 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：未发现同名算子测试入口，建议补充关键路径和边界输入验证。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 8 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：多目标或多 ROI 检测后，对每个候选区域并行执行独立的几何测量或二次分类纯计算子图。
- 适合 (Suitable)：在 Sequential 串行模式下对批量条码或缺陷记录逐条调用 HTTP/MES/PLC 通信子图，防止连接争用与报文交错。
- 不适合 (Not Suitable)：在未捕获受控外层执行快照（ExecutionAuthorityContext）的裸单算子直调环境中运行。
- 不适合 (Not Suitable)：子图包含未在外层流程能力清单中声明的越权外部副作用。

## 已知限制 / Known Limitations
1. Items 必须是非 string 的可枚举集合；传入空集合时直接跳过子图加载并返回空结果列表与 AllPass=true。
2. Parallel 模式总超时按 Timeout * Items.Count 计算，而 Sequential 模式按单次迭代 Timeout 独立计时；子图需输出名为 Result 的键才会被采集入 Results 列表（缺失时默认记为 false）。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.2 | 2026-12-23 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
