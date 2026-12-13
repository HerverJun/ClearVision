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
| 版本 (Version) | `1.1.1` |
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
该算子用于通过受服务器 PLC 配置约束的 Modbus TCP 读写线圈和保持寄存器。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `受服务端 Profile 管控与引用计数连接池保护的 Modbus TCP 主站通信` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含外部资源访问逻辑，执行结果会受文件系统、网络、PLC、串口或外部服务状态影响。

## 实现策略 / Implementation Strategy
- 核心实现策略：拦截裸 IpAddress/Port/SlaveId 越权参数，通过服务端 ProfileId 授权解析主机、端口、从站 UnitId 与功能码配额；基于带容量上限（默认 32）、10 分钟空闲淘汰与异常自动退役的引用计数连接池及操作信号量串行执行 01/03/06/16 功能码读写。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Data`。
- 参数解析覆盖 6 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `IExecutionResourceProfileResolver.ResolvePlc + NModbus.ModbusFactory.CreateMaster + 引用计数 TCP 连接池租约`
- `OperatorBase.Get*Param(...)`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ProfileId` | PLC Profile | `string` | "" | - | Yes | 服务端预授权的 Modbus TCP 设备 Profile 标识（必填，绑定目标 IP、端口、从站号及寄存器权限）。 |
| `RegisterAddress` | Register Address | `int` | 0 | - | Yes | 零基起始线圈或保持寄存器偏移地址（如 0、100），须在所选 Profile 授权范围内。 |
| `RegisterCount` | Register Count | `int` | 1 | [1, 125] | Yes | 读线圈（ReadCoils）或读保持寄存器（ReadHolding）时连续读取的元素数量（范围 1~125）。 |
| `FunctionCode` | Function Code | `enum` | ReadHolding | ReadCoils/读线圈(01)；ReadHolding/读保持寄存器(03)；WriteSingle/写单个寄存器(06)；WriteMultiple/写多个寄存器(16) | Yes | Modbus 功能码操作类型：支持 01 读线圈、03 读保持寄存器、06 写单寄存器与 16 写多寄存器。 |
| `WriteValue` | Write Value | `string` | "" | - | Yes | 写寄存器时的静态无符号 16 位整数值（0~65535）；写多个寄存器时以英文逗号分隔（如 10,20,30）。 |
| `TimeoutMs` | 超时（ms） | `int` | 5000 | [100, 60000] | Yes | TCP 建连与单次 Modbus 事务读写的超时时间（毫秒，范围 100~60000）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Data` | 数据 | `Any` | No | 写功能码下可选的上游动态写入值（按 Data > JudgmentValue > Value 顺序读取，非空时覆盖静态 WriteValue）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Response` | 响应 | `String` | 读取功能码返回的逗号分隔线圈布尔值或无符号 16 位寄存器十进制序列，或写入成功摘要文本。 |
| `Status` | 状态 | `Boolean` | 本次 Modbus TCP 事务执行成功时输出 true（失败时算子直接返回失败状态）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `FunctionCode` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `MODBUS_FUNCTION_CODE_REQUIRED` |
| `ProfileId` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | plc_profile | - | `MODBUS_PLC_PROFILE_REQUIRED` |
| `RegisterAddress` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | plc_address | - | `MODBUS_REGISTER_ADDRESS_REQUIRED` |
| `RegisterCount` | metadata; - | visible: -; hidden: ANY(FunctionCode == WriteSingle \|\| FunctionCode == WriteMultiple) | enabled: ANY(FunctionCode == ReadCoils \|\| FunctionCode == ReadHolding); disabled: - | ANY(FunctionCode == WriteSingle \|\| FunctionCode == WriteMultiple) | - | - | `MODBUS_REGISTER_COUNT_ONLY_FOR_READ` |
| `WriteValue` | metadata; ANY(FunctionCode == WriteSingle \|\| FunctionCode == WriteMultiple) | visible: -; hidden: ANY(FunctionCode == ReadCoils \|\| FunctionCode == ReadHolding) | enabled: ANY(FunctionCode == WriteSingle \|\| FunctionCode == WriteMultiple); disabled: - | ANY(FunctionCode == ReadCoils \|\| FunctionCode == ReadHolding) | - | - | `MODBUS_WRITE_VALUE_ONLY_FOR_WRITE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`70A3A275048CDEE59B005399D1F42897446311BB030DF5A14E86C229FADCED99`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Protocol` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `SlaveId` | `String` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(N)，N 为读写线圈或 16 位保持寄存器数量（1~125） |
| 典型耗时 (Typical Latency) | 局域网连接复用后通常 1~10 ms |
| 内存特征 (Memory Profile) | O(N) 帧载荷，连接池最多驻留 32 条活跃 TCP 连接 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 5 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：与支持标准 Modbus TCP 的 PLC、IO 模块、温控器或智能仪表读写线圈与 16 位保持寄存器。
- 适合 (Suitable)：通过上游 Data/JudgmentValue 连线动态回写视觉检测状态字或多寄存器测量数据。
- 不适合 (Not Suitable)：串口 RS-485 Modbus RTU 通信（本算子显式拒绝 RTU 协议并返回 MODBUS_RTU_UNSUPPORTED）。
- 不适合 (Not Suitable)：直接读写跨多寄存器拼接的 IEEE754 浮点数或高低字节序重排（写操作仅接收无符号 16 位整数 ushort 序列）。

## 已知限制 / Known Limitations
1. 单次读取寄存器上限为 125 个；WriteSingle 与 WriteMultiple 仅接受 0~65535 无符号 16 位十进制整数（多寄存器用英文逗号分隔）。
2. 发生超时或 Socket/IO 异常时会自动退役并销毁当前池化连接，下次调用时重新建连。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
5. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。
6. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.1 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
