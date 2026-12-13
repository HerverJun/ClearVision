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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:Communication`, `分类显示:通信`, `生命周期:Stable`, `算法类型:自研` |

## 算法原理 / Algorithm Principle
该算子用于TCP/IP网络通信。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于全局 TCP 设备管理器的模板报文渲染、多模式结构化响应解析与判定` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：禁止节点直填裸 IP/Port/Mode，强制引用服务端权威 TCP/机器人通讯 Profile；支持 {Field.SubField} 模板渲染或上游动态/静态负载拼装（可选解码 \r/\n/\xHH 转义），经 ITcpDeviceManager 发送并等待响应后，依次执行起止帧标记裁剪、JSONPath/键值对/正则/分隔符/定宽结构化提取、必需字段核验及期望/拒绝规则判定。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Data`。
- 参数解析覆盖 33 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `ITcpDeviceManager.SendAsync + 占位符 PayloadTemplate 渲染 + NormalizeResponse + 6 模式结构化解析与期望/拒绝匹配`
- `OperatorBase.Get*Param(...)`
- `JsonDocument.Parse`
- `JsonSerializer.Serialize`
- `TcpCommunicationConfigValidator.ValidateProfileForOperation`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ProfileId` | 全局Profile | `string` | "" | - | Yes | 全局 TCP/机器人设备管理器中预配置的权威连接 Profile 标识（必填，禁止直填裸 IP 与端口）。 |
| `SendData` | 发送数据 | `string` | "" | - | Yes | 未配置 PayloadTemplate 时使用的静态发送报文（启用 UseFixedSendData 或无上游 Data 输入时生效）。 |
| `UseFixedSendData` | 固定发送数据 | `bool` | false | - | Yes | 未配置报文模板时，设为 true 强制发送静态 SendData 而忽略上游 Data 端口输入。 |
| `PayloadTemplate` | 报文模板 | `string` | "" | - | Yes | 支持 {Data}、{Field.SubField} 占位符的动态请求报文模板；非空时优先于 SendData 掌控发送内容生成。 |
| `DecodeEscapeSequences` | 解码转义序列 | `bool` | false | - | Yes | 启用后解析发送报文、分隔符和匹配条件中的 \r、\n、\xHH 等转义序列。 |
| `WaitResponse` | 等待响应 | `bool` | true | - | Yes | 发送报文后是否阻塞等待对端返回响应帧；关闭时仅执行单向发送并跳过后续响应解析与匹配。 |
| `ResponseTimeoutMs` | 响应超时(ms) | `int` | 5000 | [100, 600000] | Yes | 启用 WaitResponse 时等待对端返回响应帧的最大超时时间（毫秒，范围 100~600000）。 |
| `FailOnUnresolvedPayloadPlaceholder` | 报文占位符未解析时失败 | `bool` | true | - | Yes | 启用后，请求报文模板中存在未解析占位符时执行失败。 |
| `FailOnParseError` | 解析错误时失败 | `bool` | false | - | Yes | 启用后，响应解析失败时执行失败。 |
| `FailOnUnexpectedResponse` | 非预期响应时失败 | `bool` | false | - | Yes | 启用后，响应未满足期望或命中拒绝条件时执行失败。 |
| `ResponseParseMode` | 响应解析模式 | `enum` | None | None/无；JsonPath/JSON路径；KeyValue/键值对解析；Regex/正则；Delimited/分隔符解析；FixedWidth/固定宽度解析 | Yes | 选择响应解析方式：不解析、JSON路径、键值对、正则、分隔符或固定宽度。 |
| `ResponseFieldName` | 响应字段名 | `string` | "" | - | Yes | 单字段解析目标，例如 JSONPath 或解析字段名。 |
| `ResponseFieldNames` | 响应字段名列表 | `string` | "" | - | Yes | 多字段解析名称列表，通常用逗号分隔。 |
| `RequiredResponseFields` | 必需响应字段 | `string` | "" | - | Yes | 必需响应字段列表，缺失时记录 MissingResponseFields。 |
| `ResponseFieldWidths` | 响应字段宽度 | `string` | "" | - | Yes | 固定宽度解析时每个字段的字符宽度列表。 |
| `ResponseRegexPattern` | 响应正则表达式 | `string` | "" | - | Yes | 正则解析或正则匹配使用的表达式。 |
| `ResponseRegexIgnoreCase` | 响应正则忽略大小写 | `bool` | false | - | Yes | 启用后，响应正则解析忽略大小写。 |
| `ResponseKeyValuePairDelimiter` | 响应键值对分隔符 | `string` | ; | - | Yes | 键值对响应中不同键值对之间的主分隔符。 |
| `ResponseKeyValuePairDelimiters` | 附加键值对分隔符 | `string` | "" | - | Yes | 键值对响应的附加分隔符，多个值用 \| 分隔。 |
| `ResponseKeyValueSeparator` | 响应键值分隔符 | `string` | = | - | Yes | 键和值之间的主分隔符。 |
| `ResponseKeyValueSeparators` | 附加键值分隔符 | `string` | "" | - | Yes | 键和值之间的附加分隔符，多个值用 \| 分隔。 |
| `ResponseDelimiter` | 响应分隔符 | `string` | , | - | Yes | 分隔符解析时使用的主分隔符。 |
| `ResponseDelimiters` | 附加响应分隔符 | `string` | "" | - | Yes | 分隔符解析时使用的附加分隔符，多个值用 \| 分隔。 |
| `ResponseIndex` | 响应字段索引 | `int` | 0 | [0, 4096] | Yes | 分隔符解析时选取的字段索引，从 0 开始。 |
| `TrimResponseBeforeParse` | 解析前裁剪响应 | `bool` | false | - | Yes | 解析前先裁剪响应两端空白字符。 |
| `ResponseStartMarker` | 响应起始标记 | `string` | "" | - | Yes | 响应帧起始标记，配置后仅截取标记后的内容。 |
| `ResponseEndMarker` | 响应结束标记 | `string` | "" | - | Yes | 响应帧结束标记，配置后仅截取标记前的内容。 |
| `FailOnMissingResponseFrame` | 缺失响应帧时失败 | `bool` | false | - | Yes | 启用后，响应未找到配置的起止标记时执行失败。 |
| `ExpectedResponse` | 期望响应 | `string` | "" | - | Yes | 期望响应内容；配置后用于判断响应是否通过。 |
| `RejectedResponse` | 拒绝响应 | `string` | "" | - | Yes | 拒绝响应内容；命中后 ResponseAccepted 为 false。 |
| `ResponseMatchMode` | 响应匹配模式 | `enum` | Contains | Contains/包含；Equals/等于；StartsWith/开头匹配；EndsWith/结尾匹配；Regex/正则 | Yes | 响应判断方式：包含、等于、开头、结尾或正则。 |
| `ResponseMatchIgnoreCase` | 响应匹配忽略大小写 | `bool` | false | - | Yes | 启用后，期望/拒绝响应匹配忽略大小写。 |
| `ResponseMatchSource` | 响应匹配来源 | `enum` | Response | Response/原始响应；NormalizedResponse/归一化响应；ParsedValue/解析值 | Yes | 选择响应判断的数据来源：原始响应、归一化响应或解析值。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Data` | 数据 | `Any` | No | 可选的上游输入载荷；用于直接作为发送文本（未启用固定发送数据时），或为 PayloadTemplate 提供 {Data} 及子字段占位符数据源。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Response` | 响应 | `String` | 从 TCP 设备接收到的未经裁剪的原始响应字符串（不等待响应时为空）。 |
| `Status` | 状态 | `Boolean` | 综合通信状态：底层收发成功、满足解析策略且响应判定通过（ResponseAccepted=true）时为 true。 |
| `NormalizedResponse` | 归一化响应 | `String` | 经可选空白裁剪与 ResponseStartMarker/ResponseEndMarker 帧起止标记截取后的归一化响应文本。 |
| `RequestPayload` | 请求报文 | `String` | 经模板渲染与可选转义序列解码后实际发往对端的最终请求报文字符串。 |
| `ParseSuccess` | 解析成功 | `Boolean` | 按配置的 ResponseParseMode 解析响应且所有 RequiredResponseFields 均存在时为 true。 |
| `ParsedValue` | 解析值 | `Any` | 结构化响应解析提取出的主目标字段值（不解析模式下等于归一化响应文本）。 |
| `ParsedFields` | 解析字段 | `Any` | 结构化响应解析提取出的全部命名字段字典（Dictionary<string, object>，忽略键名大小写）。 |
| `ParseError` | 解析错误 | `String` | 响应结构化解析失败或缺少必需响应字段时的错误诊断文本；成功时为空字符串。 |
| `MissingResponseFields` | 缺失响应字段 | `Any` | 在 RequiredResponseFields 中声明但实际响应解析结果中缺失的字段名列表。 |
| `ResponseAccepted` | 响应通过 | `Boolean` | 响应内容是否同时满足 ExpectedResponse 期望匹配且未命中 RejectedResponse 拒绝匹配。 |
| `ResponseMatchError` | 响应匹配错误 | `String` | 响应未满足期望条件、命中拒绝条件或匹配正则异常时的诊断说明；通过时为空字符串。 |
| `ResponseMatchValue` | 响应匹配值 | `String` | 按 ResponseMatchSource 选定并实际参与期望/拒绝规则比对的源文本值。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `ExpectedResponse` | optional; - | visible: -; hidden: - | enabled: ALL(WaitResponse == true); disabled: - | - | - | - | `TCP_EXPECTED_RESPONSE_ONLY_WHEN_WAITING` |
| `FailOnMissingResponseFrame` | metadata; - | visible: -; hidden: - | enabled: ALL(WaitResponse == true); disabled: - | - | - | - | `TCP_RESPONSE_FRAME_POLICY_ONLY_WHEN_WAITING` |
| `FailOnParseError` | metadata; - | visible: -; hidden: - | enabled: ALL(WaitResponse == true); disabled: - | - | - | - | `TCP_PARSE_FAILURE_POLICY_ONLY_WHEN_WAITING` |
| `FailOnUnexpectedResponse` | metadata; - | visible: -; hidden: - | enabled: ALL(WaitResponse == true); disabled: - | - | - | - | `TCP_RESPONSE_FAILURE_POLICY_ONLY_WHEN_WAITING` |
| `ProfileId` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | tcp_profile | - | `TCP_PROFILE_REQUIRED` |
| `RejectedResponse` | optional; - | visible: -; hidden: - | enabled: ALL(WaitResponse == true); disabled: - | - | - | - | `TCP_REJECTED_RESPONSE_ONLY_WHEN_WAITING` |
| `RequiredResponseFields` | optional; - | visible: -; hidden: - | enabled: ALL(WaitResponse == true); disabled: - | - | - | - | `TCP_REQUIRED_RESPONSE_FIELDS_ONLY_WHEN_WAITING` |
| `ResponseDelimiter` | metadata; ALL(WaitResponse == true && ResponseParseMode == Delimited) | visible: -; hidden: - | enabled: ALL(WaitResponse == true && ResponseParseMode == Delimited); disabled: - | - | - | - | `TCP_DELIMITER_ONLY_FOR_DELIMITED_PARSE` |
| `ResponseDelimiters` | metadata; ALL(WaitResponse == true && ResponseParseMode == Delimited) | visible: -; hidden: - | enabled: ALL(WaitResponse == true && ResponseParseMode == Delimited); disabled: - | - | - | - | `TCP_DELIMITERS_ONLY_FOR_DELIMITED_PARSE` |
| `ResponseEndMarker` | optional; - | visible: -; hidden: - | enabled: ALL(WaitResponse == true); disabled: - | - | - | - | `TCP_RESPONSE_FRAME_ONLY_WHEN_WAITING` |
| `ResponseFieldName` | optional; - | visible: -; hidden: - | enabled: ALL(WaitResponse == true && ResponseParseMode != None); disabled: - | - | - | - | `TCP_RESPONSE_FIELD_ONLY_WHEN_PARSING` |
| `ResponseFieldNames` | optional; - | visible: -; hidden: - | enabled: ALL(WaitResponse == true); ANY(ResponseParseMode == Delimited \|\| ResponseParseMode == FixedWidth); disabled: - | - | - | - | `TCP_RESPONSE_FIELD_NAMES_ONLY_FOR_POSITIONAL_PARSE` |
| `ResponseFieldWidths` | metadata; ALL(WaitResponse == true && ResponseParseMode == FixedWidth) | visible: -; hidden: - | enabled: ALL(WaitResponse == true && ResponseParseMode == FixedWidth); disabled: - | - | - | - | `TCP_FIXED_WIDTHS_REQUIRED_FOR_FIXED_WIDTH_PARSE` |
| `ResponseIndex` | metadata; - | visible: -; hidden: - | enabled: ALL(WaitResponse == true); ANY(ResponseParseMode == Delimited \|\| ResponseParseMode == FixedWidth); disabled: - | - | - | - | `TCP_RESPONSE_INDEX_ONLY_FOR_POSITIONAL_PARSE` |
| `ResponseKeyValuePairDelimiter` | metadata; ALL(WaitResponse == true && ResponseParseMode == KeyValue) | visible: -; hidden: - | enabled: ALL(WaitResponse == true && ResponseParseMode == KeyValue); disabled: - | - | - | - | `TCP_KEY_VALUE_PAIR_DELIMITER_ONLY_FOR_KEY_VALUE_PARSE` |
| `ResponseKeyValuePairDelimiters` | metadata; ALL(WaitResponse == true && ResponseParseMode == KeyValue) | visible: -; hidden: - | enabled: ALL(WaitResponse == true && ResponseParseMode == KeyValue); disabled: - | - | - | - | `TCP_KEY_VALUE_PAIR_DELIMITERS_ONLY_FOR_KEY_VALUE_PARSE` |
| `ResponseKeyValueSeparator` | metadata; ALL(WaitResponse == true && ResponseParseMode == KeyValue) | visible: -; hidden: - | enabled: ALL(WaitResponse == true && ResponseParseMode == KeyValue); disabled: - | - | - | - | `TCP_KEY_VALUE_SEPARATOR_ONLY_FOR_KEY_VALUE_PARSE` |
| `ResponseKeyValueSeparators` | metadata; ALL(WaitResponse == true && ResponseParseMode == KeyValue) | visible: -; hidden: - | enabled: ALL(WaitResponse == true && ResponseParseMode == KeyValue); disabled: - | - | - | - | `TCP_KEY_VALUE_SEPARATORS_ONLY_FOR_KEY_VALUE_PARSE` |
| `ResponseMatchIgnoreCase` | metadata; - | visible: -; hidden: - | enabled: ALL(WaitResponse == true); disabled: - | - | - | - | `TCP_RESPONSE_MATCH_ONLY_WHEN_WAITING` |
| `ResponseMatchMode` | metadata; - | visible: -; hidden: - | enabled: ALL(WaitResponse == true); disabled: - | - | - | - | `TCP_RESPONSE_MATCH_ONLY_WHEN_WAITING` |
| `ResponseMatchSource` | metadata; - | visible: -; hidden: - | enabled: ALL(WaitResponse == true); disabled: - | - | - | - | `TCP_RESPONSE_MATCH_ONLY_WHEN_WAITING` |
| `ResponseParseMode` | metadata; - | visible: -; hidden: - | enabled: ALL(WaitResponse == true); disabled: - | - | - | - | `TCP_RESPONSE_PARSE_ONLY_WHEN_WAITING` |
| `ResponseRegexIgnoreCase` | metadata; - | visible: -; hidden: - | enabled: ALL(WaitResponse == true && ResponseParseMode == Regex); disabled: - | - | - | - | `TCP_REGEX_OPTIONS_ONLY_FOR_REGEX_PARSE` |
| `ResponseRegexPattern` | metadata; ALL(WaitResponse == true && ResponseParseMode == Regex) | visible: -; hidden: - | enabled: ALL(WaitResponse == true && ResponseParseMode == Regex); disabled: - | - | - | - | `TCP_REGEX_PATTERN_REQUIRED_FOR_REGEX_PARSE` |
| `ResponseStartMarker` | optional; - | visible: -; hidden: - | enabled: ALL(WaitResponse == true); disabled: - | - | - | - | `TCP_RESPONSE_FRAME_ONLY_WHEN_WAITING` |
| `ResponseTimeoutMs` | metadata; - | visible: -; hidden: - | enabled: ALL(WaitResponse == true); disabled: - | - | - | - | `TCP_RESPONSE_TIMEOUT_ONLY_WHEN_WAITING` |
| `TrimResponseBeforeParse` | metadata; - | visible: -; hidden: - | enabled: ALL(WaitResponse == true); disabled: - | - | - | - | `TCP_RESPONSE_TRIM_ONLY_WHEN_WAITING` |
| `UseFixedSendData` | metadata; - | visible: -; hidden: - | enabled: -; disabled: ALL(PayloadTemplate is not empty) | - | - | - | `TCP_PAYLOAD_TEMPLATE_OWNS_PAYLOAD_SELECTION` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`72406A18F0EA6FF4ECF66ABE338B81149193E650B558647936156C36B96A5C37`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Mode` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `ResponseFrameError` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `ResponseFrameFound` | `Any` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(L_req + L_resp)，结构化解析与正则匹配与响应报文长度呈线性或模式相关关系 |
| 典型耗时 (Typical Latency) | 局域网长连接单次问答通常 1~20 ms（受下位机处理延迟与 ResponseTimeoutMs 约束） |
| 内存特征 (Memory Profile) | O(L_req + L_resp + F)，F 为解析出的结构化字段数量 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 4 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：与工业机器人（如发那科、安川、ABB、汇川、埃斯顿）通过自定义 ASCII/分隔符/键值对 TCP 报文交互引导坐标与握手状态。
- 适合 (Suitable)：对接扫码器、激光打标机或上位机自定义 TCP 协议并在单节点内闭环完成报文拼装、起止帧提取与响应校验。
- 不适合 (Not Suitable)：未在全局设备管理器注册 TCP Profile 的任意裸 IP:Port 临时套接字直连（会触发 TCP_RAW_ENDPOINT_FORBIDDEN）。
- 不适合 (Not Suitable)：标准二进制工业寄存器协议（如西门子 S7、三菱 MC、欧姆龙 FINS、Modbus TCP 应使用各自专用协议算子）。

## 已知限制 / Known Limitations
1. 显式传入旧版 Mode、IpAddress、Port、Timeout 或 Encoding 裸参数将被参数校验直接拒绝。
2. 当 FailOnParseError 或 FailOnUnexpectedResponse 为 false（默认）时，解析失败或响应未命中期望不会抛算子失败，需下游检查 Status、ParseSuccess 或 ResponseAccepted 端口。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
