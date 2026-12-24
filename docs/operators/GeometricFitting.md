# 几何拟合 / GeometricFitting

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `GeometricFittingOperator` |
| 枚举值 (Enum) | `OperatorType.GeometricFitting` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `Measurement` |
| 分类 (Category) | 测量 |
| 分类顺序 (CategoryOrder) | 7 |
| 版本 (Version) | `1.3.0` |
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
该算子用于根据二值轮廓、Devernay 亚像素边缘或输入点集鲁棒拟合直线、圆或椭圆。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多源亚像素点云与正交几何距离 IRLS 鲁棒图元拟合` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：支持三类点集来源：ThresholdContour（4x 二值轮廓兼容路径）、SubpixelEdges（1x 原分辨率 Devernay 连续高斯导数亚像素边缘链）及 InputPoints（上游亚像素点云直通）；按最大长度、拟合内点 RMSE 最优或合并全轮廓策略筛选点集后，调用纯托管几何拟合引擎执行 L2、RANSAC 或基于正交几何距离的 Huber/Tukey Biweight 单调 IRLS（含 RANSAC 初值引导）拟合直线、圆或正定椭圆，并输出内点比例、残差统计与不确定度。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Points`。
- 参数解析覆盖 12 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `DevernaySubpixelEdgeEngine, GeometricFittingEngine (FitLine 正交TLS / FitCircle 加权Taubin+阻尼Gauss-Newton / FitEllipse 加权Halíř-Flusser+Sampson IRLS), Cv2.FindContours`
- `Cv2.FindContours`
- `Cv2.Split`
- `Cv2.Add`
- `Cv2.MinMaxLoc`
- `Cv2.Compare`
- `Cv2.Circle`
- `Cv2.Line`
- `Cv2.Ellipse`
- `Cv2.DrawContours`
- `Cv2.FitLine`
- `Cv2.FitEllipse`
- `Cv2.ContourArea`
- `Cv2.Resize`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `FitType` | 拟合类型 | `enum` | Circle | Line/直线；Circle/圆；Ellipse/椭圆 | Yes | 待拟合的目标二维几何图元类型：直线（至少 2 点）、圆（至少 3 点）或椭圆（至少 5 点）。 |
| `PointSource` | Point Source | `enum` | ThresholdContour | ThresholdContour/Threshold Contour (兼容二值轮廓)；SubpixelEdges/Subpixel Edges (1x Devernay亚像素边缘)；InputPoints/Input Points (上游点集直通) | Yes | ThresholdContour 保持默认 4x 二值轮廓兼容路径；SubpixelEdges 采用 1x 原分辨率 Devernay 连续高斯导数提取亚像素边缘链；InputPoints 直接拟合上游输入点集。 |
| `Threshold` | 二值阈值 | `double` | 127 | [0, 255] | Yes | ThresholdContour 模式下的固定二值化灰度阈值（范围 0~255），用于分割提取前景轮廓。 |
| `MinArea` | 最小轮廓面积 | `int` | 100 | >= 0 | Yes | ThresholdContour 模式下允许参与拟合的候选轮廓最小像素面积（px²，设为 0 表示不限制）。 |
| `EdgeSigma` | Subpixel Edge Sigma | `double` | 1.2 | [0.2, 10] | Yes | SubpixelEdges 模式下 Devernay 高斯一阶导数平滑尺度。 |
| `EdgeLowThreshold` | Edge Low Threshold | `double` | 25 | [1, 255] | Yes | SubpixelEdges 模式下滞后阈值低门限（Sobel 等效梯度量纲）。 |
| `EdgeHighThreshold` | Edge High Threshold | `double` | 60 | [1, 255] | Yes | SubpixelEdges 模式下滞后阈值高门限（Sobel 等效梯度量纲）。 |
| `MinPoints` | 最小点数 | `int` | 5 | [3, 10000] | Yes | 允许执行几何拟合的最少有效采样点数量下限（范围 3~10000），不足时返回退化几何失败。 |
| `ContourSelection` | 轮廓选择 | `enum` | BestResidual | LargestContour/最大轮廓/最长边缘链；BestResidual/拟合残差最优轮廓；AllContours/合并全部候选轮廓 | Yes | 多候选轮廓或亚像素边缘链的筛选方式：取最长链、按目标图元拟合内点 RMSE 择优或合并全部点集。 |
| `RobustMethod` | 鲁棒方法 | `enum` | LeastSquares | LeastSquares/L2 最小二乘；Ransac/RANSAC 随机抽样一致；GeoHuber/GeoHuber (几何正交Huber)；GeoTukey/GeoTukey (几何正交Tukey)；RansacGeoTukey/RansacGeoTukey (RANSAC+几何Tukey) | Yes | 鲁棒几何拟合估计器；存在局部毛刺、缺口或强离群点时推荐使用 RansacGeoTukey 或 GeoTukey。 |
| `RansacIterations` | RANSAC迭代次数 | `int` | 200 | [10, 5000] | Yes | RANSAC 或 RansacGeoTukey 模式下随机最小样本集抽样的最大迭代轮数（范围 10~5000）。 |
| `RansacInlierThreshold` | RANSAC内点阈值 | `double` | 2 | [0.1, 100] | Yes | RANSAC 判定数据点属于一致内点的最大正交几何距离阈值（px，范围 0.1~100.0）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 用于提取二值轮廓或 Devernay 亚像素边缘链、以及绘制拟合几何叠加层的输入图像。 |
| `Points` | 输入点集 | `PointList` | No | 可选上游亚像素点集输入（PointSource=InputPoints 时直接拟合该点集并在输入图像上绘制结果）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 叠加绘制了拟合几何图元（直线/圆/椭圆）及内点/离群点权重着色的可视化图像。 |
| `FitResult` | 拟合结果 | `Any` | 结构化拟合结果字典（Dictionary<string, object>，含 Geometry 几何参数字典、InlierCount/InlierRatio、ResidualMean/ResidualRmse/ResidualMax、UncertaintyPx 与 Confidence）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `ContourSelection` | metadata; - | visible: -; hidden: ALL(PointSource == InputPoints) | enabled: -; disabled: ALL(PointSource == InputPoints) | ALL(PointSource == InputPoints) | - | - | `GEOFIT_CONTOUR_SELECTION_NOT_USED_FOR_INPUT_POINTS` |
| `EdgeHighThreshold` | metadata; - | visible: -; hidden: ALL(PointSource != SubpixelEdges) | enabled: -; disabled: ALL(PointSource != SubpixelEdges) | ALL(PointSource != SubpixelEdges) | - | - | `GEOFIT_EDGE_HIGH_ONLY_IN_SUBPIXEL_MODE` |
| `EdgeLowThreshold` | metadata; - | visible: -; hidden: ALL(PointSource != SubpixelEdges) | enabled: -; disabled: ALL(PointSource != SubpixelEdges) | ALL(PointSource != SubpixelEdges) | - | - | `GEOFIT_EDGE_LOW_ONLY_IN_SUBPIXEL_MODE` |
| `EdgeSigma` | metadata; - | visible: -; hidden: ALL(PointSource != SubpixelEdges) | enabled: -; disabled: ALL(PointSource != SubpixelEdges) | ALL(PointSource != SubpixelEdges) | - | - | `GEOFIT_EDGE_SIGMA_ONLY_IN_SUBPIXEL_MODE` |
| `MinArea` | metadata; - | visible: -; hidden: ALL(PointSource != ThresholdContour) | enabled: -; disabled: ALL(PointSource != ThresholdContour) | ALL(PointSource != ThresholdContour) | - | - | `GEOFIT_MINAREA_ONLY_IN_CONTOUR_MODE` |
| `Threshold` | metadata; - | visible: -; hidden: ALL(PointSource != ThresholdContour) | enabled: -; disabled: ALL(PointSource != ThresholdContour) | ALL(PointSource != ThresholdContour) | - | - | `GEOFIT_THRESHOLD_ONLY_IN_CONTOUR_MODE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U | 1, 3, 4 | Verified support for CV_8U, CV_16U, CV_16S, CV_32F, and CV_64F grayscale, BGR, and BGRA images. | Explicit color-to-gray conversion (BT.601 via Cv2.Split for CV_16SC3/C4 and CV_64FC3/C4); CV_8U stays native, higher depths use overflow-safe linear range scaling to [0, 255] CV_8UC1. | Visualization Image output is always CV_8UC3. | Consistent [0, 255] working luminance domain across ThresholdContour and SubpixelEdges paths. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1 | CV_8U C1 processes directly; C3/C4 convert via explicit grayscale luminance (BT.601 for CV_16S/CV_64F); higher depths scale linearly with overflow protection to [0, 255] CV_8UC1. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray (BT.601 for CV_16S/CV_64F); CV_16U/CV_16S/CV_32F/CV_64F -> overflow-safe affine range scaling to [0, 255] CV_8UC1 (constant image maps to 0). | Visualization Image output is always CV_8UC3; fitted geometry and residual statistics are double-precision values. | Consistent [0, 255] working luminance domain across ThresholdContour and Devernay SubpixelEdges paths. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | CV_8U C1 processes directly; C3/C4 convert via explicit grayscale luminance (BT.601 for CV_16S/CV_64F); higher depths scale linearly with overflow protection to [0, 255] CV_8UC1. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray (BT.601 for CV_16S/CV_64F); CV_16U/CV_16S/CV_32F/CV_64F -> overflow-safe affine range scaling to [0, 255] CV_8UC1 (constant image maps to 0). | Visualization Image output is always CV_8UC3; fitted geometry and residual statistics are double-precision values. | Consistent [0, 255] working luminance domain across ThresholdContour and Devernay SubpixelEdges paths. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | CV_8U C1 processes directly; C3/C4 convert via explicit grayscale luminance (BT.601 for CV_16S/CV_64F); higher depths scale linearly with overflow protection to [0, 255] CV_8UC1. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray (BT.601 for CV_16S/CV_64F); CV_16U/CV_16S/CV_32F/CV_64F -> overflow-safe affine range scaling to [0, 255] CV_8UC1 (constant image maps to 0). | Visualization Image output is always CV_8UC3; fitted geometry and residual statistics are double-precision values. | Consistent [0, 255] working luminance domain across ThresholdContour and Devernay SubpixelEdges paths. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout; expected 1, 3, or 4 channels. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native execution. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | Unsupported bit depth for geometric fitting image input. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native execution. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`2486814BD3BBD6D425186CB4DFBD323FE4402705BDAF9E3E410A17B302F53CEF`
- `type:ClearVision.Product.Infrastructure.Operators.DevernaySubpixelEdgeEngine`
- `type:ClearVision.Product.Infrastructure.Operators.GeometricFittingCircleSolver`
- `type:ClearVision.Product.Infrastructure.Operators.GeometricFittingCore`
- `type:ClearVision.Product.Infrastructure.Operators.GeometricFittingEllipseSolver`
- `type:ClearVision.Product.Infrastructure.Operators.GeometricFittingEngine`
- `type:ClearVision.Product.Infrastructure.Operators.GeometricFittingImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.GeometricFittingLineSolver`
- `type:ClearVision.Product.Infrastructure.Operators.GeometricFittingMath`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 点集拟合为 O((R + I) * N)（R 为 RANSAC 迭代数，I 为 IRLS 轮数，N 为拟合点数）；含图像边缘/轮廓提取时附加 O(W*H) |
| 典型耗时 (Typical Latency) | InputPoints 点云直通（数百点）约 0.1~1.5 ms；含 2MP 图像 Devernay 亚像素边缘提取约 8~25 ms |
| 内存特征 (Memory Profile) | InputPoints 模式为 O(W*H + N)（结果可视化图像与点云权重缓冲）；SubpixelEdges 模式附加 O(W*H) 双精度梯度场缓冲 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 16 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：承接卡尺、圆弧卡尺或亚像素边缘算子输出的点集（InputPoints），对含局部毛刺、遮挡离群点的直线、圆弧或椭圆进行高精度鲁棒几何拟合。
- 适合 (Suitable)：直接从灰度图开启 SubpixelEdges + RansacGeoTukey，在原分辨率下提取 Devernay 连续亚像素边缘链并拟合最优残差几何图元。
- 不适合 (Not Suitable)：圆弧或椭圆有效角度覆盖极短（如低于 30°）且伴随高噪声的场景，此时代数与几何圆锥曲线参数病态易导致半径或长短轴发散。
- 不适合 (Not Suitable)：同一合并点云（AllContours）中包含多个分离目标且目标点数相当、未通过上游 ROI 隔离的多实例同时拟合（本算子单次拟合单个最优图元）。

## 已知限制 / Known Limitations
1. 直线至少需 2 点、圆至少需 3 点、椭圆至少需 5 个非共线有效点，点数低于理论下限或 MinPoints 时返回 DegenerateGeometry 失败。
2. 默认 PointSource=ThresholdContour 与 RobustMethod=LeastSquares 为历史流程兼容配置，高精度工业计量建议切换为 SubpixelEdges 或 InputPoints 并配合 GeoTukey / RansacGeoTukey。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.3.0 | 2026-12-24 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
