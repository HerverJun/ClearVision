# 三菱MC通信 / MitsubishiMcCommunication

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `MitsubishiMcCommunicationOperator` |
| 枚举值 (Enum) | `OperatorType.MitsubishiMcCommunication` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `Communication` |
| 分类 (Category) | 通信 |
| 分类顺序 (CategoryOrder) | 13 |
| 版本 (Version) | `2.0.0` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:Communication`, `分类显示:通信`, `生命周期:Stable`, `算法类型:自研` |

## 算法原理 / Algorithm Principle
该算子用于三菱 MC 协议 PLC 读写通信。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于自研 PlcComm 协议栈与统一连接池的三菱 MC 协议 PLC 受控读写` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含外部资源访问逻辑，执行结果会受文件系统、网络、PLC、串口或外部服务状态影响。

## 实现策略 / Implementation Strategy
- 核心实现策略：拒绝算子携带裸 IP/Port/DataType 参数，强制通过服务端 ProfileId 与软元件地址白名单解析目标端点、数据类型、字序与最大元素配额；支持超单帧自动分片、奇数 ASCII 字符串字对齐写入、多元素数组读取，以及休眠在锁外的轮询等待读取。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Data`。
- 参数解析覆盖 10 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `IExecutionResourceProfileResolver.ResolvePlc + PlcClientFactory.CreateMitsubishiMc + McAddressParser + KeyedConnectionPool`
- `PlcClientFactory.CreateMitsubishiMc`
- `OperatorScalarInputHelper.UnwrapJsonScalar`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ProfileId` | PLC Profile | `string` | "" | - | Yes | 服务端预授权的三菱 MC PLC 连接配置标识（必填，决定目标主机、端口及地址白名单）。 |
| `Address` | PLC地址 | `string` | D100 | - | Yes | 目标三菱 PLC 软元件起始地址（如 D100、M10、W0），须在所选 Profile 授权列表内。 |
| `Length` | 读取长度 | `int` | 1 | [1, 999] | Yes | Read 模式下连续读取的软元件元素数或字数（范围 1~999，不得超过服务端 Profile 授权上限）。 |
| `Operation` | 操作 | `enum` | Read | Read/读取；Write/写入 | Yes | PLC 访问操作方向：读取（Read）指定软元件或向指定软元件写入（Write）数据。 |
| `WriteValue` | 写入值 | `string` | "" | - | Yes | Write 模式下当上游未提供非空动态输入时写入 PLC 的静态值文本。 |
| `PollingMode` | 轮询模式 | `enum` | None | None/不等待；WaitForValue/等待指定值 | Yes | 读取时是否启用轮询等待：None 单次立即读取，WaitForValue 循环读取直至满足条件或超时。 |
| `PollingCondition` | 等待条件 | `enum` | Equal | Equal/等于；NotEqual/不等于；GreaterThan/大于；LessThan/小于；GreaterOrEqual/大于等于；LessOrEqual/小于等于 | Yes | 轮询等待模式下判定读取值是否命中的比较条件。 |
| `PollingValue` | 等待值 | `string` | 1 | - | Yes | 轮询等待模式下期望匹配的软元件目标值（如到位触发信号 1）。 |
| `PollingTimeout` | 等待超时(ms) | `int` | 30000 | [100, 300000] | Yes | 轮询等待模式允许的最长总等待超时时间（毫秒，范围 100~300000）。 |
| `PollingInterval` | 轮询间隔(ms) | `int` | 50 | [10, 5000] | Yes | 轮询等待模式下相邻两次读取之间的休眠间隔时间（毫秒，范围 10~5000）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Data` | 数据 | `Any` | No | 写操作时可选的上游动态写入数据（按 JudgmentValue > Value > Data 优先级覆盖静态 WriteValue）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Response` | 响应 | `String` | 读取操作解析后的软元件标量/数组/字符串文本，或写入成功回显的写入值文本。 |
| `Status` | 状态 | `Boolean` | 本次三菱 MC 协议读写或轮询匹配操作是否成功完成。 |
| `Value` | 解析值 | `Any` | 读取操作解码后的强类型标量/数组/字符串，或写入操作回显的值。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `Address` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | plc_address | - | `MITSUBISHI_PLC_ADDRESS_REQUIRED` |
| `Length` | metadata; - | visible: -; hidden: ALL(Operation != Read) | enabled: ALL(Operation == Read); disabled: - | ALL(Operation != Read) | - | - | `MITSUBISHI_READ_LENGTH_ONLY_FOR_READ` |
| `Operation` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `MITSUBISHI_PLC_OPERATION_REQUIRED` |
| `PollingCondition` | metadata; - | visible: -; hidden: ANY(Operation != Read \|\| PollingMode != WaitForValue) | enabled: ALL(Operation == Read && PollingMode == WaitForValue); disabled: - | ANY(Operation != Read \|\| PollingMode != WaitForValue) | - | - | `MITSUBISHI_POLLING_CONDITION_ONLY_WHEN_WAITING` |
| `PollingInterval` | metadata; - | visible: -; hidden: ANY(Operation != Read \|\| PollingMode != WaitForValue) | enabled: ALL(Operation == Read && PollingMode == WaitForValue); disabled: - | ANY(Operation != Read \|\| PollingMode != WaitForValue) | - | - | `MITSUBISHI_POLLING_INTERVAL_ONLY_WHEN_WAITING` |
| `PollingMode` | metadata; - | visible: -; hidden: ALL(Operation != Read) | enabled: ALL(Operation == Read); disabled: - | ALL(Operation != Read) | - | - | `MITSUBISHI_POLLING_ONLY_FOR_READ` |
| `PollingTimeout` | metadata; - | visible: -; hidden: ANY(Operation != Read \|\| PollingMode != WaitForValue) | enabled: ALL(Operation == Read && PollingMode == WaitForValue); disabled: - | ANY(Operation != Read \|\| PollingMode != WaitForValue) | - | - | `MITSUBISHI_POLLING_TIMEOUT_ONLY_WHEN_WAITING` |
| `PollingValue` | metadata; - | visible: -; hidden: ANY(Operation != Read \|\| PollingMode != WaitForValue) | enabled: ALL(Operation == Read && PollingMode == WaitForValue); disabled: - | ANY(Operation != Read \|\| PollingMode != WaitForValue) | - | - | `MITSUBISHI_POLLING_VALUE_ONLY_WHEN_WAITING` |
| `ProfileId` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | plc_profile | - | `MITSUBISHI_PLC_PROFILE_REQUIRED` |
| `WriteValue` | optional; - | visible: -; hidden: ALL(Operation != Write) | enabled: ALL(Operation == Write); disabled: - | ALL(Operation != Write) | - | - | `MITSUBISHI_WRITE_VALUE_ONLY_FOR_WRITE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`77D74D02B0948AA0E5D4D0CE458D220CBB88F54CE3FA97172DADD30175591EA7`
- `source:ClearVision.Product/src/ClearVision.PlcComm/Mitsubishi/McAddressParser.cs`
- `source:ClearVision.Product/src/ClearVision.PlcComm/Mitsubishi/McFrameBuilder.cs`
- `source:ClearVision.Product/src/ClearVision.PlcComm/Mitsubishi/MitsubishiMcClient.cs`
- `source:ClearVision.Product/src/ClearVision.Product.Infrastructure/Operators/KeyedConnectionPool.cs`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`
- `type:ClearVision.Product.Infrastructure.Operators.PlcCommunicationOperatorBase`
- `type:ClearVision.Product.Infrastructure.Operators.PlcOperatorParameterContract`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 单次读写 O(N)，N 为读取软元件字/点数；轮询模式 O(K * N)，K 为超时内轮询次数 |
| 典型耗时 (Typical Latency) | 局域网单次读写通常 2~15 ms（连接复用后） |
| 内存特征 (Memory Profile) | O(N) 报文缓冲，全局连接池默认上限 32 条长连接 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：未发现同名算子测试入口，建议补充关键路径和边界输入验证。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。

## 适用场景 / Use Cases
- 适合 (Suitable)：与三菱 Q/L/iQ-R/iQ-F(FX5U) 系列 PLC 通过 MC 协议读写 D/W/M/X/Y 等软元件。
- 适合 (Suitable)：利用 WaitForValue 轮询模式等待 PLC 到位触发信号变位后再放行视觉采图流程。
- 不适合 (Not Suitable)：未在服务端登记 PLC Profile 及地址/操作授权白名单的临时裸 IP 直连访问。
- 不适合 (Not Suitable)：对字软元件直接执行单字节/单布尔写入（应改用 Word/Int16 或位软元件）。

## 已知限制 / Known Limitations
1. 显式传入 IpAddress、Port、UseGlobalFallback 或 DataType 等旧版裸参数将直接触发 PLC_RAW_TARGET_FORBIDDEN 拒绝执行。
2. 读取多字数据类型（如 32 位/64 位数值）或多元素数组时会自动按元素字宽扩展，超出 Profile 授权的 MaxElementCount 将被拦截。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
4. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 2.0.0 | 2026-12-31 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
