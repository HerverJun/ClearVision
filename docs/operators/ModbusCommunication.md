# Modbus TCP通信 / ModbusCommunication

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ModbusCommunicationOperator` |
| 枚举值 (Enum) | `OperatorType.ModbusCommunication` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:Communication`, `分类显示:通信`, `生命周期:Stable`, `算法类型:第三方SDK` |

## 算法原理 / Algorithm Principle
该算子用于通过受服务器 PLC Profile 管控的 Modbus TCP 异步读写线圈、离散输入与多类型寄存器。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于 KeyedConnectionPool 统一连接池与 IByteTransform 字节序编解码的异步 Modbus TCP 通信` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含外部资源访问逻辑，执行结果会受文件系统、网络、PLC、串口或外部服务状态影响。

## 实现策略 / Implementation Strategy
- 核心实现策略：拦截裸 IpAddress/Port/SlaveId 与退役 RTU 参数，通过服务端 ProfileId 解析端点、UnitId、DataType 与 ByteOrder；依托大小写不敏感池键 MODBUS:{host}:{port} 的 KeyedConnectionPool 串行复用连接，对超过单帧协议上限（读 125 寄存器 / 2000 线圈，写 123 寄存器 / 1968 线圈）的批量请求自动分帧拆包收发并按完整数据体统一解码，单次链接超时令牌覆盖等锁/建连/异步收发并传播外部取消，从站 SlaveException 保留健康连接不退池。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Data`。
- 参数解析覆盖 6 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `IExecutionResourceProfileResolver.ResolvePlc + KeyedConnectionPool<ModbusTcpConnection> + NModbus 异步主站 API + IByteTransform`
- `OperatorScalarInputHelper.TryNormalizeInputPorts`
- `OperatorEnumOptionHelper.StripLabel`
- `OperatorScalarInputHelper.UnwrapJsonScalar`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ProfileId` | PLC Profile | `string` | "" | - | Yes | 服务端预授权的 Modbus TCP 设备 Profile 标识（必填，绑定目标 IP、端口、从站号、字节序及寄存器权限）。 |
| `RegisterAddress` | Register Address | `int` | 0 | [0, 65535] | Yes | 零基起始线圈或寄存器地址（0~65535），须在所选 Profile 授权范围内。 |
| `RegisterCount` | Register Count | `int` | 1 | [1, 65535] | Yes | 读功能码连续读取的元素数量（1~65535，超过单帧 2000 线圈 / 125 寄存器时自动分帧读取，且受 Profile MaxElementCount 与 65535 地址边界限制）。 |
| `FunctionCode` | Function Code | `enum` | ReadHolding | ReadHolding/读取保持寄存器(03)；ReadInputRegisters/读取输入寄存器(04)；ReadCoils/读取线圈(01)；ReadDiscreteInputs/读取离散输入(02)；WriteSingle/写单个值(线圈05/寄存器06)；WriteMultiple/写多个值(线圈15/寄存器16) | Yes | Modbus TCP 功能码操作类型：支持 01/02/03/04 读取及 05/06/15/16 写入。 |
| `WriteValue` | Write Value | `string` | "" | - | Yes | 写操作静态值；多值以英文逗号分隔，按绑定 DataType 与 Profile ByteOrder 编码。 |
| `TimeoutMs` | 超时（ms） | `int` | 5000 | [100, 60000] | Yes | 等锁、建连与单次 Modbus 事务的总超时时间（毫秒，范围 100~60000）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Data` | 数据 | `Any` | No | 写功能码下可选的上游动态写入值（按 JudgmentValue > Value > Data 顺序读取，非空时覆盖静态 WriteValue）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Response` | 响应 | `String` | 读取功能码按 Profile DataType 与 ByteOrder 解码后的文本结果，或写入成功摘要文本。 |
| `Status` | 状态 | `Boolean` | 本次 Modbus TCP 事务执行成功时输出 true（失败时算子直接返回失败状态）。 |
| `Value` | 解析值 | `Any` | 读取功能码解码后的强类型值或数组；写入功能码下为写入后的值或数组。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `FunctionCode` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `MODBUS_FUNCTION_CODE_REQUIRED` |
| `ProfileId` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | plc_profile | - | `MODBUS_PLC_PROFILE_REQUIRED` |
| `RegisterAddress` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | plc_address | - | `MODBUS_REGISTER_ADDRESS_REQUIRED` |
| `RegisterCount` | metadata; - | visible: -; hidden: ANY(FunctionCode == WriteSingle \|\| FunctionCode == WriteMultiple) | enabled: ANY(FunctionCode == ReadCoils \|\| FunctionCode == ReadDiscreteInputs \|\| FunctionCode == ReadHolding \|\| FunctionCode == ReadInputRegisters); disabled: - | ANY(FunctionCode == WriteSingle \|\| FunctionCode == WriteMultiple) | - | - | `MODBUS_REGISTER_COUNT_ONLY_FOR_READ` |
| `WriteValue` | metadata; ANY(FunctionCode == WriteSingle \|\| FunctionCode == WriteMultiple) | visible: -; hidden: ANY(FunctionCode == ReadCoils \|\| FunctionCode == ReadDiscreteInputs \|\| FunctionCode == ReadHolding \|\| FunctionCode == ReadInputRegisters) | enabled: ANY(FunctionCode == WriteSingle \|\| FunctionCode == WriteMultiple); disabled: - | ANY(FunctionCode == ReadCoils \|\| FunctionCode == ReadDiscreteInputs \|\| FunctionCode == ReadHolding \|\| FunctionCode == ReadInputRegisters) | - | - | `MODBUS_WRITE_VALUE_ONLY_FOR_WRITE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`631245AE2E36FDD1316AA543F551443927BED4C2BC9CE01EE5DC1DA287EAB635`
- `source:ClearVision.Product/src/ClearVision.Product.Infrastructure/Operators/KeyedConnectionPool.cs`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(N)，N 为读写线圈或寄存器数量（超单帧自动分片） |
| 典型耗时 (Typical Latency) | 局域网连接复用后通常 1~10 ms |
| 内存特征 (Memory Profile) | O(N) 帧载荷，共享上限 32 条连接并按 10 分钟空闲自动回收 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：与支持标准 Modbus TCP 的 PLC、IO 模块、温控器或智能仪表读写线圈、离散输入与 16/32/64 位寄存器。
- 适合 (Suitable)：通过上游 JudgmentValue/Value/Data 动态回写检测判定、整数或 IEEE754 浮点数。
- 不适合 (Not Suitable)：串口 RS-485 Modbus RTU 通信（显式拒绝 RTU 并返回 MODBUS_RTU_UNSUPPORTED）。

## 已知限制 / Known Limitations
1. 单帧协议请求上限为读 2000 线圈 / 125 寄存器、写 1968 线圈 / 123 寄存器（超限时算子自动分帧拆包，总体受 Profile MaxElementCount 与 0..65535 地址边界约束）；WriteSingle 不支持多寄存器类型。
2. 网络 IO/Socket/超时故障自动退役连接，从站业务异常码 (SlaveException) 复用现有连接。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
4. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。
5. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 2.0.0 | 2026-12-31 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
