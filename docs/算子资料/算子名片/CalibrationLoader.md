# 标定加载 / CalibrationLoader

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `CalibrationLoaderOperator` |
| 枚举值 (Enum) | `OperatorType.CalibrationLoader` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `CalibrationAndCoordinates` |
| 分类 (Category) | 标定与坐标 |
| 分类顺序 (CategoryOrder) | 8 |
| 版本 (Version) | `1.0.1` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:CalibrationAndCoordinates`, `分类显示:标定与坐标`, `生命周期:Stable`, `算法类型:第三方SDK` |

## 算法原理 / Algorithm Principle
该算子用于从 CalibrationBundleV2 JSON 文件加载标定数据并输出强类型结果。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `CalibrationBundleV2 标定包加载与契约反序列化` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含外部资源访问逻辑，执行结果会受文件系统、网络、PLC、串口或外部服务状态影响。

## 实现策略 / Implementation Strategy
- 核心实现策略：从本地磁盘读取 UTF-8 JSON 标定包文件，校验并反序列化为强类型 CalibrationBundleV2 对象，同时输出原始 JSON 文本、强类型标定包与质量门禁通过标记（Quality.Accepted）。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 参数解析覆盖 1 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `File.ReadAllTextAsync -> CalibrationBundleV2Json.TryDeserialize`
- `OperatorBase.Get*Param(...)`
- `File.ReadAllTextAsync`
- `File.Exists`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `FilePath` | 标定文件路径 | `file` | "" | - | Yes | 待加载的 CalibrationBundleV2 格式标定 JSON 文件本地路径，不能为空且文件必须存在。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| - | - | - | - | - |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `CalibrationData` | 标定数据 | `String` | 符合 CalibrationBundleV2 契约的原始 JSON 标定数据字符串，可直接连入去畸变或坐标变换算子。 |
| `CalibrationBundle` | 标定包对象 | `Any` | 反序列化后的 CalibrationBundleV2 强类型实例，包含标定类型、变换矩阵、畸变参数与质量元数据。 |
| `Accepted` | 质量达标 | `Boolean` | 标定包内 Quality.Accepted 质量验收标记；仅当为 true 时才允许被下游坐标变换或去畸变算子正式使用。 |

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
- 组合指纹 (Generation Fingerprint)：`61032F538E5D6F71E7994728ABB77B829B1E18343BD47EA6B7E8A604BC268EA2`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(L)（L 为标定 JSON 文件字节长度） |
| 典型耗时 (Typical Latency) | < 1 ms（本地小文件同步读取与 JSON 解析） |
| 内存特征 (Memory Profile) | O(L)（存储原始 JSON 字符串与反序列化标定包对象） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 4 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：在运行时视觉检测流程中加载离线生成的相机内参、鱼眼、双目、平面二维或手眼标定包。
- 适合 (Suitable)：多算子共享同一份 CalibrationBundleV2 标定资产的入口节点。
- 不适合 (Not Suitable)：直接解析旧版非 CalibrationBundleV2 契约的自定义标定文件或第三方原始 YAML/XML 标定文件。

## 已知限制 / Known Limitations
1. 仅验证 JSON Schema 与字段合法性，不强制阻断 Quality.Accepted 为 false 的预览包（需由下游算子或 Accepted 端口判定）。
2. 每次执行直接读取磁盘文件，未内置跨帧内存文件缓存。
3. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.1 | 2026-12-24 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
