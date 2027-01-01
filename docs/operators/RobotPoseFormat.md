# 机器人位姿格式化 / RobotPoseFormat

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `RobotPoseFormatOperator` |
| 枚举值 (Enum) | `OperatorType.RobotPoseFormat` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `Communication` |
| 分类 (Category) | 通信 |
| 分类顺序 (CategoryOrder) | 13 |
| 版本 (Version) | `1.0.0` |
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
该算子用于将 6D 位姿与请求序号 Seq 格式化为 CSV/JSON/自定义机器人引导报文，定位失败时自动输出安全 NG 应答。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `工业机器人 6D 位姿报文拼装与失败安全应答` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：对声明输入端口执行大小写不敏感归一化并优先读取 Seq，若未连线则按 SeqDelimiter 与 SeqTokenIndex 从 RequestRawText（如 TRIG,1024）零代码提取 Seq；RequireSeq=true（默认）时若无有效非空 Seq 则直接阻断输出；当 IsSuccess=false 或未提供有效成功标志时，忽略位姿数值并按 FailureReplyTemplate 强制输出带 Seq 的安全 NG 报文；当 IsSuccess=true 时按 PoseMode 严格校验位姿完整度（Pose6D 要求 6 轴输入齐全，Planar2D 要求 X/Y 齐全且其余被输出轴具备输入或显式 Fixed* 参数），绝不将缺失输入静默补零为有效 OK 运动报文。
- 先校验必填输入：`IsSuccess`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Seq`、`RequestRawText`、`X`、`Y`、`Z`、`Rx`、`Ry`、`Rz`。
- 参数解析覆盖 13 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `RobotPoseFormatCore（Seq 透传/分隔符提取 + InvariantCulture 固定精度格式化 + 失败安全 NG 模板）`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `TemplateMode` | 模板模式 | `enum` | CSV | CSV/CSV逗号报文；JSON/JSON对象报文；Custom/自定义模板 | Yes | 成功定位时的报文格式：CSV 输出 {Seq},OK,{X},{Y},{Z},{Rx},{Ry},{Rz}；JSON 输出结构化 JSON；Custom 使用 CustomTemplate。 |
| `PoseMode` | 引导维度模式 | `enum` | Pose6D | Pose6D/完整6D引导；Planar2D/平面2D引导(固定轴) | Yes | Pose6D 要求 X/Y/Z/Rx/Ry/Rz 六轴全部有效输入；Planar2D 要求 X/Y 必选输入，其余输出轴需连线或显式配置固定轴值。 |
| `RequireSeq` | 强制有效序号 | `bool` | true | - | No | 为 true（默认）时要求提供或提取到非空 Seq，缺失时直接报错阻断输出，防止机器人侧无法防旧周期复用。 |
| `FixedZ` | 固定 Z 值 | `string` | "" | - | No | Planar2D 模式下当 Z 端口未连线时使用的显式固定 Z 数值（留空表示不允许静默补零）。 |
| `FixedRx` | 固定 Rx 值 | `string` | "" | - | No | Planar2D 模式下当 Rx 端口未连线时使用的显式固定 Rx 数值（留空表示不允许静默补零）。 |
| `FixedRy` | 固定 Ry 值 | `string` | "" | - | No | Planar2D 模式下当 Ry 端口未连线时使用的显式固定 Ry 数值（留空表示不允许静默补零）。 |
| `FixedRz` | 固定 Rz 值 | `string` | "" | - | No | Planar2D 模式下当 Rz 端口未连线时使用的显式固定 Rz 数值（留空表示不允许静默补零）。 |
| `CustomTemplate` | 自定义模板 | `string` | {Seq},OK,{X},{Y},{Z},{Rx},{Ry},{Rz} | - | Yes | Custom 模式下的报文模板，支持 {Seq}、{Status}、{IsSuccess}、{X}~{Rz} 及格式符（如 {X:F2}）。 |
| `Precision` | 小数精度 | `int` | 3 | [0, 6] | Yes | 位姿数值小数位数（0..6，默认 3）。 |
| `FailureReplyTemplate` | 失败安全报文模板 | `string` | {Seq},NG,0,0,0,0,0,0 | - | Yes | IsSuccess=false 时强制输出的安全应答报文模板（默认 {Seq},NG,0,0,0,0,0,0）。 |
| `RequestRawText` | 默认原始报文 | `string` | "" | - | No | 未连接 RequestRawText 输入端口时的备用原始触发文本（用于测试或静态配置提取 Seq）。 |
| `SeqDelimiter` | Seq 分隔符 | `string` | , | - | No | 从 RequestRawText 提取 Seq 时使用的分隔符（默认逗号 ','）。 |
| `SeqTokenIndex` | Seq 字段索引 | `int` | 1 | [0, 64] | No | 按 SeqDelimiter 分割 RequestRawText 后读取的 0 基字段下标（默认 1，对应 TRIG,1024 中的 1024）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `IsSuccess` | 定位成功 | `Boolean` | Yes | 本次视觉定位是否成功；为 false 时强制输出 FailureReplyTemplate 安全应答报文。 |
| `Seq` | 请求序号 | `Any` | No | 上游提取的帧序号/握手 ID；未连线时将尝试按 SeqDelimiter/SeqTokenIndex 从 RequestRawText 提取。 |
| `RequestRawText` | 原始请求报文 | `String` | No | 上游接收的原始触发报文（如 TRIG,1024），未连接 Seq 端口时用于零代码提取 Seq。 |
| `X` | X | `Float` | No | 目标 X 坐标数值（定位成功时按 Precision 格式化）。 |
| `Y` | Y | `Float` | No | 目标 Y 坐标数值（定位成功时按 Precision 格式化）。 |
| `Z` | Z | `Float` | No | 目标 Z 坐标数值（定位成功时按 Precision 格式化）。 |
| `Rx` | Rx | `Float` | No | 目标 Rx 姿态分量数值（定位成功时按 Precision 格式化）。 |
| `Ry` | Ry | `Float` | No | 目标 Ry 姿态分量数值（定位成功时按 Precision 格式化）。 |
| `Rz` | Rz | `Float` | No | 目标 Rz 姿态分量数值（定位成功时按 Precision 格式化）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `FormattedText` | 格式化报文 | `String` | 最终待发送的机器人引导报文文本（成功为位姿报文，失败为安全 NG 报文）。 |
| `Seq` | 序号 | `String` | 透传或提取得到的请求序号字符串（用于防旧帧复用校验）。 |
| `IsSuccess` | 是否成功 | `Boolean` | 本次格式化输出是否为有效定位结果（false 表示已输出安全 NG 报文）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `CustomTemplate` | metadata; - | visible: -; hidden: ALL(TemplateMode != Custom) | enabled: -; disabled: ALL(TemplateMode != Custom) | ALL(TemplateMode != Custom) | - | - | `ROBOT_POSE_FORMAT_CUSTOM_TEMPLATE_ONLY` |
| `FixedRx` | metadata; - | visible: -; hidden: ALL(PoseMode != Planar2D) | enabled: -; disabled: ALL(PoseMode != Planar2D) | ALL(PoseMode != Planar2D) | - | - | `ROBOT_POSE_FORMAT_PLANAR2D_FIXED_AXIS` |
| `FixedRy` | metadata; - | visible: -; hidden: ALL(PoseMode != Planar2D) | enabled: -; disabled: ALL(PoseMode != Planar2D) | ALL(PoseMode != Planar2D) | - | - | `ROBOT_POSE_FORMAT_PLANAR2D_FIXED_AXIS` |
| `FixedRz` | metadata; - | visible: -; hidden: ALL(PoseMode != Planar2D) | enabled: -; disabled: ALL(PoseMode != Planar2D) | ALL(PoseMode != Planar2D) | - | - | `ROBOT_POSE_FORMAT_PLANAR2D_FIXED_AXIS` |
| `FixedZ` | metadata; - | visible: -; hidden: ALL(PoseMode != Planar2D) | enabled: -; disabled: ALL(PoseMode != Planar2D) | ALL(PoseMode != Planar2D) | - | - | `ROBOT_POSE_FORMAT_PLANAR2D_FIXED_AXIS` |
| `RequestRawText` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | RequestRawText | `ROBOT_POSE_FORMAT_REQUEST_RAW_TEXT` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`8E02D2DA436A71A3A39CFA4EE7A814FE9DE2005D5BFC3339080D7F9587E41F87`
- `type:ClearVision.Product.Infrastructure.Calibration.Pose3DInputParser`
- `type:ClearVision.Product.Infrastructure.Calibration.Pose3DRotationMath`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorValueConverter`
- `type:ClearVision.Product.Infrastructure.Operators.RobotPoseFormatCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(L)，L 为模板与请求报文长度 |
| 典型耗时 (Typical Latency) | < 0.05 ms |
| 内存特征 (Memory Profile) | O(L) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 3 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：配合 TcpCommunication 算子搭建通用工业机器人视觉引导闭环（触发报文提取 Seq -> 定位/手眼转换 -> 组装 OK/NG 报文回传）。
- 适合 (Suitable)：需要固定小数位精度并防止定位失败时复用上一帧位姿的产线防呆场景。
- 不适合 (Not Suitable)：发送或解析厂商专有二进制工业机器人协议帧（本算子面向文本型 TCP/串口/PLC 字符串报文）。
- 不适合 (Not Suitable)：执行坐标系变换或长度/姿态单位换算（请先使用 HandEyeTransform 与 PoseConvert）。

## 已知限制 / Known Limitations
1. IsSuccess 未连线时按 Fail-Safe 策略默认视作 false 并输出 FailureReplyTemplate。
2. 默认 RequireSeq=true 与 PoseMode=Pose6D（Fail-Closed）：缺少有效 Seq 或缺失任一必需位姿轴时算子直接报错，严禁生成默认零坐标 OK 报文；二维引导请显式切换 PoseMode=Planar2D 并配置固定轴值或自定义 2D 模板。
3. JSON 模式在 IsSuccess=false 时仍按 FailureReplyTemplate 输出，如需 JSON 格式失败报文请同步修改 FailureReplyTemplate。
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2027-01-01 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
