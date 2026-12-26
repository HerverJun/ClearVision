# 清晰度评估 / SharpnessEvaluation

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `SharpnessEvaluationOperator` |
| 枚举值 (Enum) | `OperatorType.SharpnessEvaluation` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `FeatureExtraction` |
| 分类 (Category) | 特征提取 |
| 分类顺序 (CategoryOrder) | 4 |
| 版本 (Version) | `1.2.0` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:FeatureExtraction`, `分类显示:特征提取`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于评估图像的对焦清晰度。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多算子双精度焦点清晰度评估与分块不确定度估计` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：裁剪目标 ROI 并转换为 64 位双精度灰度矩阵以避免高深位梯度平方溢出，按选定聚焦评价函数（Laplacian 方差、Brenner 水平跨步差分、Tenengrad Sobel 梯度能量或 SMD 正交绝对差分）计算全局清晰度得分，同时将 ROI 划分为最多 4×4 子块估算空间评分标准差与标准误，支持叠加渲染、引用计数零拷贝直通或纯数据三种输出策略。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 8 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `MeasurementRoiHelper.ClipToImage -> OperatorImageDepthHelper.EnsureSingleChannelGray -> ConvertTo(CV_64FC1) -> Laplacian方差 / Brenner / Tenengrad(Sobel) / SMD -> ComputeTileScores(最多4x4分块标准误)`
- `OperatorBase.Get*Param(...)`
- `Cv2.Laplacian`
- `Cv2.MeanStdDev`
- `Cv2.Sobel`
- `Cv2.Multiply`
- `Cv2.Mean`
- `Cv2.Rectangle`
- `Cv2.PutText`
- `MeasurementRoiHelper.ClipToImage`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `MeasurementStatisticsHelper.ComputePopulationStdDev`
- `MeasurementStatisticsHelper.ComputeStandardError`
- `MeasurementStatisticsHelper.ComputeConfidenceFromUncertainty`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Method` | 方法 | `enum` | Laplacian | Laplacian/Laplacian二阶导方差；Brenner/Brenner隔像素水平平方梯度；Tenengrad/Tenengrad双向Sobel梯度平方均值；SMD/SMD邻域灰度绝对差分均值 | Yes | 对焦清晰度评价算子：Laplacian 对高频细节极敏感，Tenengrad 抗噪均衡适合边缘丰富场景，Brenner/SMD 计算轻量适合实时自动对焦。 |
| `ThresholdMode` | 阈值模式 | `enum` | PerMethodDefault | PerMethodDefault/按算法8位默认经验阈值；Manual/手动指定阈值 | Yes | 清晰判定阈值来源：默认经验阈值仅针对 8 位图像校准（16 位等高深位图像未开启手动阈值时跳过布尔判定）。 |
| `Threshold` | 阈值 | `double` | 100 | >= 0 | Yes | Manual 手动阈值模式下的清晰度合格最低评分下限（>= 0，实测 Score >= 该值时判定 IsSharp 为 true）。 |
| `RoiX` | ROIX | `int` | 0 | >= 0 | Yes | 对焦评估 ROI 左上角水平像素坐标（px）。 |
| `RoiY` | ROIY | `int` | 0 | >= 0 | Yes | 对焦评估 ROI 左上角垂直像素坐标（px）。 |
| `RoiW` | ROI宽度 | `int` | 0 | >= 0 | Yes | 对焦评估 ROI 水平像素宽度（px，设为 0 时默认使用从 RoiX 到图像右边界的宽度；Brenner 模式要求宽度 >= 3）。 |
| `RoiH` | ROI高度 | `int` | 0 | >= 0 | Yes | 对焦评估 ROI 垂直像素高度（px，设为 0 时默认使用从 RoiY 到图像底边界的高度；SMD 模式要求宽高均 >= 2）。 |
| `OutputImagePolicy` | Output Image Policy | `enum` | FullOverlay | FullOverlay/绘制ROI与清晰度叠加图；Passthrough/零拷贝直通共享原图；None/不输出图像（纯数据模式） | Yes | 输出图像生成策略：高频在线自动对焦推荐使用 Passthrough 或 None 以消除整图克隆与文字绘制开销。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待评估对焦清晰度的单通道灰度或 3/4 通道图像（内部在 64 位双精度灰度域计算梯度焦点评分）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Score` | 分数 | `Float` | ROI 区域实测清晰度评分标量（数值越大代表高频边缘越锐利、对焦越清晰；量纲随算法与位深变化）。 |
| `IsSharp` | 是否清晰 | `Boolean` | 仅 DecisionReady=true 时产生。 |
| `Image` | 输出图像 | `Image` | 按输出策略生成的叠加评分框图像（FullOverlay）或零拷贝共享原图（Passthrough）；None 策略下不输出该端口。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `Threshold` | metadata; - | visible: -; hidden: ALL(ThresholdMode != Manual) | enabled: -; disabled: ALL(ThresholdMode != Manual) | ALL(ThresholdMode != Manual) | - | - | `SHARPNESS_THRESHOLD_ONLY_IN_MANUAL_MODE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:192, Rejected:24, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3, 4 | Admission is exact for Method + ThresholdMode + OutputImagePolicy + Depth + Channels. | Color -> Gray only for score computation; no dynamic-range conversion. | Passthrough preserves input type; None omits Image; overlay is variant-restricted. | Scores use the admitted input's native numeric domain. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Brenner:Manual:FullOverlay | CV_32FC1, CV_32FC3, CV_32FC4 | FullOverlay is undefined for uncalibrated floating display ranges. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DYNAMIC_RANGE_UNDEFINED` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:Manual:FullOverlay | CV_8UC1, CV_16UC1 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Overlay preserves admitted integer input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:Manual:FullOverlay | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Overlay preserves admitted integer input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:Manual:None | CV_8UC1, CV_16UC1 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:Manual:None | CV_32FC1 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:Manual:None | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:Manual:None | CV_32FC3, CV_32FC4 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:Manual:Passthrough | CV_8UC1, CV_16UC1 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:Manual:Passthrough | CV_32FC1 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:Manual:Passthrough | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:Manual:Passthrough | CV_32FC3, CV_32FC4 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:PerMethodDefault:FullOverlay | CV_32FC1, CV_32FC3, CV_32FC4 | FullOverlay is undefined for uncalibrated floating display ranges. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DYNAMIC_RANGE_UNDEFINED` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:PerMethodDefault:FullOverlay | CV_8UC1, CV_16UC1 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Overlay preserves admitted integer input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:PerMethodDefault:FullOverlay | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Overlay preserves admitted integer input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:PerMethodDefault:None | CV_8UC1, CV_16UC1 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:PerMethodDefault:None | CV_32FC1 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:PerMethodDefault:None | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:PerMethodDefault:None | CV_32FC3, CV_32FC4 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:PerMethodDefault:Passthrough | CV_8UC1, CV_16UC1 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:PerMethodDefault:Passthrough | CV_32FC1 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:PerMethodDefault:Passthrough | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Brenner:PerMethodDefault:Passthrough | CV_32FC3, CV_32FC4 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:Manual:FullOverlay | CV_32FC1, CV_32FC3, CV_32FC4 | FullOverlay is undefined for uncalibrated floating display ranges. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DYNAMIC_RANGE_UNDEFINED` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:Manual:FullOverlay | CV_8UC1, CV_16UC1 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Overlay preserves admitted integer input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:Manual:FullOverlay | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Overlay preserves admitted integer input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:Manual:None | CV_8UC1, CV_16UC1 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:Manual:None | CV_32FC1 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:Manual:None | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:Manual:None | CV_32FC3, CV_32FC4 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:Manual:Passthrough | CV_8UC1, CV_16UC1 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:Manual:Passthrough | CV_32FC1 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:Manual:Passthrough | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:Manual:Passthrough | CV_32FC3, CV_32FC4 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:PerMethodDefault:FullOverlay | CV_32FC1, CV_32FC3, CV_32FC4 | FullOverlay is undefined for uncalibrated floating display ranges. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DYNAMIC_RANGE_UNDEFINED` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:PerMethodDefault:FullOverlay | CV_8UC1, CV_16UC1 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Overlay preserves admitted integer input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:PerMethodDefault:FullOverlay | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Overlay preserves admitted integer input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:PerMethodDefault:None | CV_8UC1, CV_16UC1 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:PerMethodDefault:None | CV_32FC1 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:PerMethodDefault:None | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:PerMethodDefault:None | CV_32FC3, CV_32FC4 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:PerMethodDefault:Passthrough | CV_8UC1, CV_16UC1 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:PerMethodDefault:Passthrough | CV_32FC1 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:PerMethodDefault:Passthrough | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Laplacian:PerMethodDefault:Passthrough | CV_32FC3, CV_32FC4 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:Manual:FullOverlay | CV_32FC1, CV_32FC3, CV_32FC4 | FullOverlay is undefined for uncalibrated floating display ranges. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DYNAMIC_RANGE_UNDEFINED` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:Manual:FullOverlay | CV_8UC1, CV_16UC1 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Overlay preserves admitted integer input type. | Native intensity score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:Manual:FullOverlay | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Overlay preserves admitted integer input type. | Native intensity score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:Manual:None | CV_8UC1, CV_16UC1 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:Manual:None | CV_32FC1 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:Manual:None | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:Manual:None | CV_32FC3, CV_32FC4 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:Manual:Passthrough | CV_8UC1, CV_16UC1 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:Manual:Passthrough | CV_32FC1 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:Manual:Passthrough | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:Manual:Passthrough | CV_32FC3, CV_32FC4 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:PerMethodDefault:FullOverlay | CV_32FC1, CV_32FC3, CV_32FC4 | FullOverlay is undefined for uncalibrated floating display ranges. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DYNAMIC_RANGE_UNDEFINED` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:PerMethodDefault:FullOverlay | CV_8UC1, CV_16UC1 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Overlay preserves admitted integer input type. | Native intensity score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:PerMethodDefault:FullOverlay | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Overlay preserves admitted integer input type. | Native intensity score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:PerMethodDefault:None | CV_8UC1, CV_16UC1 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:PerMethodDefault:None | CV_32FC1 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:PerMethodDefault:None | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:PerMethodDefault:None | CV_32FC3, CV_32FC4 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:PerMethodDefault:Passthrough | CV_8UC1, CV_16UC1 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:PerMethodDefault:Passthrough | CV_32FC1 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:PerMethodDefault:Passthrough | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | SMD:PerMethodDefault:Passthrough | CV_32FC3, CV_32FC4 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:Manual:FullOverlay | CV_32FC1, CV_32FC3, CV_32FC4 | FullOverlay is undefined for uncalibrated floating display ranges. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DYNAMIC_RANGE_UNDEFINED` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:Manual:FullOverlay | CV_8UC1, CV_16UC1 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Overlay preserves admitted integer input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:Manual:FullOverlay | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Overlay preserves admitted integer input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:Manual:None | CV_8UC1, CV_16UC1 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:Manual:None | CV_32FC1 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:Manual:None | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:Manual:None | CV_32FC3, CV_32FC4 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:Manual:Passthrough | CV_8UC1, CV_16UC1 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:Manual:Passthrough | CV_32FC1 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:Manual:Passthrough | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:Manual:Passthrough | CV_32FC3, CV_32FC4 | Manual threshold is interpreted in the method's native score unit. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:PerMethodDefault:FullOverlay | CV_32FC1, CV_32FC3, CV_32FC4 | FullOverlay is undefined for uncalibrated floating display ranges. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DYNAMIC_RANGE_UNDEFINED` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:PerMethodDefault:FullOverlay | CV_8UC1, CV_16UC1 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Overlay preserves admitted integer input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:PerMethodDefault:FullOverlay | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Overlay preserves admitted integer input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:PerMethodDefault:None | CV_8UC1, CV_16UC1 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:PerMethodDefault:None | CV_32FC1 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:PerMethodDefault:None | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:PerMethodDefault:None | CV_32FC3, CV_32FC4 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | No Image output. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:PerMethodDefault:Passthrough | CV_8UC1, CV_16UC1 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:PerMethodDefault:Passthrough | CV_32FC1 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:PerMethodDefault:Passthrough | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Tenengrad:PerMethodDefault:Passthrough | CV_32FC3, CV_32FC4 | Per-method default decisions are calibrated only for CV_8U; higher depths return DecisionReady=false. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for score computation; output policy remains explicit. | Preserve input type. | Native intensity squared score unit. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| `Image` | ALL(OutputImagePolicy != None) | `SHARPNESS_IMAGE_POLICY` |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`22B30D5D890099D85E34B69964B5074575ED2B3FC85614EB52CD57B1C60CBA82`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.MeasurementRoiHelper`
- `type:ClearVision.Product.Infrastructure.Operators.MeasurementStatisticsHelper`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`
- `type:ClearVision.Product.Infrastructure.Operators.SharpnessEvaluationCore`
- `type:ClearVision.Product.Infrastructure.Operators.SharpnessImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W_roi*H_roi)（全局计算与不重叠子块划分各遍历一次 ROI，总复杂度严格线性） |
| 典型耗时 (Typical Latency) | 1080p 全图 ROI 在 None/Passthrough 策略下约 2~8 ms（FullOverlay 额外增加一次原图克隆开销） |
| 内存特征 (Memory Profile) | O(W_roi*H_roi)（64F 灰度与导数中间矩阵） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 5 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：工业镜头安装调焦辅助、电动变倍镜头自动对焦（AF）闭环寻优及产线振动失焦/镜头起雾实时在线监控。
- 不适合 (Not Suitable)：大面积纯白/纯黑无纹理视场（缺乏边缘梯度会导致清晰对焦图像的评分依然接近 0）。
- 不适合 (Not Suitable)：跨不同纹理内容或不同照度增益场景直接比较绝对清晰度分值。

## 已知限制 / Known Limitations
1. 内置默认阈值（Laplacian=100、Brenner=30、Tenengrad=800、SMD=10）仅针对 8 位（CV_8U）图像标定；输入 16U 等高深位图像且处于 PerMethodDefault 模式时 DecisionReady=false，不产生 IsSharp 布尔结果。
2. 强高斯白噪声或椒盐噪点会显著虚增二阶导数（Laplacian）的方差得分，高噪场景建议改用 Tenengrad 或前置轻度平滑。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.2.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
