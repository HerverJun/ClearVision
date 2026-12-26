# 最小外接几何体 / MinEnclosingGeometry

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `MinEnclosingGeometryOperator` |
| 枚举值 (Enum) | `OperatorType.MinEnclosingGeometry` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `Measurement` |
| 分类 (Category) | 测量 |
| 分类顺序 (CategoryOrder) | 7 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:Measurement`, `分类显示:测量`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于计算最小包围几何（圆、矩形、三角形），并支持基于 RANSAC 的鲁棒圆弧拟合。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `轮廓驱动的最小外接几何体求解与 RANSAC/MSAC 鲁棒圆弧拟合` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：对输入图像执行固定灰度阈值分割并提取外部轮廓（External），按面积过滤与轮廓选择策略汇集点集后，分派执行 Welzl 最小外接圆、旋转卡壳最小面积矩形/O'Rourke 最小外接三角形、凸包、基于确定性种子与循环最大角间隙补角的 RANSAC/MSAC 圆弧拟合、MSAC + Taubin 代数初值与阻尼 Levenberg-Marquardt 正交几何精化鲁棒圆拟合或非共线校验后的 Fitzgibbon 直接椭圆拟合，并可选计算纯托管矩阵条件数评估数值稳定性。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 10 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `MinEnclosingGeometryCore, Cv2.Threshold -> Cv2.FindContours(External) -> Cv2.MinEnclosingCircle / MinAreaRect / MinEnclosingTriangle / ConvexHull / FitEllipse`
- `Cv2.Threshold`
- `Cv2.FindContours`
- `Cv2.MinEnclosingCircle`
- `Cv2.ContourArea`
- `Cv2.MinAreaRect`
- `Cv2.ConvexHull`
- `Cv2.ArcLength`
- `Cv2.FitEllipse`
- `Cv2.MinEnclosingTriangle`
- `Cv2.Split`
- `Cv2.Add`
- `Cv2.MinMaxLoc`
- `Cv2.Compare`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Operation` | 操作 | `enum` | SmallestCircle | SmallestCircle/最小外接圆；MinAreaRect/最小面积旋转矩形；MinAreaTriangle/最小面积外接三角形；ConvexHull/凸包多边形；FitArc/RANSAC 圆弧拟合；FitCircleRobust/MSAC 鲁棒圆拟合；FitEllipseDirect/直接最小二乘椭圆拟合 | Yes | 要计算的包围几何体或鲁棒拟合类型：最小外接圆/旋转矩形/三角形、凸包，或圆弧/鲁棒圆/直接椭圆拟合。 |
| `Threshold` | 二值阈值 | `double` | 127 | [0, 255] | Yes | 前景分割固定二值化灰度阈值（范围 0~255），高于该阈值的区域提取为前景外轮廓。 |
| `MinArea` | 最小轮廓面积 | `int` | 100 | >= 0 | Yes | 允许参与几何计算的候选外轮廓最小像素面积下限（px²，设为 0 表示不过滤小轮廓）。 |
| `ContourSelection` | 轮廓选择 | `enum` | LargestContour | LargestContour/最大面积轮廓；AllContours/合并全部有效轮廓；FirstContour/首个有效轮廓 | Yes | 多有效外轮廓检出时的选取策略：取最大面积轮廓、合并全部轮廓点或取首个轮廓。 |
| `RansacIterations` | RANSAC迭代次数 | `int` | 500 | [10, 5000] | Yes | FitArc 与 FitCircleRobust 模式下随机三点抽样构建候选圆模型的最大迭代次数（范围 10~5000）。 |
| `RansacInlierThreshold` | RANSAC内点阈值（px） | `double` | 2 | [0.1, 50] | Yes | FitArc 与 FitCircleRobust 模式下判定轮廓点属于圆周内点的最大径向距离阈值（px，0.1~50.0）。 |
| `MinArcAngle` | 最小圆弧角（度） | `double` | 30 | [5, 350] | Yes | FitArc 圆弧拟合模式下允许接受的内点最小圆心角跨度下限（°，范围 5°~350°）。 |
| `MaxArcAngle` | 最大圆弧角（度） | `double` | 330 | [10, 360] | Yes | FitArc 圆弧拟合模式下允许接受的内点最大圆心角跨度上限（°，范围 10°~360°）。 |
| `OutlierRatio` | 期望离群比例 | `double` | 0.3 | [0, 0.9] | Yes | FitArc 与 FitCircleRobust 模式下预期容忍的离群点比例（0~0.9），用于评估最终内点率 IsValid。 |
| `CheckConditionNumber` | 检查条件数 | `bool` | true | - | Yes | 是否计算点集分布或圆/椭圆拟合的矩阵条件数（ConditionNumber）并输出数值稳定性评级。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待执行阈值外轮廓提取与最小包围几何体计算或鲁棒圆弧拟合的输入图像。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 叠加绘制了候选外轮廓、最小包围几何图元（或拟合圆弧/圆/椭圆）及尺寸读数的可视化图像。 |
| `GeometryResult` | 几何测量结果 | `Any` | 结构化几何结果字典（Dictionary<string, object>，含 Success、GeometryType 及对应图元的 Center/Radius/Size/Vertices/Area/InlierRatio/ConditionNumber 等指标）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `MaxArcAngle` | metadata; - | visible: -; hidden: ALL(Operation != FitArc) | enabled: -; disabled: ALL(Operation != FitArc) | ALL(Operation != FitArc) | - | - | `MIN_ENCLOSING_ARC_ANGLE_ONLY_IN_FIT_ARC` |
| `MinArcAngle` | metadata; - | visible: -; hidden: ALL(Operation != FitArc) | enabled: -; disabled: ALL(Operation != FitArc) | ALL(Operation != FitArc) | - | - | `MIN_ENCLOSING_ARC_ANGLE_ONLY_IN_FIT_ARC` |
| `OutlierRatio` | metadata; - | visible: -; hidden: ALL(Operation != FitArc && Operation != FitCircleRobust) | enabled: -; disabled: ALL(Operation != FitArc && Operation != FitCircleRobust) | ALL(Operation != FitArc && Operation != FitCircleRobust) | - | - | `MIN_ENCLOSING_RANSAC_ONLY_IN_ROBUST_CIRCLE_OR_ARC` |
| `RansacInlierThreshold` | metadata; - | visible: -; hidden: ALL(Operation != FitArc && Operation != FitCircleRobust) | enabled: -; disabled: ALL(Operation != FitArc && Operation != FitCircleRobust) | ALL(Operation != FitArc && Operation != FitCircleRobust) | - | - | `MIN_ENCLOSING_RANSAC_ONLY_IN_ROBUST_CIRCLE_OR_ARC` |
| `RansacIterations` | metadata; - | visible: -; hidden: ALL(Operation != FitArc && Operation != FitCircleRobust) | enabled: -; disabled: ALL(Operation != FitArc && Operation != FitCircleRobust) | ALL(Operation != FitArc && Operation != FitCircleRobust) | - | - | `MIN_ENCLOSING_RANSAC_ONLY_IN_ROBUST_CIRCLE_OR_ARC` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U | 1, 3, 4 | Exact support for CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown). | CV_8UC1 used directly; 3/4-channel inputs converted via BT.601 luminance weighting (channel split for CV_16S/CV_64F) and non-8U inputs scaled via overflow-safe linear range scaling. | Output Image is CV_8UC3 with safe local SubMat overlay supporting wide canvases up to 32768 px. | Non-finite values in CV_32F/CV_64F inputs are rejected fail-closed. | OverflowSafeLinearRangeScaling_RejectNonFiniteFor32FAnd64F | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | CV_8S and CV_32S depths are not supported for MinEnclosingGeometry input images. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are supported for minimum enclosing geometry and robust arc/circle/ellipse fitting; multi-channel CV_16S/CV_64F use BT.601 channel split conversion and non-8U inputs are linearly scaled to CV_8UC1 working luminance without overflow. | `Allowed` | `VerifiedSupport` | Non-CV_8UC1 inputs are converted to single-channel CV_8UC1 working luminance via BT.601 channel weighting and overflow-safe linear range scaling before binary thresholding and contour extraction. | Output Image is a CV_8UC3 visualization canvas with contours, enclosing geometry/fitted curves, and measurement labels overlaid using safe local SubMat drawing. | Floating-point CV_32F and CV_64F inputs reject NaN and Infinity fail-closed with IMAGE_NONFINITE_INPUT. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are supported for minimum enclosing geometry and robust arc/circle/ellipse fitting; multi-channel CV_16S/CV_64F use BT.601 channel split conversion and non-8U inputs are linearly scaled to CV_8UC1 working luminance without overflow. | `Allowed` | `VerifiedConversion` | Non-CV_8UC1 inputs are converted to single-channel CV_8UC1 working luminance via BT.601 channel weighting and overflow-safe linear range scaling before binary thresholding and contour extraction. | Output Image is a CV_8UC3 visualization canvas with contours, enclosing geometry/fitted curves, and measurement labels overlaid using safe local SubMat drawing. | Floating-point CV_32F and CV_64F inputs reject NaN and Infinity fail-closed with IMAGE_NONFINITE_INPUT. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are supported for minimum enclosing geometry and robust arc/circle/ellipse fitting; multi-channel CV_16S/CV_64F use BT.601 channel split conversion and non-8U inputs are linearly scaled to CV_8UC1 working luminance without overflow. | `Allowed` | `VerifiedConversion` | Non-CV_8UC1 inputs are converted to single-channel CV_8UC1 working luminance via BT.601 channel weighting and overflow-safe linear range scaling before binary thresholding and contour extraction. | Output Image is a CV_8UC3 visualization canvas with contours, enclosing geometry/fitted curves, and measurement labels overlaid using safe local SubMat drawing. | Floating-point CV_32F and CV_64F inputs reject NaN and Infinity fail-closed with IMAGE_NONFINITE_INPUT. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Two-channel images are outside the supported MinEnclosingGeometry input contract (supported channels: 1, 3, 4). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`FD67CE24E9B0B94EAF55AC7A8EFF08C7393FB39FC8BFA560469CDDDD75290660`
- `type:ClearVision.Product.Infrastructure.Operators.GeometricFittingCircleSolver`
- `type:ClearVision.Product.Infrastructure.Operators.GeometricFittingEngine`
- `type:ClearVision.Product.Infrastructure.Operators.GeometricFittingMath`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.MinEnclosingGeometryCore`
- `type:ClearVision.Product.Infrastructure.Operators.MinEnclosingGeometryImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Angle` | `Float` | 源码通过顶层输出字典索引赋值写入。 |
| `ArcAngle` | `Float` | 源码通过顶层输出字典索引赋值写入。 |
| `Area` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `AspectRatio` | `Float` | 源码通过顶层输出字典索引赋值写入。 |
| `Center` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `ConditionNumber` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `ContourCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `Convexity` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `Eccentricity` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `EnclosedPoints` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `EnclosureRatio` | `Float` | 源码通过顶层输出字典索引赋值写入。 |
| `EndAngle` | `Float` | 源码通过顶层输出字典索引赋值写入。 |
| `EndPoint` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `Error` | `String` | 源码通过顶层输出字典索引赋值写入。 |
| `FitQuality` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `GeometryType` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `HullArea` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `HullPerimeter` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `HullVertices` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `InlierCount` | `Integer` | 源码通过顶层输出字典索引赋值写入。 |
| `InlierRatio` | `Float` | 源码通过顶层输出字典索引赋值写入。 |
| `IsValid` | `Boolean` | 源码通过顶层输出字典索引赋值写入。 |
| `MajorAxis` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `MaxResidual` | `Float` | 源码通过顶层输出字典索引赋值写入。 |
| `MeanResidual` | `Float` | 源码通过顶层输出字典索引赋值写入。 |
| `MinorAxis` | `Float` | 源码通过顶层输出字典索引赋值写入。 |
| `OutlierCount` | `Integer` | 源码通过顶层输出字典索引赋值写入。 |
| `PointCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `Quality` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `Radius` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `Size` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `StartAngle` | `Float` | 源码通过顶层输出字典索引赋值写入。 |
| `StartPoint` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `Success` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `VertexCount` | `Integer` | 源码通过顶层输出字典索引赋值写入。 |
| `Vertices` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 包围几何与凸包为 O(W*H + P log P)；RANSAC/MSAC 鲁棒拟合为 O(W*H + I*P)（P 为选中轮廓点数，I 为迭代次数） |
| 典型耗时 (Typical Latency) | 暂无独立 Golden 基准数据；已由几何算子单测套件覆盖验证（常规图像约 1~8 ms） |
| 内存特征 (Memory Profile) | O(W*H + P)（二值掩膜、可视化结果图像及选中轮廓点集缓冲） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：二值分割后零件的最小外接圆包络半径、最小面积旋转矩形长宽/姿态角、最小外接三角形或凸包凸度测量。
- 适合 (Suitable)：轮廓点存在局部毛刺或遮挡离群点时，执行圆心角跨度受限的 RANSAC 圆弧拟合或 MSAC 鲁棒圆拟合。
- 不适合 (Not Suitable)：低对比度或光照不均导致全局固定阈值无法完整分离目标外轮廓的场景。
- 不适合 (Not Suitable)：要求先进行连续高斯导数亚像素边缘提取与正交几何 IRLS 精化的高精度计量（建议改用几何拟合或圆测量 CaliperFitV2）。

## 已知限制 / Known Limitations
1. 轮廓提取基于固定 Binary 二值阈值且仅检索最外层轮廓（RetrievalModes.External），内部嵌套孔洞不参与计算。
2. RANSAC 圆弧与 MSAC 鲁棒圆拟合的精度与稳定性受 RansacIterations 及 RansacInlierThreshold 参数设置直接影响。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.2.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
