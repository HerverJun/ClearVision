# 卡尺工具 / CaliperTool

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `CaliperToolOperator` |
| 枚举值 (Enum) | `OperatorType.CaliperTool` |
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
| AlgorithmQuality | `SyntheticBenchmarkEvidence` |
| ProductionReadiness | `Unknown` |
| FieldValidation | `NotValidated` |
| Quality Evidence Refs | quality/evals/reports/operator-precision-baseline-acceptance.json<br>quality/evals/reports/operator-precision-after-acceptance.json<br>quality/evals/reports/operator-precision-phase5-comparison.json<br>quality/evals/reports/operator-quality-phase5-evidence.json |
| Evidence Scope | `ModeAggregate` |
| Evidence Identity | `clearvision-operator-quality-phase5-evidence@1.0.0:b937c489f0c3cd36387b35663e7490b52aa32d9708e6ab3e92f3722ff2f95210/caliper-kernel-candidate-rejected` |
| Mode Evidence | EdgeModel=Legacy(default): SyntheticBenchmarkEvidence; adopted=True; default=True; Compatibility default retained.<br>EdgeModel=GaussianDerivative(candidate): SyntheticBenchmarkEvidence; adopted=False; default=False; Rejected: formal-detector seeded RMSE/P95 regressed and managed allocation exceeded budget. |
| 标签 (Tags) | `AlgorithmQuality:SyntheticBenchmarkEvidence`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:Measurement`, `分类显示:测量`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于沿扫描带检测单边缘或边缘对并输出亚像素位置与宽度，支持物理空间 Steger 高斯导数、截尾鲁棒投影与宽度评分非相邻配对。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `一维条带鲁棒投影与物理空间 Steger 高斯导数卡尺测量` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：在经严格边界校验的搜索矩形 ROI 内构建一维扫描带，支持 CV_8U/CV_16U/CV_32F（1/3/4 通道，32F 前置拦截 NaN/Infinity）保精度连续灰度采样与法向 α-截尾均值鲁棒投影；支持物理空间 1D Steger 高斯一阶导数亚像素边缘定位（含残差 RMSE 与定位不确定度估计）及梯度质心/梯度矩兼容模式；随后按模式执行单边缘优选，或结合极性组合、宽度上下界与期望宽度偏置的非相邻边缘对评分匹配，并在 CV_8UC3 画布上经 [-16384, 16384] Liang-Barsky 视口裁剪安全绘制叠加层。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`SearchRegion`。
- 参数解析覆盖 17 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `CaliperToolCore + CaliperMeasurementEngine（ComputeTrimmedMean 截尾投影 / DetectEdgesGaussianDerivative 高斯导数 / BuildScoredPairs 评分配对 / SelectSingleEdges）, IndustrialCaliperKernel, OperatorImageDepthHelper, MeasurementEvidenceFactory`
- `Cv2.CheckRange`
- `Cv2.MinMaxLoc`
- `Cv2.Line`
- `Cv2.Circle`
- `Cv2.PutText`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `IndustrialCaliperKernel.SampleBandProfile`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Direction` | 方向 | `enum` | Horizontal | Horizontal/水平扫描；Vertical/垂直扫描；Custom/自定义角度 | Yes | 卡尺一维扫描方向：水平、垂直或按 Angle 参数指定的自定义旋转角度方向。 |
| `Angle` | 角度 | `double` | 0 | [-180, 180] | Yes | Direction 为 Custom 时的扫描线角度（°，范围 -180°~180°，图像坐标系下顺时针为正）。 |
| `Polarity` | 极性 | `enum` | Both | DarkToLight/由暗到亮；LightToDark/由亮到暗；Both/任意极性 | Yes | 沿扫描正方向允许检出的边缘灰度跃迁极性（由暗到亮、由亮到暗或双向均检）。 |
| `EdgeThreshold` | 边缘阈值 | `double` | 18 | [1, 255] | Yes | 边缘响应对比度梯度阈值（范围 1~255），低于该阈值的弱灰度跃迁将被抑制。 |
| `ExpectedCount` | 期望数量 | `int` | 1 | [1, 100] | Yes | 期望至少检出的边缘对数量（edge_pairs 模式）或单边缘数量（single_edge 模式），不足时返回 NoFeature 失败。 |
| `MeasureMode` | 测量模式 | `enum` | edge_pairs | edge_pairs/边缘对测宽；single_edge/单边缘定位 | Yes | 卡尺测量模式：edge_pairs 配对测量条带/缝隙宽度，single_edge 定位单条或多条独立边缘。 |
| `PairDirection` | 配对方向 | `enum` | any | positive_to_negative/正到负极性（暗底亮条）；negative_to_positive/负到正极性（亮底暗槽）；any/不限极性组合 | Yes | 边缘对模式下首尾两条边缘的极性配对方向约束（正到负对应亮目标，负到正对应暗凹槽）。 |
| `PairSelect` | Pair Select | `enum` | First | First/首对；Last/末对；Strongest/对比度最强；BestScore/综合评分最优；ClosestToCenter/最靠近扫描中心 | Yes | 候选边缘对筛选策略；选用非 First 或设置宽度约束时将启用非相邻边缘对综合评分优选。 |
| `EdgeSelect` | Edge Select | `enum` | First | First/首条边缘；Last/末条边缘；Strongest/梯度最强边缘；ClosestToCenter/最靠近中心边缘；All/全部边缘 | Yes | 单边缘模式（single_edge）下从检出候选边缘中筛选目标边缘的排序策略。 |
| `ExpectedWidth` | Expected Width (px) | `double` | 0 | [0, 10000] | Yes | 边缘对期望标称宽度（px）；设为 0 表示不启用期望宽度偏置，大于 0 时参与非相邻配对评分。 |
| `MinWidth` | Min Width (px) | `double` | 0 | [0, 10000] | Yes | 边缘对允许的最小像素宽度下界（px）；设为 0 表示不限制最小宽度。 |
| `MaxWidth` | Max Width (px) | `double` | 0 | [0, 10000] | Yes | 边缘对允许的最大像素宽度上界（px）；设为 0 表示不限制最大宽度。 |
| `SubpixelAccuracy` | 亚像素精度 | `bool` | false | - | Yes | 是否启用亚像素边缘精定位；关闭时检出边缘位置将四舍五入量化至整采样步距。 |
| `SubPixelMode` | 亚像素模式 | `enum` | gradient_centroid | gradient_centroid/梯度质心法；gradient_moment/梯度矩法；gaussian_derivative/一维高斯导数 (Steger 1D)；zernike/Zernike 兼容别名 | Yes | 亚像素边缘定位模型，推荐使用物理空间一维 Steger 高斯导数以获得统计定位不确定度。 |
| `SigmaPx` | Gaussian Sigma (px) | `double` | 1.2 | [0.5, 10] | Yes | gaussian_derivative 模式下的一维高斯导数平滑核标准差 σ（px，范围 0.5~10.0）。 |
| `ProjectionWidth` | Projection Width (px) | `double` | 0 | [0, 2000] | Yes | 垂直于扫描方向的条带投影积分宽度（px）；设为 0 表示自动铺满搜索区域的最大法向跨度。 |
| `ProjectionTrimRatio` | Projection Trim Ratio | `double` | 0 | [0, 0.45] | Yes | 法向条带投影 α-截尾均值单侧剔除比例（0~0.45）；0 为普通均值，大于 0 可抑制局部脏污与反光离群像素。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待执行一维卡尺边缘扫描的输入图像（支持 CV_8U / CV_16U / CV_32F 位深的 1 通道灰度、3 通道 BGR 或 4 通道 BGRA 图像，计算于像素域 px）。 |
| `SearchRegion` | 搜索区域 | `Rectangle` | No | 卡尺扫描矩形 ROI（Rect 或含 X/Y/Width/Height 像素坐标的字典）；未连接时默认使用整幅图像范围。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 叠加绘制了扫描中心线、检出边缘点及测得宽度或边缘位置读数的可视化图像。 |
| `Width` | 宽度 | `Float` | 边缘对模式下测得的平均边缘对像素宽度（px）；单边缘模式下固定输出 0。 |
| `EdgePosition` | 边缘位置 | `Float` | 主边缘沿扫描线距扫描起点的物理像素位置（px）；边缘对模式下取首对第一条边缘位置。 |
| `EdgePairs` | 边缘点对 | `PointList` | 图像像素坐标系下的边缘点序列（List<Position>，px）：边缘对模式按对依次排列首尾端点，单边缘模式为所选边缘点列表。 |
| `PairCount` | 边缘对数量 | `Integer` | 满足极性约束、宽度上下界及选择策略的有效边缘对数量；单边缘模式下固定为 0。 |
| `PairDistances` | 边缘对间距列表 | `Any` | 各有效边缘对的欧氏像素间距列表（List<double>，单位 px）；单边缘模式下为空列表。 |
| `AverageDistance` | 平均间距 | `Float` | 所有选中有效边缘对的像素间距算术平均值（px）。 |
| `DistanceStdDev` | 间距标准差 | `Float` | 多组有效边缘对像素间距的样本标准差（px）；单对或单边缘模式下为 0。 |
| `MeasurementEvidence` | 测量证据 | `Any` | 标准化测量证据对象（MeasurementEvidence，含主测量值 px、定位不确定度 UncertaintyPx、溯源模型与 Ambiguous 等质量标记）。 |
| `EdgeDiagnostics` | 边缘诊断 | `Any` | 逐边缘诊断字典数组（Dictionary<string, object>[]，含 Index、Model、ResidualRmse、LocalizationSigmaPx、Strength、PhysicalPositionPx、Ambiguous 与 Polarity）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `Angle` | metadata; - | visible: -; hidden: ALL(Direction != Custom) | enabled: -; disabled: ALL(Direction != Custom) | ALL(Direction != Custom) | - | - | `CALIPER_ANGLE_ONLY_IN_CUSTOM_DIRECTION` |
| `EdgeSelect` | metadata; - | visible: -; hidden: ALL(MeasureMode != single_edge) | enabled: -; disabled: ALL(MeasureMode != single_edge) | ALL(MeasureMode != single_edge) | - | - | `CALIPER_EDGE_SELECT_ONLY_IN_SINGLE_EDGE` |
| `ExpectedWidth` | metadata; - | visible: -; hidden: ALL(MeasureMode != edge_pairs) | enabled: -; disabled: ALL(MeasureMode != edge_pairs) | ALL(MeasureMode != edge_pairs) | - | - | `CALIPER_PAIR_PARAMS_ONLY_IN_EDGE_PAIRS` |
| `MaxWidth` | metadata; - | visible: -; hidden: ALL(MeasureMode != edge_pairs) | enabled: -; disabled: ALL(MeasureMode != edge_pairs) | ALL(MeasureMode != edge_pairs) | - | - | `CALIPER_PAIR_PARAMS_ONLY_IN_EDGE_PAIRS` |
| `MinWidth` | metadata; - | visible: -; hidden: ALL(MeasureMode != edge_pairs) | enabled: -; disabled: ALL(MeasureMode != edge_pairs) | ALL(MeasureMode != edge_pairs) | - | - | `CALIPER_PAIR_PARAMS_ONLY_IN_EDGE_PAIRS` |
| `PairDirection` | metadata; - | visible: -; hidden: ALL(MeasureMode != edge_pairs) | enabled: -; disabled: ALL(MeasureMode != edge_pairs) | ALL(MeasureMode != edge_pairs) | - | - | `CALIPER_PAIR_PARAMS_ONLY_IN_EDGE_PAIRS` |
| `PairSelect` | metadata; - | visible: -; hidden: ALL(MeasureMode != edge_pairs) | enabled: -; disabled: ALL(MeasureMode != edge_pairs) | ALL(MeasureMode != edge_pairs) | - | - | `CALIPER_PAIR_PARAMS_ONLY_IN_EDGE_PAIRS` |
| `SigmaPx` | metadata; - | visible: -; hidden: ALL(SubPixelMode != gaussian_derivative) | enabled: -; disabled: ALL(SubPixelMode != gaussian_derivative) | ALL(SubPixelMode != gaussian_derivative) | - | - | `CALIPER_SIGMA_ONLY_IN_GAUSSIAN_DERIVATIVE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_32F, CV_64F | 1, 3, 4 | Exact support is declared for CV_8U, CV_16U, and finite CV_32F grayscale (C1), BGR (C3), and BGRA (C4) images. | C3/C4 convert at source bit depth via BGR2GRAY/BGRA2GRAY; CV_16U and finite CV_32F map via explicit affine range scaling to continuous CV_64F [0, 255] intensity precision without 8-bit byte truncation. | Output Image is always a CV_8UC3 visualization canvas generated via EnsureBgr8VisualizationCanvas; numeric outputs emit finite pixel-domain measurements. | EdgeThreshold operates in the 0..255 continuous grayscale contrast domain across both Steger 1D Gaussian-derivative and legacy gradient modes. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1 | Admitted grayscale (C1), BGR (C3), or BGRA (C4) input across single_edge and edge_pairs 1D caliper measurement modes. | `Allowed` | `VerifiedSupport` | Single-channel 8-bit grayscale runs natively in 1D caliper band projection and subpixel edge localization; visualization renders on CV_8UC3. | Output Image port is always a 3-channel 8-bit BGR visualization canvas (CV_8UC3) with [-16384, 16384] Liang-Barsky viewport-clipped overlays; scalar and point outputs emit finite pixel-domain double measurements. | Native 0..255 grayscale contrast domain for EdgeThreshold (1..255) across Steger 1D Gaussian-derivative and legacy gradient estimators. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4 | Admitted grayscale (C1), BGR (C3), or BGRA (C4) input across single_edge and edge_pairs 1D caliper measurement modes. | `Allowed` | `VerifiedConversion` | BGR/BGRA converts to CV_8UC1 via BGR2GRAY/BGRA2GRAY without depth rescaling before 1D caliper band projection; visualization renders on CV_8UC3. | Output Image port is always a 3-channel 8-bit BGR visualization canvas (CV_8UC3) with [-16384, 16384] Liang-Barsky viewport-clipped overlays; scalar and point outputs emit finite pixel-domain double measurements. | Native 0..255 grayscale contrast domain for EdgeThreshold (1..255) across Steger 1D Gaussian-derivative and legacy gradient estimators. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_16UC1 | Admitted grayscale (C1), BGR (C3), or BGRA (C4) input across single_edge and edge_pairs 1D caliper measurement modes. | `Allowed` | `VerifiedConversion` | CV_16UC1 maps via explicit affine range scaling into continuous double-precision [0, 255] intensity domain preserving 16-bit sub-LSB continuity; visualization renders on CV_8UC3. | Output Image port is always a 3-channel 8-bit BGR visualization canvas (CV_8UC3) with [-16384, 16384] Liang-Barsky viewport-clipped overlays; scalar and point outputs emit finite pixel-domain double measurements. | Continuous 0..255 double-precision contrast domain preserving native 16U/32F sub-LSB continuity without 8-bit integer truncation prior to caliper profile sampling. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_16UC3, CV_16UC4 | Admitted grayscale (C1), BGR (C3), or BGRA (C4) input across single_edge and edge_pairs 1D caliper measurement modes. | `Allowed` | `VerifiedConversion` | BGR/BGRA converts at native 16-bit depth to CV_16UC1, then maps via explicit affine range scaling into continuous double-precision [0, 255] intensity domain; visualization renders on CV_8UC3. | Output Image port is always a 3-channel 8-bit BGR visualization canvas (CV_8UC3) with [-16384, 16384] Liang-Barsky viewport-clipped overlays; scalar and point outputs emit finite pixel-domain double measurements. | Continuous 0..255 double-precision contrast domain preserving native 16U/32F sub-LSB continuity without 8-bit integer truncation prior to caliper profile sampling. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1 | Admitted grayscale (C1), BGR (C3), or BGRA (C4) input across single_edge and edge_pairs 1D caliper measurement modes. | `Allowed` | `VerifiedConversion` | Finite CV_32FC1 maps via explicit affine range scaling (with subnormal-safe ratio fallback) into continuous double-precision [0, 255] intensity domain; visualization renders on CV_8UC3. | Output Image port is always a 3-channel 8-bit BGR visualization canvas (CV_8UC3) with [-16384, 16384] Liang-Barsky viewport-clipped overlays; scalar and point outputs emit finite pixel-domain double measurements. | Continuous 0..255 double-precision contrast domain preserving native 16U/32F sub-LSB continuity without 8-bit integer truncation prior to caliper profile sampling. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC3, CV_32FC4 | Admitted grayscale (C1), BGR (C3), or BGRA (C4) input across single_edge and edge_pairs 1D caliper measurement modes. | `Allowed` | `VerifiedConversion` | BGR/BGRA converts at native 32-bit float depth to finite CV_32FC1, then maps via explicit affine range scaling into continuous double-precision [0, 255] intensity domain; visualization renders on CV_8UC3. | Output Image port is always a 3-channel 8-bit BGR visualization canvas (CV_8UC3) with [-16384, 16384] Liang-Barsky viewport-clipped overlays; scalar and point outputs emit finite pixel-domain double measurements. | Continuous 0..255 double-precision contrast domain preserving native 16U/32F sub-LSB continuity without 8-bit integer truncation prior to caliper profile sampling. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC3, CV_64FC4 | Signed integer and 64-bit floating-point bit depths are not admitted; CaliperTool supports CV_8U, CV_16U, and finite CV_32F. | `Rejected` | `VerifiedRejection` | None | No output; rejected before caliper profile sampling. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_8SC2, CV_16UC2, CV_16SC2, CV_32SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout; CaliperTool requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA. | `Rejected` | `VerifiedRejection` | None | No output; rejected before caliper profile sampling. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`66B04B8EA4EB96E65118D48E0D0869F336B472E969CE8623DE01AABD41EF9D34`
- `type:ClearVision.Product.Infrastructure.Operators.CaliperMeasurementEngine`
- `type:ClearVision.Product.Infrastructure.Operators.CaliperToolCore`
- `type:ClearVision.Product.Infrastructure.Operators.CaliperToolImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.IndustrialCaliperKernel`
- `type:ClearVision.Product.Infrastructure.Operators.MeasurementEvidenceFactory`
- `type:ClearVision.Product.Infrastructure.Operators.MeasurementStatisticsHelper`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `AmbiguityCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `AmbiguityRate` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Confidence` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `DetectedEdgeCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `EdgeModel` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `FitResidual` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `PairScores` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `PairUncertainties` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `ProfileSampleCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `RequestedSubPixelMode` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `SamplePitchPx` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `StatusCode` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `StatusMessage` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `UncertaintyPx` | `Float` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H + N*M + E^2)（N 为沿线采样点数，M 为法向投影采样点数及截尾开销，E 为候选边缘数） |
| 典型耗时 (Typical Latency) | 单 ROI 扫描约 0.3~2.5 ms（视 ROI 跨度与法向截尾投影采样规模而定） |
| 内存特征 (Memory Profile) | O(W*H + N + M)（灰度/可视化图像缓冲及一维剖面与法向投影缓冲） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 13 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：引脚宽度、焊盘间距、胶路/缝隙宽度及单边台阶位置的亚像素精密测量。
- 适合 (Suitable)：表面存在局部毛刺、灰尘或反光噪点，需依靠法向 α-截尾投影与宽度评分非相邻配对抑制伪边缘的场景。
- 不适合 (Not Suitable)：边缘曲率大且投影宽度过大导致法向积分模糊弯曲边缘的场景（宜减小 ProjectionWidth 或改用圆弧卡尺）。
- 不适合 (Not Suitable)：目标位置与旋转角度大幅变化但未由上游定位动态提供跟随 SearchRegion 的盲测场景。

## 已知限制 / Known Limitations
1. 所有距离与位置输出均位于图像像素域（px），物理毫米尺寸转换需在下游标定模块完成。
2. 当两条紧邻边缘间距小于约 2*SigmaPx 时高斯导数滤波响应会发生混叠并标记 Ambiguous，此时应适当减小 SigmaPx。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.3.0 | 2026-12-23 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
