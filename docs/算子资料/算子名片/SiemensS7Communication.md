# 西门子S7通信 / SiemensS7Communication

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `SiemensS7CommunicationOperator` |
| 枚举值 (Enum) | `OperatorType.SiemensS7Communication` |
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
该算子用于西门子S7系列PLC读写通信（S7-200/300/400/1200/1500）。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于自研 PlcComm 协议栈与统一连接池的西门子 S7 ISO-on-TCP 受控通信` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含外部资源访问逻辑，执行结果会受文件系统、网络、PLC、串口或外部服务状态影响。

## 实现策略 / Implementation Strategy
- 核心实现策略：拒绝携带裸 IP/Port/CpuType/Rack/Slot/DataType 参数，强制由服务端 ProfileId 授权解析 CPU 型号、机架/插槽、DB 块地址、数据类型与字序；支持 S7 STRING[n] 2B 长度头保护读写、多元素数组读取，以及休眠在锁外的轮询等待读取。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Data`。
- 参数解析覆盖 10 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `IExecutionResourceProfileResolver.ResolvePlc + PlcClientFactory.CreateSiemensS7 + S7AddressParser + KeyedConnectionPool`
- `PlcClientFactory.CreateSiemensS7`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ProfileId` | PLC Profile | `string` | "" | - | Yes | 服务端预授权的西门子 S7 PLC Profile 标识（必填，统一管控 IP、CPU 型号、机架槽号与地址权限）。 |
| `Address` | PLC地址 | `string` | DB1.DBW100 | - | Yes | 西门子 S7 软元件或 DB/V 区地址（如 DB1.DBW100、DB1.DBD104、DB1.DBX0.0、VW100、V0.0、M10.0），须在白名单内。 |
| `Length` | 读取长度 | `int` | 1 | [1, 999] | Yes | Read 模式下连续读取的元素个数或 S7 STRING 最大字符数（范围 1~999，String 上限 254，不得超过服务端 Profile 授权上限）。 |
| `Operation` | 操作 | `enum` | Read | Read/读取；Write/写入 | Yes | S7 通信操作模式：Read 读取指定地址，Write 向指定地址写入数据。 |
| `WriteValue` | 写入值 | `string` | "" | - | Yes | Write 模式下当上游未提供非空动态数据时写入 PLC 的静态值文本。 |
| `PollingMode` | 轮询模式 | `enum` | None | None/不等待；WaitForValue/等待指定值 | Yes | 读取时是否启用轮询等待 |
| `PollingCondition` | 等待条件 | `enum` | Equal | Equal/等于；NotEqual/不等于；GreaterThan/大于；LessThan/小于；GreaterOrEqual/大于等于；LessOrEqual/小于等于 | Yes | 等待的条件类型 |
| `PollingValue` | 等待值 | `string` | 1 | - | Yes | 等待的目标值（如触发信号值） |
| `PollingTimeout` | 等待超时(ms) | `int` | 30000 | [100, 300000] | Yes | 最长等待时间（毫秒，范围 100~300000） |
| `PollingInterval` | 轮询间隔(ms) | `int` | 50 | [10, 5000] | Yes | 每次读取间隔（毫秒，范围 10~5000） |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Data` | 数据 | `Any` | No | 写操作时可选的上游动态写入值（按 JudgmentValue > Value > Data 优先级读取并覆盖静态写入值）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Response` | 响应 | `String` | 从西门子 S7 PLC 读取并按授权类型转换后的数值/数组/布尔/字符串，或写入成功的回显值。 |
| `Status` | 状态 | `Boolean` | 本次西门子 S7 读写或轮询条件等待操作是否成功完成。 |
| `Value` | 解析值 | `Any` | 读取操作解码后的强类型标量/数组/字符串，或写入操作回显的值。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `Address` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | plc_address | - | `SIEMENS_PLC_ADDRESS_REQUIRED` |
| `Length` | metadata; - | visible: -; hidden: ALL(Operation != Read) | enabled: ALL(Operation == Read); disabled: - | ALL(Operation != Read) | - | - | `SIEMENS_READ_LENGTH_ONLY_FOR_READ` |
| `Operation` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `SIEMENS_PLC_OPERATION_REQUIRED` |
| `PollingCondition` | metadata; - | visible: -; hidden: ANY(Operation != Read \|\| PollingMode != WaitForValue) | enabled: ALL(Operation == Read && PollingMode == WaitForValue); disabled: - | ANY(Operation != Read \|\| PollingMode != WaitForValue) | - | - | `SIEMENS_POLLING_CONDITION_ONLY_WHEN_WAITING` |
| `PollingInterval` | metadata; - | visible: -; hidden: ANY(Operation != Read \|\| PollingMode != WaitForValue) | enabled: ALL(Operation == Read && PollingMode == WaitForValue); disabled: - | ANY(Operation != Read \|\| PollingMode != WaitForValue) | - | - | `SIEMENS_POLLING_INTERVAL_ONLY_WHEN_WAITING` |
| `PollingMode` | metadata; - | visible: -; hidden: ALL(Operation != Read) | enabled: ALL(Operation == Read); disabled: - | ALL(Operation != Read) | - | - | `SIEMENS_POLLING_ONLY_FOR_READ` |
| `PollingTimeout` | metadata; - | visible: -; hidden: ANY(Operation != Read \|\| PollingMode != WaitForValue) | enabled: ALL(Operation == Read && PollingMode == WaitForValue); disabled: - | ANY(Operation != Read \|\| PollingMode != WaitForValue) | - | - | `SIEMENS_POLLING_TIMEOUT_ONLY_WHEN_WAITING` |
| `PollingValue` | metadata; - | visible: -; hidden: ANY(Operation != Read \|\| PollingMode != WaitForValue) | enabled: ALL(Operation == Read && PollingMode == WaitForValue); disabled: - | ANY(Operation != Read \|\| PollingMode != WaitForValue) | - | - | `SIEMENS_POLLING_VALUE_ONLY_WHEN_WAITING` |
| `ProfileId` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | plc_profile | - | `SIEMENS_PLC_PROFILE_REQUIRED` |
| `WriteValue` | optional; - | visible: -; hidden: ALL(Operation != Write) | enabled: ALL(Operation == Write); disabled: - | ALL(Operation != Write) | - | - | `SIEMENS_WRITE_VALUE_ONLY_FOR_WRITE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`E7E79C3E04BD1C821E2E3A4D44754D997FEA4CC61F033E3CEBDC00962A3B3480`
- `source:ClearVision.Product/src/ClearVision.PlcComm/Siemens/S7AddressParser.cs`
- `source:ClearVision.Product/src/ClearVision.PlcComm/Siemens/SiemensS7Client.cs`
- `source:ClearVision.Product/src/ClearVision.Product.Infrastructure/Operators/KeyedConnectionPool.cs`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`
- `type:ClearVision.Product.Infrastructure.Operators.PlcCommunicationOperatorBase`
- `type:ClearVision.Product.Infrastructure.Operators.PlcOperatorParameterContract`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 单次读写 O(N)，N 为读取元素个数；轮询等待模式 O(K * N)，K 为超时内轮询次数 |
| 典型耗时 (Typical Latency) | 局域网连接复用后单次读写通常 2~12 ms |
| 内存特征 (Memory Profile) | O(N) 报文缓冲，共享基类上限 32 的长连接池 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：未发现同名算子测试入口，建议补充关键路径和边界输入验证。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：当前未发现独立 `ValidateParameters`，主要依赖执行期输入检查和参数读取默认值。

## 适用场景 / Use Cases
- 适合 (Suitable)：与西门子 S7-1200/1500/300/400/200Smart PLC 读写非优化 DB 块（如 DB1.DBW100、DB1.DBD0、DB1.DBX0.0、S7 STRING）、S7-200/Smart V 区（V0.0、VB10、VW100、VD200）及 M/I/Q 区。
- 适合 (Suitable)：配合 WaitForValue 轮询等待 PLC 握手标志位就绪后触发检测并回写 OK/NG 与坐标补偿。
- 不适合 (Not Suitable)：未在 TIA Portal 中关闭“优化的块访问”或未勾选“允许来自远程对象的 PUT/GET 通信访问”的 S7-1200/1500 DB 块。
- 不适合 (Not Suitable)：未在服务端注册 PLC Profile 授权的大块任意原始字节数组批量转储。

## 已知限制 / Known Limitations
1. S7-1200/1500 目标 DB 块必须取消“优化的块访问”并在 CPU 防护与安全中开启 PUT/GET 访问权限。
2. 节点严禁直接传入 IpAddress、Port、CpuType、Rack、Slot、DataType 等裸连接参数，否则触发 PLC_RAW_TARGET_FORBIDDEN。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
4. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 2.0.0 | 2026-12-31 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
