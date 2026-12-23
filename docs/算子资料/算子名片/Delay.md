# 延时 / Delay

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `DelayOperator` |
| 枚举值 (Enum) | `OperatorType.Delay` |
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
该算子用于等待指定时间后继续执行，常用于通信前等待下位机就绪。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于 Task.Delay 的协作式异步非阻塞延时与数据流透传` 为主；元数据未声明更多细分时，以当前源码实现为准。
该类算子主要对上游值、集合或流程状态做判断、转换、聚合或路由，不直接改写图像像素。

## 实现策略 / Implementation Strategy
- 核心实现策略：校验延时毫秒数在 [0, 60000] 合法区间并归一化 Input 端口后，使用绑定取消令牌的异步计时器挂起当前分支而不阻塞线程池工作线程，唤醒后以单调时钟 Stopwatch 测算实际经过毫秒数并安全透传可选上游输入。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Input`。
- 参数解析覆盖 1 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `System.Threading.Tasks.Task.Delay(ms, cancellationToken) + Stopwatch + PreserveFlowValue`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Milliseconds` | 延时毫秒 | `int` | 200 | [0, 60000] | Yes | 流程在此节点异步暂停等待的时长（单位毫秒，有效范围 0~60000）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Input` | 透传输入 | `Any` | No | 可选的上游透传载荷；传入图像包装对象时自动维护引用计数并在延时结束后原样输出。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Output` | 透传输出 | `Any` | 延时结束后原样透传的 Input 数据；未连线或输入为 null 时输出空字符串。 |
| `ElapsedMs` | 实际耗时(ms) | `Integer` | 本次异步等待从开始到唤醒的实际单调耗时（毫秒）。 |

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
- 组合指纹 (Generation Fingerprint)：`88632A7FE381BEB4D4A58407FF3B485FF92FBC108F8C0F9461628ED78EDF2DEE`
- `type:ClearVision.Product.Infrastructure.Operators.FlowTimingCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(1) CPU 开销，挂起等待墙钟时间约为配置的 Milliseconds |
| 典型耗时 (Typical Latency) | 配置的 Milliseconds + 操作系统定时器调度抖动（通常 1~15 ms） |
| 内存特征 (Memory Profile) | O(1) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：未发现同名算子测试入口，建议补充关键路径和边界输入验证。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 2 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：触发光源、气缸动作或 PLC 写寄存器后等待机械稳定或下位机状态就绪。
- 适合 (Suitable)：在串行轮询或外部请求之间插入受控节流间隔。
- 不适合 (Not Suitable)：要求微秒级硬实时精确定时的硬件同步触发（受操作系统时钟切片与 GC 抖动影响）。
- 不适合 (Not Suitable)：超过 60 秒的超长挂起等待（应改用外部事件触发或 PLC 轮询等待模式）。

## 已知限制 / Known Limitations
1. 单次最大延时上限为 60000 ms（60 秒），超出范围将直接校验失败。
2. 未连接 Input 输入或输入为 null 时，Output 端口将输出空字符串而非 null。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.1 | 2026-12-23 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
