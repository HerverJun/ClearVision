# Try分支透传 / TryCatch

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `TryCatchOperator` |
| 枚举值 (Enum) | `OperatorType.TryCatch` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `FlowControl` |
| 分类 (Category) | 流程控制 |
| 分类顺序 (CategoryOrder) | 12 |
| 版本 (Version) | `1.0.1` |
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
该算子用于将输入透传到 Try 分支并输出空 Catch/无错误状态；本算子不捕获下游异常。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `兼容拓扑的 Try 分支零拷贝/引用计数透传` 为主；元数据未声明更多细分时，以当前源码实现为准。
该类算子主要对上游值、集合或流程状态做判断、转换、聚合或路由，不直接改写图像像素。

## 实现策略 / Implementation Strategy
- 核心实现策略：作为历史流程拓扑兼容的同步透传节点，读取可选 Input 输入（若为 ImageWrapper 则增加引用计数防止提前释放）后直接写入 Try 端口，同时固定输出 Catch=null、Error 为空字符串及 HasError=false。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Input`。
- 参数解析覆盖 3 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `inputs.TryGetValue(Input) + ImageWrapper.AddRef -> Try 端口透传`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `EnableCatch` | 启用Catch | `bool` | true | - | Yes | 兼容旧流程的开关；当前仅记录配置，不执行异常捕获。 |
| `CatchOutputError` | 输出错误信息 | `bool` | true | - | Yes | 兼容旧流程的配置；当前 Error 输出始终为空。 |
| `CatchOutputStackTrace` | 输出堆栈 | `bool` | false | - | Yes | 兼容旧流程的配置；当前不输出异常堆栈。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Input` | 输入 | `Any` | No | 可选的上游输入载荷；非空时原样透传至 Try 分支（图像包装对象自动增加引用计数）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Try` | Try分支 | `Any` | 主路径透传输出端口，输出上游传入的 Input 对象（未连接输入或为 null 时输出 null）。 |
| `Catch` | Catch分支 | `Any` | 兼容保留的异常分支输出端口；因当前节点不执行下游异常捕获，运行时恒输出 null。 |
| `Error` | 错误信息 | `String` | 兼容保留的错误消息文本端口；运行时恒输出空字符串。 |
| `HasError` | 是否有错 | `Boolean` | 兼容保留的错误标志端口；运行时恒输出 false。 |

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
- 组合指纹 (Generation Fingerprint)：`97B4A6F529F75D51261997D3D37D0894C58F0012ABC313B23F39DF43E69E81E6`
- `type:ClearVision.Product.Infrastructure.Operators.FlowUtilityCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(1) |
| 典型耗时 (Typical Latency) | < 0.05 ms |
| 内存特征 (Memory Profile) | O(1) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 2 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：兼容已包含 TryCatch 节点的存量工程流程拓扑并保持数据与图像引用正常向下游传递。
- 适合 (Suitable)：在流程图上作为显式的主路径（Try 分支）接入标记点。
- 不适合 (Not Suitable)：期望拦截或吞掉下游算子运行时抛出的异常或执行失败（本算子不包裹下游子图执行，不具备异常捕获能力）。
- 不适合 (Not Suitable)：基于业务错误码的容错分流路由（应改用条件分支检查通信/解析状态端口，如 ParseSuccess 或 EvaluationSuccess）。

## 已知限制 / Known Limitations
1. 算子本身仅执行单节点同步透传，不会捕获上游或下游任何算子的失败与异常，Catch 端口恒为 null、HasError 恒为 false。
2. EnableCatch、CatchOutputError 与 CatchOutputStackTrace 三个参数仅保留用于旧版配置反序列化兼容，不改变运行时行为。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.1 | 2026-12-26 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
