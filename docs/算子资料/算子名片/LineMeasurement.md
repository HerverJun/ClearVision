# 直线测量 / LineMeasurement

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `LineMeasurementOperator` |
| 枚举值 (Enum) | `OperatorType.LineMeasurement` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `Measurement` |
| 分类 (Category) | 测量 |
| 分类顺序 (CategoryOrder) | 7 |
| 版本 (Version) | `1.4.0` |
| 生命周期 (Lifecycle) | 稳定 `Stable` |
| 生命周期说明 (Lifecycle Note) | - |
| 默认隐藏 (Default Hidden) | No |
| AI 默认推荐 (Default AI Recommendation) | Yes |
| AI 必须披露状态 (Requires Disclosure) | No |
| Execution | `Implemented` |
| AlgorithmQuality | `SyntheticBenchmarkEvidence` |
| ProductionReadiness | `Unknown` |
| FieldValidation | `NotValidated` |
| Quality Evidence Refs | quality/evals/reports/operator-product-e2e-baseline-acceptance.json<br>quality/evals/reports/operator-product-e2e-after-acceptance.json<br>quality/evals/reports/operator-product-e2e-phase5-comparison.json<br>quality/evals/reports/operator-quality-phase5-evidence.json |
| Evidence Scope | `ModeAggregate` |
| Evidence Identity | `clearvision-operator-quality-phase5-evidence@1.0.0:b937c489f0c3cd36387b35663e7490b52aa32d9708e6ab3e92f3722ff2f95210/line-formal-product-e2e` |
| Mode Evidence | Method=FitLine; FitLoss=L2(default): SyntheticBenchmarkEvidence; adopted=True; default=True; Aggregate old/current default accuracy, failure and diagnostic-summary conformance on validation/test; no per-case diagnostic fingerprint is claimed.<br>Method=FitLine; FitLoss=Welsch: SyntheticBenchmarkValidated; adopted=True; default=False; Accepted opt-in: validation RMSE/P95 improved; independent test RMSE and P95 improved with unchanged failure/ambiguity and written cost budgets passed. |
| 标签 (Tags) | `AlgorithmQuality:SyntheticBenchmarkEvidence`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:Measurement`, `分类显示:测量`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于检测直线特征，输出方向、跨度和拟合质量诊断，支持可选物理空间 Steger 高斯导数卡尺精修。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `霍夫初值引导的多截面 Steger 高斯导数卡尺重采样与正交 IRLS 直线计量` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：先经 Canny 与霍夫/概率霍夫提取候选种子线段，再沿种子线均布 16~128 个法向正交截面条带重采样一维灰度剖面，采用物理空间 1D Steger 高斯导数（或传统条纹中心）精定位亚像素边缘点；最后通过 Cv2.FitLine(L2) 或 GeometryRefinementKernel 正交距离 Huber/Welsch IRLS 拟合直线，输出方向角、跨度、残差诊断及角度不确定度测量证据。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 8 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `LineMeasurementCore（多截面高斯导数重采样）, GeometryRefinementKernel.RefineLine（正交 IRLS 精化）, IndustrialCaliperKernel.SampleBandProfile, MeasurementEvidenceFactory, Cv2.Canny / HoughLines / HoughLinesP / FitLine`
- `Cv2.Canny`
- `Cv2.FitLine`
- `Cv2.Split`
- `Cv2.Add`
- `Cv2.MinMaxLoc`
- `Cv2.Compare`
- `Cv2.Line`
- `Cv2.HoughLines`
- `Cv2.HoughLinesP`
- `GeometryRefinementKernel.RefineLine`
- `IndustrialCaliperKernel.SampleBandProfile`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Method` | 检测方法 | `enum` | ProbabilisticHough | HoughLines/霍夫直线；ProbabilisticHough/概率霍夫直线；FitLine/拟合直线 | Yes | 直线种子检测算法：HoughLines 全域标准霍夫直线，ProbabilisticHough 概率霍夫线段，FitLine 最优单主线拟合。 |
| `Threshold` | 累加阈值 | `int` | 100 | >= 1 | Yes | 霍夫变换累加器投票阈值（≥1，整数），值越大要求共线边缘点越多、抗杂散误检越强。 |
| `MinLength` | 最小长度 | `double` | 50 | >= 0 | Yes | 允许保留的最小线段像素长度下限（px，≥0，仅在 ProbabilisticHough 与 FitLine 模式下生效）。 |
| `MaxGap` | 最大间隙 | `double` | 10 | >= 0 | Yes | 共线边缘段之间允许桥接合并的最大断裂像素间隙（px，≥0，HoughLines 模式下不生效）。 |
| `FitLoss` | 拟合损失 | `enum` | L2 | L2/L2 最小二乘兼容；Huber/Huber 正交抗差损失；Welsch/Welsch 强抗差正交损失 | Yes | 直线重拟合损失函数；选用 Huber 或 Welsch 时启用无静默回退的正交几何距离 IRLS 抗差精化。 |
| `EdgeModel` | 边缘精修模型 | `enum` | Legacy | Legacy/传统条纹(兼容)；GaussianDerivative/物理空间高斯导数(Steger 1D) | Yes | 沿种子线法向多截面卡尺重采样的边缘模型：Legacy 传统条纹中心兼容模式，或物理空间 1D Steger 高斯导数模型。 |
| `SigmaPx` | 高斯导数 Sigma(px) | `double` | 1.2 | [0.5, 10] | Yes | GaussianDerivative 边缘精修模式下法向剖面一维高斯导数平滑核标准差 σ（px，范围 0.5~10.0）。 |
| `EdgeThreshold` | 高斯导数边缘阈值 | `double` | 18 | [1, 255] | Yes | GaussianDerivative 边缘精修模式下法向剖面边缘响应梯度对比度阈值（范围 1.0~255.0）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待检测与精修直线特征的输入图像（支持单通道或多通道图像，内部自动规范化为单通道灰度处理）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 叠加绘制了全部检出并精修后的绿色直线段的可视化彩色图像。 |
| `Angle` | 角度 | `Float` | 最优候选直线的归一化方向角（deg，多线检出时按残差均值升序与长度降序取首位）。 |
| `Length` | 长度 | `Float` | 最优候选直线段在图像内的欧氏像素跨度长度（px）。 |
| `Line` | 直线数据 | `LineData` | 最优候选直线的结构化几何对象（LineData，含首尾端点像素坐标 StartX/StartY/EndX/EndY）。 |
| `LineCount` | 直线数量 | `Integer` | 检出并通过拟合质量门禁的有效直线总数量。 |
| `MeasurementEvidence` | 测量证据 | `Any` | 标准化角度测量证据对象（MeasurementEvidence，主值为直线方向角 deg，含角度标准差 SigmaAngleDegrees、协方差及质量标记）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `EdgeThreshold` | metadata; - | visible: -; hidden: ALL(EdgeModel != GaussianDerivative) | enabled: -; disabled: ALL(EdgeModel != GaussianDerivative) | ALL(EdgeModel != GaussianDerivative) | - | - | `LINE_EDGE_THRESHOLD_ONLY_IN_GAUSSIAN_DERIVATIVE` |
| `MaxGap` | metadata; - | visible: -; hidden: ALL(Method == HoughLines) | enabled: -; disabled: ALL(Method == HoughLines) | ALL(Method == HoughLines) | - | - | `LINE_MAX_GAP_UNUSED_IN_HOUGH_LINES` |
| `MinLength` | metadata; - | visible: -; hidden: ALL(Method == HoughLines) | enabled: -; disabled: ALL(Method == HoughLines) | ALL(Method == HoughLines) | - | - | `LINE_MIN_LENGTH_UNUSED_IN_HOUGH_LINES` |
| `SigmaPx` | metadata; - | visible: -; hidden: ALL(EdgeModel != GaussianDerivative) | enabled: -; disabled: ALL(EdgeModel != GaussianDerivative) | ALL(EdgeModel != GaussianDerivative) | - | - | `LINE_SIGMA_ONLY_IN_GAUSSIAN_DERIVATIVE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U | 1, 3, 4 | Exact support for CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown). | CV_8UC1 used directly; 3/4-channel inputs converted via BT.601 luminance weighting (channel split for CV_16S/CV_64F) and non-8U inputs scaled via overflow-safe linear range scaling. | Output Image is CV_8UC3 with safe local SubMat overlay supporting wide canvases up to 32768 px. | Non-finite values in CV_32F/CV_64F inputs are rejected fail-closed. | OverflowSafeLinearRangeScaling_RejectNonFiniteFor32FAnd64F | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | CV_8S and CV_32S depths are not supported for LineMeasurement input images. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are supported for line detection and subpixel Steger Gaussian-derivative caliper refinement; multi-channel CV_16S/CV_64F use BT.601 channel split conversion and non-8U inputs are linearly scaled to CV_8UC1 working luminance without overflow. | `Allowed` | `VerifiedSupport` | Non-CV_8UC1 inputs are converted to single-channel CV_8UC1 working luminance via BT.601 channel weighting and overflow-safe linear range scaling. | Output Image is a CV_8UC3 visualization canvas with detected and refined green line segments overlaid using safe local SubMat drawing. | Floating-point CV_32F and CV_64F inputs reject NaN and Infinity fail-closed with IMAGE_NONFINITE_INPUT. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are supported for line detection and subpixel Steger Gaussian-derivative caliper refinement; multi-channel CV_16S/CV_64F use BT.601 channel split conversion and non-8U inputs are linearly scaled to CV_8UC1 working luminance without overflow. | `Allowed` | `VerifiedConversion` | Non-CV_8UC1 inputs are converted to single-channel CV_8UC1 working luminance via BT.601 channel weighting and overflow-safe linear range scaling. | Output Image is a CV_8UC3 visualization canvas with detected and refined green line segments overlaid using safe local SubMat drawing. | Floating-point CV_32F and CV_64F inputs reject NaN and Infinity fail-closed with IMAGE_NONFINITE_INPUT. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are supported for line detection and subpixel Steger Gaussian-derivative caliper refinement; multi-channel CV_16S/CV_64F use BT.601 channel split conversion and non-8U inputs are linearly scaled to CV_8UC1 working luminance without overflow. | `Allowed` | `VerifiedConversion` | Non-CV_8UC1 inputs are converted to single-channel CV_8UC1 working luminance via BT.601 channel weighting and overflow-safe linear range scaling. | Output Image is a CV_8UC3 visualization canvas with detected and refined green line segments overlaid using safe local SubMat drawing. | Floating-point CV_32F and CV_64F inputs reject NaN and Infinity fail-closed with IMAGE_NONFINITE_INPUT. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Two-channel images are outside the supported LineMeasurement input contract (supported channels: 1, 3, 4). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`53F44715B92CFAAE12BAF1CA0A0046D7E10F506C7141E5641C14FC3F6DF45974`
- `type:ClearVision.Product.Infrastructure.Operators.CaliperMeasurementEngine`
- `type:ClearVision.Product.Infrastructure.Operators.GeometryRefinementKernel`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.IndustrialCaliperKernel`
- `type:ClearVision.Product.Infrastructure.Operators.LineMeasurementCore`
- `type:ClearVision.Product.Infrastructure.Operators.LineMeasurementImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.MeasurementEvidenceFactory`
- `type:ClearVision.Product.Infrastructure.Operators.MeasurementGeometryHelper`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `DiagnosticsAvailable` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `OutlierCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `RefineAlgorithm` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `ResidualMax` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `ResidualMean` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `SeedAlgorithm` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `StatusCode` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H + L_cand * K * S)（Canny/Hough 为 O(W*H)，L_cand 为候选线数，K 为法向截面数 16~128，S 为单截面采样数） |
| 典型耗时 (Typical Latency) | 2MP 图像常规单主线或少量候选直线精修约 2~8 ms |
| 内存特征 (Memory Profile) | O(W*H + K*S)（单通道灰度/边缘/彩色结果图像及多截面一维采样缓冲） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 7 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：PCB 板边、机加工零件基准边、导轨边缘或激光条纹的亚像素方向角与跨度精密计量。
- 适合 (Suitable)：边缘局部存在毛刺、缺口或焊点干扰，需依赖 GaussianDerivative 多截面重采样与 Huber/Welsch 正交抗差拟合抑制离群点的场景。
- 不适合 (Not Suitable)：长度短于 12 px 的极短微线段精修（不足以布置法向卡尺重采样截面）。
- 不适合 (Not Suitable)：对比度极弱导致固定 Canny(50, 150) 边缘图无法形成有效霍夫投票种子的场景（建议改用卡尺工具提取点集后接几何拟合）。

## 已知限制 / Known Limitations
1. 经法向卡尺重采样精修后的直线会按图像边界裁剪为贯穿线段（ImageSpan），因此精修后输出的 Length 表示该直线贯穿画幅的有效跨度而非局部断续边缘长度。
2. 当 FitLoss 设为 Huber 或 Welsch 时严格执行无旧版 L2 静默回退策略，若所有候选线正交精化均退化则直接返回 NoFeature 失败。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.4.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
