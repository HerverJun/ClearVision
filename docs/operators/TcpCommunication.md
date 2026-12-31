# TCP通信 / TcpCommunication

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `TcpCommunicationOperator` |
| 枚举值 (Enum) | `OperatorType.TcpCommunication` |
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
该算子用于基于服务端 TCP Profile 执行发送与接收通信。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于全局 TCP 设备管理器的 Profile 化收发通信` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：仅引用服务端预配置的权威 TCP Profile，不做裸 IP/Port 连接与复杂内嵌协议解析；支持发送并接收、仅发送与仅接收三种操作模式，支持文本（UTF-8/ASCII/GBK 或跟随 Profile）与 HEX 数据格式，支持 Raw、按行、自定义分隔符与固定字节长度四种断帧方式及可选结束符剥离。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Data`。
- 参数解析覆盖 12 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `ITcpDeviceManager.SendAsync`
- `JsonSerializer.Serialize`
- `OperatorScalarInputHelper.TryNormalizeInputPorts`
- `OperatorScalarInputHelper.UnwrapJsonScalar`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ProfileId` | 通讯 Profile | `string` | "" | - | Yes | 服务端预配置的权威 TCP 通讯 Profile 标识（必填）。 |
| `Operation` | 操作类型 | `enum` | SendAndReceive | SendAndReceive/发送并接收；SendOnly/仅发送；ReceiveOnly/仅接收 | Yes | 选择 TCP 通信操作类型。 |
| `SendData` | 发送内容 | `string` | "" | - | No | 未提供上游 Data 输入时的静态发送内容（文本模式支持 \r、\n、\t、\\ 转义）。 |
| `DataFormat` | 数据格式 | `enum` | Text | Text/文本；Hex/十六进制 | Yes | 收发报文的数据格式。 |
| `Encoding` | 字符编码 | `enum` | Profile | Profile/跟随Profile；UTF8/UTF-8；ASCII；GBK | Yes | 文本模式下的字符编码（Profile 表示跟随所选 TCP Profile 配置）。 |
| `ReceiveEndMode` | 接收结束条件 | `enum` | Profile | Profile/跟随Profile；Raw/自动断帧(Raw)；Line/按行结束；Delimiter/自定义分隔符；FixedLength/固定字节长度 | Yes | 接收响应时的帧结束判定方式。 |
| `Delimiter` | 结束分隔符 | `string` | \r\n | - | No | 自定义分隔符模式下的帧结束标记（支持 \r、\n、\t、\\ 转义）。 |
| `FixedLength` | 固定接收长度 | `int` | 0 | [0, 1048576] | No | 固定字节长度模式下需接收的字节数（1~1048576）。 |
| `StripDelimiter` | 移除结束符 | `bool` | true | - | No | 启用后自动移除按行或自定义分隔符响应末尾的结束符。 |
| `TimeoutMs` | 超时时间(ms) | `int` | 0 | [0, 600000] | No | 单次操作超时时间（毫秒）；0 表示跟随所选 TCP Profile 超时配置。 |
| `DrainBeforeReceive` | 接收前清残留 | `bool` | false | - | No | 启用后在 ReceiveOnly 接收前清空旧缓冲，防止上一周期残留帧污染本次接收结果。 |
| `TargetClientEndpoint` | 目标客户端(Server) | `string` | "" | - | No | 仅 TCP Server 模式有效；可指定目标客户端 IP:Port 或 IP，留空时默认投递至最新连接的客户端。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Data` | 发送数据 | `Any` | No | 可选的上游发送数据；非仅接收模式下非空时优先于静态 SendData 发送（字符串直发，非字符串 JSON 序列化）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Response` | 响应内容 | `String` | 接收并解码后的响应字符串（仅发送模式为空字符串）。 |
| `IsSuccess` | 是否成功 | `Boolean` | 本次 TCP 通信操作是否成功完成。 |
| `BytesReceived` | 接收字节数 | `Integer` | 实际从对端接收到的原始字节数（仅发送模式为 0）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `Delimiter` | metadata; ALL(Operation != SendOnly && ReceiveEndMode == Delimiter) | visible: -; hidden: - | enabled: ALL(Operation != SendOnly && ReceiveEndMode == Delimiter); disabled: - | - | - | - | `TCP_DELIMITER_REQUIRED_FOR_DELIMITER_MODE` |
| `DrainBeforeReceive` | metadata; - | visible: -; hidden: - | enabled: -; disabled: ALL(Operation == SendOnly) | - | - | - | `TCP_DRAIN_DISABLED_FOR_SEND_ONLY` |
| `Encoding` | metadata; - | visible: -; hidden: - | enabled: -; disabled: ALL(DataFormat == Hex) | - | - | - | `TCP_ENCODING_DISABLED_FOR_HEX` |
| `FixedLength` | metadata; ALL(Operation != SendOnly && ReceiveEndMode == FixedLength) | visible: -; hidden: - | enabled: ALL(Operation != SendOnly && ReceiveEndMode == FixedLength); disabled: - | - | - | - | `TCP_FIXED_LENGTH_REQUIRED_FOR_FIXED_LENGTH_MODE` |
| `ProfileId` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | tcp_profile | - | `TCP_PROFILE_REQUIRED` |
| `ReceiveEndMode` | metadata; - | visible: -; hidden: - | enabled: -; disabled: ALL(Operation == SendOnly) | - | - | - | `TCP_RECEIVE_MODE_DISABLED_FOR_SEND_ONLY` |
| `SendData` | optional; - | visible: -; hidden: - | enabled: -; disabled: ALL(Operation == ReceiveOnly) | - | - | - | `TCP_SEND_DATA_DISABLED_FOR_RECEIVE_ONLY` |
| `StripDelimiter` | metadata; - | visible: -; hidden: - | enabled: -; disabled: ANY(Operation == SendOnly \|\| ReceiveEndMode == Profile) | - | - | - | `TCP_STRIP_DELIMITER_DISABLED_FOR_SEND_ONLY_OR_PROFILE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`F88C63F4C605E4FBE77B72BF4DD3010B7413A2D231884BA540A58A8E460ACED6`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`
- `type:ClearVision.Product.Infrastructure.Services.TcpDeviceManager`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(L_req + L_resp)，L_req 与 L_resp 为发送与接收字节数 |
| 典型耗时 (Typical Latency) | 局域网持久连接单次收发通常 1~20 ms（受对端处理时延与 TimeoutMs 约束） |
| 内存特征 (Memory Profile) | O(L_req + L_resp) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 5 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：与工业机器人、扫码器、激光打标机或上位机通过 TCP Client/Server 进行文本或 HEX 报文收发。
- 适合 (Suitable)：结合下游字符串格式化、JSON 提取或条件判断算子实现可组合的协议编解码与流程分支。
- 不适合 (Not Suitable)：未在服务端通讯中心注册 Profile 的临时裸 IP:Port 直连。
- 不适合 (Not Suitable)：西门子 S7、三菱 MC、欧姆龙 FINS、Modbus TCP 等标准工业 PLC 寄存器协议（应使用对应专用算子）。

## 已知限制 / Known Limitations
1. 单帧最大接收长度为 1MB（1048576 字节），超限或半包提前断连会明确失败并断开连接。
2. 复杂响应字段提取与判定应交由下游字符串/JSON/比较算子完成，本算子仅负责可靠收发；TCP Server 模式下留空 TargetClientEndpoint 时默认投递至最新连接的客户端，多客户端场景建议显式指定 TargetClientEndpoint（IP:Port 或 IP）。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 2.0.0 | 2026-12-31 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
