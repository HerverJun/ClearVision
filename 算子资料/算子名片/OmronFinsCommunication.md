# 欧姆龙FINS通信 / OmronFinsCommunication

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `OmronFinsCommunicationOperator` |
| 枚举值 (Enum) | `OperatorType.OmronFinsCommunication` |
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
该算子用于欧姆龙FINS/TCP协议PLC读写通信（CP1H/CJ2M/NJ/NX）。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于自研 PlcComm 协议栈与统一连接池的欧姆龙 FINS/TCP 受控通信` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含外部资源访问逻辑，执行结果会受文件系统、网络、PLC、串口或外部服务状态影响。

## 实现策略 / Implementation Strategy
- 核心实现策略：拦截裸 IP/Port/DataType 参数，经服务端 ProfileId 授权解析 FINS/TCP 目标地址、数据类型、字序与元素上限；支持 16B 握手拒绝速返、超单帧自动分片、奇数字符串字对齐写入、多元素数组读取，以及休眠在锁外的轮询等待读取。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Data`。
- 参数解析覆盖 10 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `IExecutionResourceProfileResolver.ResolvePlc + PlcClientFactory.CreateOmronFins + FinsAddressParser + KeyedConnectionPool`
- `PlcClientFactory.CreateOmronFins`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ProfileId` | PLC Profile | `string` | "" | - | Yes | 服务端预授权的欧姆龙 FINS PLC Profile 标识（必填，决定连接参数、节点地址与数据类型绑定）。 |
| `Address` | PLC地址 | `string` | DM100 | - | Yes | 欧姆龙 FINS 存储区地址（如 DM100、CIO10.00、WR20、HR0），须在 Profile 白名单内。 |
| `Length` | 读取长度 | `int` | 1 | [1, 999] | Yes | Read 模式下连续读取的字或位元素长度（范围 1~999，受服务端 Profile 最大元素配额限制）。 |
| `Operation` | 操作 | `enum` | Read | Read/读取；Write/写入 | Yes | FINS 通信操作类型：Read 读取存储区数据，Write 向存储区写入数据。 |
| `WriteValue` | 写入值 | `string` | "" | - | Yes | Write 模式下当无上游动态输入时使用的静态待写入值文本（不可为空白）。 |
| `PollingMode` | 轮询模式 | `enum` | None | None/不等待；WaitForValue/等待指定值 | Yes | 读取时是否启用轮询等待 |
| `PollingCondition` | 等待条件 | `enum` | Equal | Equal/等于；NotEqual/不等于；GreaterThan/大于；LessThan/小于；GreaterOrEqual/大于等于；LessOrEqual/小于等于 | Yes | 等待的条件类型 |
| `PollingValue` | 等待值 | `string` | 1 | - | Yes | 等待的目标值（如触发信号值） |
| `PollingTimeout` | 等待超时(ms) | `int` | 30000 | [100, 300000] | Yes | 最长等待时间（毫秒，范围 100~300000） |
| `PollingInterval` | 轮询间隔(ms) | `int` | 50 | [10, 5000] | Yes | 每次读取间隔（毫秒，范围 10~5000） |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Data` | 数据 | `Any` | No | 写操作时可选的上游动态数据输入（按 JudgmentValue > Value > Data 优先级覆盖静态写入值）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Response` | 响应 | `String` | 从欧姆龙 PLC 读取并按授权类型解码后的标量/数组/字符串文本，或写入成功回显的文本值。 |
| `Status` | 状态 | `Boolean` | 本次欧姆龙 FINS/TCP 读写或轮询等待是否成功完成。 |
| `Value` | 解析值 | `Any` | 读取操作解码后的强类型标量/数组/字符串，或写入操作回显的值。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `Address` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | plc_address | - | `OMRON_PLC_ADDRESS_REQUIRED` |
| `Length` | metadata; - | visible: -; hidden: ALL(Operation != Read) | enabled: ALL(Operation == Read); disabled: - | ALL(Operation != Read) | - | - | `OMRON_READ_LENGTH_ONLY_FOR_READ` |
| `Operation` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `OMRON_PLC_OPERATION_REQUIRED` |
| `PollingCondition` | metadata; - | visible: -; hidden: ANY(Operation != Read \|\| PollingMode != WaitForValue) | enabled: ALL(Operation == Read && PollingMode == WaitForValue); disabled: - | ANY(Operation != Read \|\| PollingMode != WaitForValue) | - | - | `OMRON_POLLING_CONDITION_ONLY_WHEN_WAITING` |
| `PollingInterval` | metadata; - | visible: -; hidden: ANY(Operation != Read \|\| PollingMode != WaitForValue) | enabled: ALL(Operation == Read && PollingMode == WaitForValue); disabled: - | ANY(Operation != Read \|\| PollingMode != WaitForValue) | - | - | `OMRON_POLLING_INTERVAL_ONLY_WHEN_WAITING` |
| `PollingMode` | metadata; - | visible: -; hidden: ALL(Operation != Read) | enabled: ALL(Operation == Read); disabled: - | ALL(Operation != Read) | - | - | `OMRON_POLLING_ONLY_FOR_READ` |
| `PollingTimeout` | metadata; - | visible: -; hidden: ANY(Operation != Read \|\| PollingMode != WaitForValue) | enabled: ALL(Operation == Read && PollingMode == WaitForValue); disabled: - | ANY(Operation != Read \|\| PollingMode != WaitForValue) | - | - | `OMRON_POLLING_TIMEOUT_ONLY_WHEN_WAITING` |
| `PollingValue` | metadata; - | visible: -; hidden: ANY(Operation != Read \|\| PollingMode != WaitForValue) | enabled: ALL(Operation == Read && PollingMode == WaitForValue); disabled: - | ANY(Operation != Read \|\| PollingMode != WaitForValue) | - | - | `OMRON_POLLING_VALUE_ONLY_WHEN_WAITING` |
| `ProfileId` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | plc_profile | - | `OMRON_PLC_PROFILE_REQUIRED` |
| `WriteValue` | optional; - | visible: -; hidden: ALL(Operation != Write) | enabled: ALL(Operation == Write); disabled: - | ALL(Operation != Write) | - | - | `OMRON_WRITE_VALUE_ONLY_FOR_WRITE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`C71E41226052B88415BAD1B08F18C98D4518B353596CF4ACB7561E19F442AB05`
- `source:ClearVision.Product/src/ClearVision.PlcComm/Omron/FinsAddressParser.cs`
- `source:ClearVision.Product/src/ClearVision.PlcComm/Omron/FinsFrameBuilder.cs`
- `source:ClearVision.Product/src/ClearVision.PlcComm/Omron/OmronFinsClient.cs`
- `source:ClearVision.Product/src/ClearVision.Product.Infrastructure/Operators/KeyedConnectionPool.cs`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`
- `type:ClearVision.Product.Infrastructure.Operators.PlcCommunicationOperatorBase`
- `type:ClearVision.Product.Infrastructure.Operators.PlcOperatorParameterContract`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 单次读写 O(N)，N 为读取通道字/位数；轮询模式 O(K * N) |
| 典型耗时 (Typical Latency) | 局域网单次读写通常 2~15 ms（FINS 握手复用后） |
| 内存特征 (Memory Profile) | O(N) 报文缓冲，共享基类上限 32 的长连接池 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：未发现同名算子测试入口，建议补充关键路径和边界输入验证。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：当前未发现独立 `ValidateParameters`，主要依赖执行期输入检查和参数读取默认值。

## 适用场景 / Use Cases
- 适合 (Suitable)：与欧姆龙 CP1H、CJ2M、CS1、NJ/NX 系列 PLC 通过 FINS/TCP 读写 DM/CIO/WR/HR/EM 等存储区。
- 适合 (Suitable)：在读操作下启用轮询等待模式同步监听欧姆龙 PLC 拍照请求寄存器。
- 不适合 (Not Suitable)：欧姆龙 FINS/UDP 无连接广播或未在服务端配置 Profile 授权白名单的裸端点访问。
- 不适合 (Not Suitable)：EtherNet/IP CIP 标签名原生符号寻址（本算子按 FINS 存储区地址寻址）。

## 已知限制 / Known Limitations
1. 禁止在节点参数中携带 IpAddress、Port、UseGlobalFallback 或 DataType，否则触发 PLC_RAW_TARGET_FORBIDDEN。
2. 轮询超时超过 PollingTimeout 时将直接返回 PLC_POLLING_TIMEOUT 失败状态。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
4. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 2.0.0 | 2026-12-25 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
