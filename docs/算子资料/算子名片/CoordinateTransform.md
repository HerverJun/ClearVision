# 像素到物理坐标（单点） / CoordinateTransform

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `CoordinateTransformOperator` |
| 枚举值 (Enum) | `OperatorType.CoordinateTransform` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `CalibrationAndCoordinates` |
| 分类 (Category) | 标定与坐标 |
| 分类顺序 (CategoryOrder) | 8 |
| 版本 (Version) | `1.0.0` |
| 生命周期 (Lifecycle) | 稳定 `Stable` |
| 生命周期说明 (Lifecycle Note) | - |
| 默认隐藏 (Default Hidden) | No |
| AI 默认推荐 (Default AI Recommendation) | No |
| AI 必须披露状态 (Requires Disclosure) | Yes |
| Execution | `Implemented` |
| AlgorithmQuality | `Unknown` |
| ProductionReadiness | `Unknown` |
| FieldValidation | `NotValidated` |
| Quality Evidence Refs |  |
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:CalibrationAndCoordinates`, `分类显示:标定与坐标`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于使用 CalibrationBundleV2 的二维标定变换，将单个像素坐标转换为物理坐标。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `二维平面单点像素到物理坐标变换` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：解析并通过 Accepted 门禁校验 CalibrationBundleV2（支持 PlanarTransform2D 与 RigidTransform2D），构建 ScaleOffset、Similarity、Affine 或 Homography 平面变换运行时，将单点像素坐标正向映射为物理坐标，并在可选输入图像上叠加可视化标注。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Image`、`PixelX`、`PixelY`、`CalibrationData`。
- 参数解析覆盖 2 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `CalibrationBundleV2Json.TryDeserialize -> CalibrationPlanarTransformRuntime.TryApplyForward`
- `OperatorBase.Get*Param(...)`
- `Cv2.Circle`
- `Cv2.PutText`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `PixelX` | Pixel X | `double` | 0 | - | Yes | 未连接 PixelX 输入端口时使用的默认图像像素 X 坐标（单位：px，须为有限浮点数）。 |
| `PixelY` | Pixel Y | `double` | 0 | - | Yes | 未连接 PixelY 输入端口时使用的默认图像像素 Y 坐标（单位：px，须为有限浮点数）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | No | 可选输入图像；提供时将在克隆图像上绘制目标像素位置圆环及转换后的物理坐标叠加文本。 |
| `PixelX` | 像素X | `Float` | No | 待转换目标点的图像像素 X 坐标（px），连接时优先覆盖同名参数 PixelX。 |
| `PixelY` | 像素Y | `Float` | No | 待转换目标点的图像像素 Y 坐标（px），连接时优先覆盖同名参数 PixelY。 |
| `CalibrationData` | 标定数据 | `String` | No | 符合 CalibrationBundleV2 契约且已通过质量门禁的二维平面或刚体变换标定 JSON 字符串。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 叠加了像素点标记、物理坐标数值与变换模型信息的可视化图像（仅在提供输入图像时输出）。 |
| `PhysicalX` | 物理X | `Float` | 转换后的目标点物理坐标系 X 坐标，单位与标定包 Unit 字段一致（通常为 mm）。 |
| `PhysicalY` | 物理Y | `Float` | 转换后的目标点物理坐标系 Y 坐标，单位与标定包 Unit 字段一致（通常为 mm）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:3, Rejected:0, Unknown:25 | Legacy 8U compatibility allowance — unverified | CV_8U | CV_8U | 1, 3, 4 | Legacy 8U compatibility allowance — unverified. Higher-depth and undeclared combinations remain Unknown and fail closed. | None | Operator-specific legacy output policy; no Stage 2 depth widening. | 8-bit native numeric domain; no implicit MinMax conversion. | NotApplicableFor8U | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4 | Legacy 8U execution path retained for compatibility; no per-operator E2 evidence. | `Allowed` | `LegacyCompatibilityAllowance` | None | Operator-specific legacy output policy; no Stage 2 depth widening. | 8-bit legacy numeric domain. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E0_SOURCE_AUDIT` |
| `Image` | Default | CV_8UC2, CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16UC1, CV_16UC2, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_32FC1, CV_32FC2, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | No operator-specific executable evidence is registered. | `Unknown` | `Unknown` | None | Operator-specific legacy output policy; no Stage 2 depth widening. | Undefined until verified. | `Any` | `IMAGE_CONTRACT_UNKNOWN` | `Unknown` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`73D040524177CF2120FC2D6D13D3608E39FAD5060E1FC51D1CEF2B98EEA8DFE3`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `CalibrationKind` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `SourceFrame` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `TargetFrame` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `TransformModel` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `Unit` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(1)（坐标矩阵乘法）；若传入图像叠加绘制则为 O(W*H) 图像克隆开销 |
| 典型耗时 (Typical Latency) | < 0.2 ms（纯坐标解算）；约 1~3 ms（含 1080p 图像克隆与文字叠加） |
| 内存特征 (Memory Profile) | O(1)（无输入图像时）或 O(W*H)（有输入图像克隆时） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 7 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：配合 N 点标定或平移旋转标定结果，将定位算子输出的单个目标中心像素 (PixelX, PixelY) 转换为机械手/运动平台物理坐标。
- 适合 (Suitable)：在调试画面上直观叠加像素坐标、转换后物理坐标及所用变换模型名称。
- 不适合 (Not Suitable)：需要结合镜头径向/切向畸变去畸变的三维相机光线投影场景（请改用 PixelToWorldTransform）。
- 不适合 (Not Suitable)：大批量点集的高吞吐坐标转换（建议使用支持点列表的 PixelToWorldTransform）。

## 已知限制 / Known Limitations
1. 仅接受 Quality.Accepted 为 true 且类型为 PlanarTransform2D 或 RigidTransform2D 的 CalibrationBundleV2。
2. 不执行镜头畸变校正，若镜头畸变显著需先在上游对图像或特征点去畸变。
3. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
