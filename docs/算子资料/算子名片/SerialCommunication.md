# 串口通信 / SerialCommunication

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `SerialCommunicationOperator` |
| 枚举值 (Enum) | `OperatorType.SerialCommunication` |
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
该算子用于RS-232/485 串口数据收发。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于 KeyedConnectionPool 独占租约与单调超时预算/定界符截断拼包的 RS-232/485 串口通信` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含外部资源访问逻辑，执行结果会受文件系统、网络、PLC、串口或外部服务状态影响。

## 实现策略 / Implementation Strategy
- 核心实现策略：强制通过服务端 ProfileId 解析权威物理串口配置（禁止在节点中直填串口号、波特率、数据位、停止位、校验位），由共享 KeyedConnectionPool 按串口号维护独占串行 I/O 租约并在配置变更、读写超时或超帧长时自动安全关闭与退休重建；支持 SendAndReceive/SendOnly/ReceiveOnly 三种模式、Text(UTF8/ASCII/GBK) 与 Hex 编解码、\r/\n/\t/\\ 转义及行尾追加，接收阶段基于单调时钟总预算、1MB 帧上限与多帧粘包首定界符截断留尾实现可靠防死锁防 OOM 收包。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Data`。
- 参数解析覆盖 10 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `IExecutionResourceProfileResolver.ResolveSerial + KeyedConnectionPool<SerialPort> + ReadCompleteResponseAsync`
- `JsonSerializer.Serialize`
- `OperatorScalarInputHelper.TryNormalizeInputPorts`
- `OperatorScalarInputHelper.UnwrapJsonScalar`
- `OperatorEnumOptionHelper.StripLabel`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ProfileId` | 串口 Profile | `string` | "" | - | Yes | 服务端预授权的串口资源 Profile 标识（必填，物理串口号、波特率、数据位、停止位与校验位均由该 Profile 权威决定）。 |
| `Operation` | 操作类型 | `enum` | SendAndReceive | SendAndReceive/发送并接收；SendOnly/仅发送；ReceiveOnly/仅接收 | Yes | 串口通信操作模式：发送并接收、仅发送或仅接收。 |
| `SendData` | 发送内容 | `string` | "" | - | Yes | 未提供上游动态输入时发送的静态内容（文本模式支持 \r、\n、\t、\\ 转义；十六进制模式填写偶数位十六进制字节串，支持空格、换行、制表符或连字符分隔）。 |
| `DataFormat` | 数据格式 | `enum` | Text | Text/文本；Hex/十六进制 | Yes | 收发数据格式：文本（按所选字符编码编解码）或十六进制（原始字节流，输出统一大写无空格 HEX）。 |
| `Encoding` | 字符编码 | `enum` | UTF8 | UTF8/UTF-8；ASCII；GBK | Yes | 文本数据格式下使用的字符编码（UTF-8、ASCII 或 GBK）。 |
| `LineEnding` | 发送行尾 | `enum` | None | None/无；CR/CR(\r)；LF/LF(\n)；CRLF/CRLF(\r\n) | Yes | 文本发送时自动追加至发送内容末尾的行尾控制符。 |
| `FrameDelimiter` | 接收结束符 | `string` | "" | - | Yes | 接收响应帧的结束定界符（文本模式支持 \r、\n、\t、\\ 转义；十六进制模式填偶数位十六进制字节序列）；命中首次出现位置即截断返回并保留多余尾部。 |
| `TimeoutMs` | 总超时(ms) | `int` | 3000 | [100, 60000] | Yes | 单次串口收发操作的单一总超时上限（毫秒，范围 100~60000）。 |
| `ResponseWaitMs` | 首字节等待(ms) | `int` | 1000 | [50, 60000] | Yes | 等待设备返回首个响应字节的最长时间（毫秒，范围 50~60000，受 TimeoutMs 总预算约束）。 |
| `InterCharacterTimeoutMs` | 字节间静默(ms) | `int` | 30 | [0, 5000] | Yes | 未配置接收结束符时，用于判定分片响应收齐的字节间最大静默间隔（毫秒，范围 0~5000）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Data` | 发送数据 | `Any` | No | 可选的上游动态发送内容（按 Data > JudgmentValue > Value 优先级读取，非空时覆盖静态 SendData；非字符串复合对象自动 JSON 序列化）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Response` | 响应内容 | `String` | 接收到的串口响应内容（Text 模式按所选字符编码解码，Hex 模式输出连续大写十六进制字符串；仅发送模式为空字符串）。 |
| `IsSuccess` | 是否成功 | `Boolean` | 本次串口通信是否执行成功。 |
| `BytesReceived` | 接收字节数 | `Integer` | 本次操作实际接收的完整响应帧原始字节数（仅发送模式为 0）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `Encoding` | metadata; - | visible: -; hidden: ALL(DataFormat == Hex) | enabled: -; disabled: ALL(DataFormat == Hex) | ALL(DataFormat == Hex) | - | - | `SERIAL_ENCODING_DISABLED_IN_HEX_FORMAT` |
| `FrameDelimiter` | optional; - | visible: -; hidden: ALL(Operation == SendOnly) | enabled: -; disabled: ALL(Operation == SendOnly) | ALL(Operation == SendOnly) | - | - | `SERIAL_RECEIVE_PARAM_DISABLED_IN_SEND_ONLY` |
| `InterCharacterTimeoutMs` | metadata; - | visible: -; hidden: ALL(Operation == SendOnly) | enabled: -; disabled: ALL(Operation == SendOnly) | ALL(Operation == SendOnly) | - | - | `SERIAL_RECEIVE_PARAM_DISABLED_IN_SEND_ONLY` |
| `LineEnding` | metadata; - | visible: -; hidden: ANY(Operation == ReceiveOnly \|\| DataFormat == Hex) | enabled: -; disabled: ANY(Operation == ReceiveOnly \|\| DataFormat == Hex) | ANY(Operation == ReceiveOnly \|\| DataFormat == Hex) | - | - | `SERIAL_LINE_ENDING_ONLY_FOR_TEXT_SEND` |
| `ProfileId` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | serial_profile | - | `SERIAL_PROFILE_REQUIRED` |
| `ResponseWaitMs` | metadata; - | visible: -; hidden: ALL(Operation == SendOnly) | enabled: -; disabled: ALL(Operation == SendOnly) | ALL(Operation == SendOnly) | - | - | `SERIAL_RECEIVE_PARAM_DISABLED_IN_SEND_ONLY` |
| `SendData` | optional; - | visible: -; hidden: ALL(Operation == ReceiveOnly) | enabled: -; disabled: ALL(Operation == ReceiveOnly) | ALL(Operation == ReceiveOnly) | - | Data | `SERIAL_SEND_DATA_DISABLED_IN_RECEIVE_ONLY` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`35A317DED363FB7777FB9633B003682185272B0AF25CA23D7172B7323BDCA93E`
- `source:ClearVision.Product/src/ClearVision.Product.Infrastructure/Operators/KeyedConnectionPool.cs`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(B)，B 为单次收发报文总字节数（受 1MB MaxFrameBytes 硬上限保护） |
| 典型耗时 (Typical Latency) | 通常 10~200 ms（取决于波特率、首字节等待及字节间静默窗口） |
| 内存特征 (Memory Profile) | O(B) 有界 MemoryStream 拼包缓冲（上限 1MB），每物理串口在共享池中最多维持单一活跃实例 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 13 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：与光源控制器、扫码枪、电子秤、单片机下位机或激光测距仪进行 UTF-8/ASCII/GBK 文本或 HEX 二进制帧收发通信。
- 适合 (Suitable)：分片到达或多帧粘包的 RS-232/485 串口设备可靠定界符截断与字节间静默拼包。
- 不适合 (Not Suitable)：标准 Modbus RTU 寄存器字典映射访问（需手动构造并校验 CRC16 HEX 报文，或改用以太网网关走 Modbus TCP）。
- 不适合 (Not Suitable)：超过 1MB 单帧载荷的高吞吐无界连续流传输。

## 已知限制 / Known Limitations
1. 运行时物理串口号、波特率、数据位、停止位和校验位均以服务端授权的 ProfileId 配置为唯一权威来源，传入旧裸连接参数将被参数校验直接拒绝。
2. 单帧接收硬上限为 1MB（1048576 字节），超限时将中止读取并强制重置串口连接以防内存溢出。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
4. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 2.0.0 | 2026-12-26 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
