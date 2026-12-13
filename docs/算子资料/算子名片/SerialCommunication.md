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
| 版本 (Version) | `1.1.0` |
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
算法类型以 `基于共享串口池租约与定界符/字节间静默防截断拼包的 RS-232/485 通信` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含外部资源访问逻辑，执行结果会受文件系统、网络、PLC、串口或外部服务状态影响。

## 实现策略 / Implementation Strategy
- 核心实现策略：通过服务端 ProfileId 解析权威物理串口参数（串口号、波特率、数据位、停止位、校验位），从引用计数与独占信号量保护的 SharedPortPool 获取长驻打开的串口租约，发送前清空残留接收缓冲，再结合首包等待（ResponseWaitMs）、帧尾定界符（FrameDelimiter）与字节间静默窗口（InterCharacterTimeoutMs）循环拼包直至完整帧收齐或总超时。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Data`。
- 参数解析覆盖 12 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `IExecutionResourceProfileResolver.ResolveSerial + SharedPortPool(System.IO.Ports.SerialPort) + ReadCompleteResponseAsync`
- `OperatorBase.Get*Param(...)`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ProfileId` | 串口Profile | `string` | "" | - | Yes | 服务端预授权的串口资源 Profile 标识（必填，运行时以此配置的物理端口与串口通信参数为准）。 |
| `PortName` | 串口号 | `string` | COM1 | - | Yes | 串口设备名称（如 Windows 下 COM1 或 Linux 下 /dev/ttyUSB0，受服务端串口 Profile 绑定管控）。 |
| `BaudRate` | 波特率 | `enum` | 9600 | 9600/9600波特；19200/19200波特；38400/38400波特；57600/57600波特；115200/115200波特 | Yes | 串口通信每秒传输符号速率（bps，需与下位机硬件设置一致，运行时由所选 Profile 权威决定）。 |
| `DataBits` | 数据位 | `int` | 8 | [5, 8] | Yes | 每个串口字符帧包含的数据位长度（范围 5~8 位，常规工业设备为 8 位）。 |
| `StopBits` | 停止位 | `enum` | One | One/1；OnePointFive/1.5；Two/2 | Yes | 串口帧尾停止位位数（1 位、1.5 位或 2 位，运行时由所选串口 Profile 权威决定）。 |
| `Parity` | 校验位 | `enum` | None | None/无；Odd/奇校验；Even/偶校验 | Yes | 串口单字节奇偶校验方式（无校验、奇校验或偶校验，运行时由所选串口 Profile 权威决定）。 |
| `SendData` | 发送内容 | `string` | "" | - | Yes | 未提供上游动态输入时发送的静态报文（HEX 模式下填偶数位十六进制字节串，支持空格或连字符分隔）。 |
| `Encoding` | 编码 | `enum` | UTF8 | UTF8/UTF-8编码；ASCII/ASCII编码；HEX/十六进制(HEX) | Yes | 收发报文的字节编解码格式：UTF-8 文本、ASCII 文本或原始十六进制（HEX）字节流。 |
| `TimeoutMs` | 超时(毫秒) | `int` | 3000 | [100, 30000] | Yes | 串口底层读写及单次完整响应帧拼包的最大总超时上限（毫秒，范围 100~30000）。 |
| `ResponseWaitMs` | 响应等待(毫秒) | `int` | 100 | [0, 30000] | Yes | 发送完成后等待下位机返回首个响应字节的最长等待时间（毫秒，0~30000，运行时自动钳制不超过 TimeoutMs）。 |
| `FrameDelimiter` | 帧尾定界符 | `string` | "" | - | Yes | 文本编码模式下的完整响应帧结束标记（支持 \r、\n、\t 转义），命中后缀即刻结束读取返回；HEX 模式下无效。 |
| `InterCharacterTimeoutMs` | 字节间超时(毫秒) | `int` | 15 | [0, 1000] | Yes | 未配置帧尾定界符（或处于 HEX 模式）时判定分片报文收齐的字节间最大静默间隔（毫秒，范围 0~1000）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Data` | 发送数据 | `Any` | No | 可选的上游动态发送内容（按 Data > JudgmentValue > Value 优先级读取，非空时覆盖静态 SendData）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Response` | 接收数据 | `Any` | 解码后的串口响应字符串（HEX 模式下输出以空格分隔的大写十六进制字节串，无回包时为空字符串）。 |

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
- 组合指纹 (Generation Fingerprint)：`F2EB0421F3B80BCA2318045B3CA5949C1FB39DA6ECAA0CF02867A16C1C9445A9`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `BytesReceived` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Port` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Success` | `Any` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(B)，B 为收发报文总字节数，延迟主要由串口波特率传输时间与设备响应延迟决定 |
| 典型耗时 (Typical Latency) | 通常 10~200 ms（取决于波特率、ResponseWaitMs 及字节间静默等待） |
| 内存特征 (Memory Profile) | O(B) MemoryStream 拼包缓冲，每物理端口在共享池中仅维持单一实例 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 10 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：与光源控制器、扫码枪、电子秤、单片机下位机或激光测距仪进行 ASCII/UTF-8 指令或 HEX 二进制帧问答通信。
- 适合 (Suitable)：分片到达的低速 RS-232/485 串口设备完整响应帧可靠拼包（避免首字节到达即半包截断）。
- 不适合 (Not Suitable)：标准 Modbus RTU 寄存器字典映射访问（需手动构造并校验 CRC16 HEX 报文，或改用以太网网关走 Modbus TCP）。
- 不适合 (Not Suitable)：无主从问答节拍、由外部设备全双工高频异步主动推送的无界连续字节流监听。

## 已知限制 / Known Limitations
1. 运行时物理串口号、波特率、数据位、停止位和校验位均以服务端授权的 ProfileId 配置为唯一权威来源，忽略节点本地同名静态字段。
2. 在 HEX 编码模式下，因原始字节流不可按文本编码解析，FrameDelimiter 帧尾定界符不生效，将自动依赖 InterCharacterTimeoutMs 字节间静默超时收齐报文。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
5. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。
6. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
