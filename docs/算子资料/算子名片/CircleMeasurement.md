# 圆测量 / CircleMeasurement

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `CircleMeasurementOperator` |
| 枚举值 (Enum) | `OperatorType.CircleMeasurement` |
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
| Quality Evidence Refs | quality/evals/reports/operator-product-e2e-baseline-acceptance.json<br>quality/evals/reports/operator-product-e2e-after-acceptance.json<br>quality/evals/reports/operator-product-e2e-phase5-comparison.json<br>quality/evals/reports/operator-quality-phase5-evidence.json |
| Evidence Scope | `ModeAggregate` |
| Evidence Identity | `clearvision-operator-quality-phase5-evidence@1.0.0:b937c489f0c3cd36387b35663e7490b52aa32d9708e6ab3e92f3722ff2f95210/circle-formal-product-e2e` |
| Mode Evidence | Method=CaliperFitV2; RefinementLoss=Legacy(default): SyntheticBenchmarkEvidence; adopted=True; default=True; Aggregate old/current default accuracy, failure and diagnostic-summary conformance on validation/test; no per-case diagnostic fingerprint is claimed.<br>Method=CaliperFitV2; RefinementLoss=Welsch: SyntheticBenchmarkEvidence; adopted=False; default=False; Not adopted: validation RMSE/P95 regressed; independent test RMSE/P95 regressed and failure rate increased. |
| 标签 (Tags) | `AlgorithmQuality:SyntheticBenchmarkEvidence`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:Measurement`, `分类显示:测量`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于霍夫变换检测圆形并测量半径与圆心坐标，适用于孔径检测和圆形定位。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多模式圆形检测与径向卡尺鲁棒几何圆计量` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：支持三条圆测量路径：HoughCircle 执行高斯滤波与霍夫梯度圆搜索，并叠加环形径向卡尺亚像素重采样与单轮径向残差 MAD 离群剔除最小二乘精化；FitEllipse 基于双极性 Otsu 阈值轮廓拟合椭圆并剔除全画幅伪轮廓；CaliperFitV2 围绕种子圆心布置径向条带卡尺阵列，结合极性自适应、MAD/Huber 迭代离群剔除、有效卡尺与圆周角覆盖门禁及 Huber/Welsch 正交几何距离精化输出高精度圆参数与剖面证据。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 26 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `CircleMeasurementCore, CircleCaliperFitV2Kernel.Fit（V2 径向卡尺圆拟合）, GeometryRefinementKernel, IndustrialCaliperKernel, MeasurementStatisticsHelper, MeasurementEvidenceFactory, Cv2.HoughCircles/FitEllipse`
- `Cv2.HoughCircles`
- `Cv2.Split`
- `Cv2.Add`
- `Cv2.MinMaxLoc`
- `Cv2.Compare`
- `Cv2.Line`
- `Cv2.Circle`
- `Cv2.Ellipse`
- `Cv2.GetTextSize`
- `Cv2.PutText`
- `Cv2.GaussianBlur`
- `Cv2.Threshold`
- `Cv2.FindContours`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Method` | 检测方法 | `enum` | HoughCircle | HoughCircle/霍夫圆；FitEllipse/拟合椭圆；CaliperFitV2/卡尺圆拟合 V2 | Yes | 圆测量算法：HoughCircle 全局多圆搜索，FitEllipse 二值轮廓椭圆拟合，CaliperFitV2 径向卡尺高精度圆计量。 |
| `MinRadius` | 最小半径 | `int` | 10 | >= 0 | Yes | 允许检出或径向卡尺搜索的内界最小圆半径（px，0 表示不限制下界，CaliperFitV2 中定义径向扫描起点）。 |
| `MaxRadius` | 最大半径 | `int` | 200 | >= 0 | Yes | 允许检出或径向卡尺搜索的外界最大圆半径（px，须大于 MinRadius，CaliperFitV2 中定义径向扫描终点）。 |
| `Dp` | 分辨率比 | `double` | 1 | [0.5, 4] | Yes | HoughCircle 累加器分辨率与原图分辨率的反比（1.0 表示同分辨率，2.0 表示累加器宽高减半）。 |
| `MinDist` | 最小圆距 | `double` | 50 | >= 1 | Yes | HoughCircle 模式下相邻检出圆圆心之间的最小像素距离（px），过小易产生同心重复检出。 |
| `Param1` | Canny阈值 | `double` | 100 | [0, 255] | Yes | HoughCircle 内部 Canny 边缘检测的高阈值（灰度梯度 0~255），低阈值自动取其一半。 |
| `Param2` | 累加器阈值 | `double` | 30 | [0, 255] | Yes | HoughCircle 圆心累加器投票阈值，越小越易检出弱圆但误检增加，越大要求圆周边缘越完整。 |
| `SearchCenterMode` | V2 搜索中心模式 | `enum` | ImageCenter | ImageCenter/图像中心；Explicit/显式中心 | Yes | CaliperFitV2 径向扫描种子圆心来源：ImageCenter 取图像中心，Explicit 使用显式指定坐标。 |
| `SearchCenterX` | V2 搜索中心 X | `double` | 0 | - | Yes | SearchCenterMode 为 Explicit 时径向卡尺阵列的种子搜索圆心 X 像素坐标（px）。 |
| `SearchCenterY` | V2 搜索中心 Y | `double` | 0 | - | Yes | SearchCenterMode 为 Explicit 时径向卡尺阵列的种子搜索圆心 Y 像素坐标（px）。 |
| `NominalRadius` | V2 标称半径 | `double` | 100 | >= 1 | Yes | CaliperFitV2 期望标称圆半径（px，须位于 MinRadius 与 MaxRadius 之间），用于引导候选边缘优选。 |
| `CaliperCount` | V2 卡尺数量 | `int` | 96 | [3, 720] | Yes | CaliperFitV2 沿 360° 圆周均匀布置的径向卡尺数量（3~720），数量越多抗局部缺口能力越强。 |
| `AveragingThickness` | V2 平均厚度 | `double` | 5 | [1, 128] | Yes | 单把径向卡尺沿圆周切向的平均投影条带厚度（px，1~128），增大可抑制图像随机噪声。 |
| `ProfileSampleCount` | V2 轮廓采样数 | `int` | 129 | [16, 4096] | Yes | 单把径向卡尺在 [MinRadius, MaxRadius] 区间内的一维灰度剖面采样点数（16~4096）。 |
| `GaussianSigma` | V2 高斯 Sigma | `double` | 1.2 | [0, 12] | Yes | CaliperFitV2 径向一维剖面高斯导数平滑核标准差 σ（px，设为 0 时使用内核默认最小平滑）。 |
| `EdgePolarity` | V2 边缘极性 | `enum` | Auto | Auto/自动；DarkToLight/暗到亮；LightToDark/亮到暗 | Yes | 沿径向由圆心向外扫描的目标边缘灰度极性；Auto 会自动评估两种极性并择优拟合。 |
| `EdgeThreshold` | V2 边缘阈值 | `double` | 0 | [0, 255] | Yes | CaliperFitV2 径向边缘梯度阈值（0~255）；设为 0 表示按每条剖面噪声水平自适应估计阈值。 |
| `MinEdgeStrength` | V2 最小边缘强度 | `double` | 4 | [0, 255] | Yes | 有效卡尺边缘必须达到的最小梯度对比度强度下限（0~255），用于过滤低对比度伪响应。 |
| `MinValidCalipers` | V2 最小有效卡尺 | `int` | 24 | [3, 720] | Yes | CaliperFitV2 判定拟合有效所需的最少内点卡尺数量（至少为 3），低于此值返回 InsufficientEdges。 |
| `MinCoverageRatio` | V2 最小覆盖率 | `double` | 0.35 | [0, 1] | Yes | 有效卡尺数占总卡尺数 CaliperCount 的最小比例门禁（0~1），不足时因覆盖率过低拒绝拟合。 |
| `MinAngularCoverageDegrees` | V2 最小角覆盖 | `double` | 180 | [0, 360] | Yes | 有效内点沿圆周张开的最小角度覆盖跨度（°，0°~360°），防止仅凭短弧外推导致圆心漂移。 |
| `OutlierMode` | V2 离群模式 | `enum` | Mad | None/关闭；Mad/MAD 中位数绝对偏差；Huber/Huber 鲁棒权重 | Yes | CaliperFitV2 径向残差离群点剔除策略：None 不剔除，Mad 按中位数绝对偏差裁剪，Huber 按鲁棒权重抑制。 |
| `RefinementLoss` | V2 正交精化损失 | `enum` | Legacy | Legacy/传统代数精化；Huber/Huber 正交几何损失；Welsch/Welsch 强抗差正交损失 | Yes | CaliperFitV2 最终几何圆精化损失函数：Legacy 传统路径，Huber 或 Welsch 执行正交几何距离 IRLS 精化。 |
| `OutlierThreshold` | V2 离群阈值 | `double` | 3.5 | [0.1, 20] | Yes | 离群点判定的鲁棒标准差倍数阈值（σ 倍数，默认 3.5，仅在 OutlierMode 非 None 时生效）。 |
| `MaxOutlierIterations` | V2 最大离群迭代 | `int` | 3 | [0, 20] | Yes | 鲁棒离群剔除与正交几何 IRLS 精化的最大迭代轮数（0~20，设为 0 时跳过迭代剔除）。 |
| `MaxResidualRmse` | V2 最大残差 RMSE | `double` | 2 | [0.01, 128] | Yes | 允许通过质量门禁的最大径向拟合残差均方根误差上限（px），超限时返回 ResidualTooHigh 失败。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待检测与测量圆形特征的输入图像（支持单通道灰度图及 BGR/BGRA 彩色图像）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 叠加绘制了拟合圆周、圆心及 V2 卡尺内点/离群点诊断标记的可视化图像。 |
| `Radius` | 半径 | `Float` | 最优候选圆的像素半径（px）；多圆检出时按残差 RMSE 升序与圆度降序取首位。 |
| `Center` | 圆心 | `Point` | 最优候选圆的圆心亚像素图像坐标（Position，单位 px）。 |
| `Circle` | 圆数据 | `CircleData` | 最优候选圆的结构化圆几何对象（CircleData，含圆心 X/Y 与半径 px）。 |
| `CircleCount` | 圆数量 | `Integer` | 满足半径范围与质量门禁的有效检出圆数量。 |
| `Circularity` | 圆度 | `Float` | 最优候选圆的圆度指标（范围 0~1，越接近 1 表示轮廓越接近理想正圆）。 |
| `CircleDataList` | 圆数据列表 | `Any` | 按拟合质量排序的全部有效候选圆列表（List<CircleData>，单位 px）。 |
| `CaliperFitV2Result` | 卡尺圆拟合 V2 结果 | `Any` | CaliperFitV2 模式的结构化拟合结果对象（CircleCaliperFitV2Result，含圆心、半径、RMSE、覆盖率、有效卡尺数及失败码）。 |
| `EdgePoints` | V2 边缘点 | `PointList` | CaliperFitV2 各有效径向卡尺检出的全部候选亚像素边缘点坐标列表（List<Position>，px）。 |
| `InlierPoints` | V2 内点 | `PointList` | CaliperFitV2 经鲁棒离群剔除后参与最终圆拟合的内点坐标列表（List<Position>，px）。 |
| `OutlierPoints` | V2 离群点 | `PointList` | CaliperFitV2 被鲁棒离群门禁剔除的异常边缘点坐标列表（List<Position>，px）。 |
| `CaliperDiagnostics` | V2 诊断 | `Any` | CaliperFitV2 诊断条目集合（IReadOnlyList<CircleCaliperFitV2Diagnostic>，含诊断码 Code、说明 Message 与数值 Value）。 |
| `CaliperProfileEvidence` | V2 剖面证据 | `Any` | CaliperFitV2 抽样径向卡尺的一维灰度剖面证据集合（IReadOnlyList<CircleCaliperFitV2ProfileEvidence>，含扫描起止坐标、阈值、选中边缘位置及采样值）。 |
| `MeasurementEvidence` | 测量证据 | `Any` | 标准化测量证据对象（MeasurementEvidence，记录半径测量值 px、不确定度 UncertaintyPx、精化协方差与质量标记）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `AveragingThickness` | metadata; - | visible: -; hidden: ALL(Method != CaliperFitV2) | enabled: -; disabled: ALL(Method != CaliperFitV2) | ALL(Method != CaliperFitV2) | - | - | `CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE` |
| `CaliperCount` | metadata; - | visible: -; hidden: ALL(Method != CaliperFitV2) | enabled: -; disabled: ALL(Method != CaliperFitV2) | ALL(Method != CaliperFitV2) | - | - | `CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE` |
| `Dp` | metadata; - | visible: -; hidden: ALL(Method != HoughCircle) | enabled: -; disabled: ALL(Method != HoughCircle) | ALL(Method != HoughCircle) | - | - | `CIRCLE_HOUGH_PARAMS_ONLY_IN_HOUGH_MODE` |
| `EdgePolarity` | metadata; - | visible: -; hidden: ALL(Method != CaliperFitV2) | enabled: -; disabled: ALL(Method != CaliperFitV2) | ALL(Method != CaliperFitV2) | - | - | `CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE` |
| `EdgeThreshold` | metadata; - | visible: -; hidden: ALL(Method != CaliperFitV2) | enabled: -; disabled: ALL(Method != CaliperFitV2) | ALL(Method != CaliperFitV2) | - | - | `CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE` |
| `GaussianSigma` | metadata; - | visible: -; hidden: ALL(Method != CaliperFitV2) | enabled: -; disabled: ALL(Method != CaliperFitV2) | ALL(Method != CaliperFitV2) | - | - | `CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE` |
| `MaxOutlierIterations` | metadata; - | visible: ALL(Method == CaliperFitV2); ANY(OutlierMode != None \|\| RefinementLoss != Legacy); hidden: - | enabled: ALL(Method == CaliperFitV2); ANY(OutlierMode != None \|\| RefinementLoss != Legacy); disabled: - | ALL(Method != CaliperFitV2) | - | - | `CIRCLE_OUTLIER_ITERATIONS_ONLY_WHEN_ITERATIVE_V2_ENABLED` |
| `MaxResidualRmse` | metadata; - | visible: -; hidden: ALL(Method != CaliperFitV2) | enabled: -; disabled: ALL(Method != CaliperFitV2) | ALL(Method != CaliperFitV2) | - | - | `CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE` |
| `MinAngularCoverageDegrees` | metadata; - | visible: -; hidden: ALL(Method != CaliperFitV2) | enabled: -; disabled: ALL(Method != CaliperFitV2) | ALL(Method != CaliperFitV2) | - | - | `CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE` |
| `MinCoverageRatio` | metadata; - | visible: -; hidden: ALL(Method != CaliperFitV2) | enabled: -; disabled: ALL(Method != CaliperFitV2) | ALL(Method != CaliperFitV2) | - | - | `CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE` |
| `MinDist` | metadata; - | visible: -; hidden: ALL(Method != HoughCircle) | enabled: -; disabled: ALL(Method != HoughCircle) | ALL(Method != HoughCircle) | - | - | `CIRCLE_HOUGH_PARAMS_ONLY_IN_HOUGH_MODE` |
| `MinEdgeStrength` | metadata; - | visible: -; hidden: ALL(Method != CaliperFitV2) | enabled: -; disabled: ALL(Method != CaliperFitV2) | ALL(Method != CaliperFitV2) | - | - | `CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE` |
| `MinValidCalipers` | metadata; - | visible: -; hidden: ALL(Method != CaliperFitV2) | enabled: -; disabled: ALL(Method != CaliperFitV2) | ALL(Method != CaliperFitV2) | - | - | `CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE` |
| `NominalRadius` | metadata; - | visible: -; hidden: ALL(Method != CaliperFitV2) | enabled: -; disabled: ALL(Method != CaliperFitV2) | ALL(Method != CaliperFitV2) | - | - | `CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE` |
| `OutlierMode` | metadata; - | visible: -; hidden: ALL(Method != CaliperFitV2) | enabled: -; disabled: ALL(Method != CaliperFitV2) | ALL(Method != CaliperFitV2) | - | - | `CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE` |
| `OutlierThreshold` | metadata; - | visible: -; hidden: ANY(Method != CaliperFitV2 \|\| OutlierMode == None) | enabled: -; disabled: ANY(Method != CaliperFitV2 \|\| OutlierMode == None) | ANY(Method != CaliperFitV2 \|\| OutlierMode == None) | - | - | `CIRCLE_OUTLIER_THRESHOLD_ONLY_WHEN_OUTLIER_ENABLED` |
| `Param1` | metadata; - | visible: -; hidden: ALL(Method != HoughCircle) | enabled: -; disabled: ALL(Method != HoughCircle) | ALL(Method != HoughCircle) | - | - | `CIRCLE_HOUGH_PARAMS_ONLY_IN_HOUGH_MODE` |
| `Param2` | metadata; - | visible: -; hidden: ALL(Method != HoughCircle) | enabled: -; disabled: ALL(Method != HoughCircle) | ALL(Method != HoughCircle) | - | - | `CIRCLE_HOUGH_PARAMS_ONLY_IN_HOUGH_MODE` |
| `ProfileSampleCount` | metadata; - | visible: -; hidden: ALL(Method != CaliperFitV2) | enabled: -; disabled: ALL(Method != CaliperFitV2) | ALL(Method != CaliperFitV2) | - | - | `CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE` |
| `RefinementLoss` | metadata; - | visible: -; hidden: ALL(Method != CaliperFitV2) | enabled: -; disabled: ALL(Method != CaliperFitV2) | ALL(Method != CaliperFitV2) | - | - | `CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE` |
| `SearchCenterMode` | metadata; - | visible: -; hidden: ALL(Method != CaliperFitV2) | enabled: -; disabled: ALL(Method != CaliperFitV2) | ALL(Method != CaliperFitV2) | - | - | `CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE` |
| `SearchCenterX` | metadata; - | visible: -; hidden: ANY(Method != CaliperFitV2 \|\| SearchCenterMode != Explicit) | enabled: -; disabled: ANY(Method != CaliperFitV2 \|\| SearchCenterMode != Explicit) | ANY(Method != CaliperFitV2 \|\| SearchCenterMode != Explicit) | - | - | `CIRCLE_SEARCH_CENTER_COORDS_ONLY_IN_EXPLICIT_V2_MODE` |
| `SearchCenterY` | metadata; - | visible: -; hidden: ANY(Method != CaliperFitV2 \|\| SearchCenterMode != Explicit) | enabled: -; disabled: ANY(Method != CaliperFitV2 \|\| SearchCenterMode != Explicit) | ANY(Method != CaliperFitV2 \|\| SearchCenterMode != Explicit) | - | - | `CIRCLE_SEARCH_CENTER_COORDS_ONLY_IN_EXPLICIT_V2_MODE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U | 1, 3, 4 | Exact support for CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown). | CV_8UC1 used directly; 3/4-channel inputs converted via BT.601 luminance weighting (channel split for CV_16S/CV_64F) and non-8U inputs scaled via overflow-safe linear range scaling. | Output Image is CV_8UC3 with safe local SubMat overlay supporting wide canvases up to 32768 px. | Non-finite values in CV_32F/CV_64F inputs are rejected fail-closed. | OverflowSafeLinearRangeScaling_RejectNonFiniteFor32FAnd64F | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | CV_8S and CV_32S depths are not supported for CircleMeasurement input images. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are supported for HoughCircle, FitEllipse, and CaliperFitV2 circle measurement; multi-channel CV_16S/CV_64F use BT.601 channel split conversion and non-8U inputs are linearly scaled to CV_8UC1 working luminance without overflow. | `Allowed` | `VerifiedSupport` | Non-CV_8UC1 inputs are converted to single-channel CV_8UC1 working luminance via BT.601 channel weighting and overflow-safe linear range scaling. | Output Image is a CV_8UC3 visualization canvas with fitted circles, centers, and V2 caliper diagnostics overlaid using safe local SubMat drawing. | Floating-point CV_32F and CV_64F inputs reject NaN and Infinity fail-closed with IMAGE_NONFINITE_INPUT. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are supported for HoughCircle, FitEllipse, and CaliperFitV2 circle measurement; multi-channel CV_16S/CV_64F use BT.601 channel split conversion and non-8U inputs are linearly scaled to CV_8UC1 working luminance without overflow. | `Allowed` | `VerifiedConversion` | Non-CV_8UC1 inputs are converted to single-channel CV_8UC1 working luminance via BT.601 channel weighting and overflow-safe linear range scaling. | Output Image is a CV_8UC3 visualization canvas with fitted circles, centers, and V2 caliper diagnostics overlaid using safe local SubMat drawing. | Floating-point CV_32F and CV_64F inputs reject NaN and Infinity fail-closed with IMAGE_NONFINITE_INPUT. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are supported for HoughCircle, FitEllipse, and CaliperFitV2 circle measurement; multi-channel CV_16S/CV_64F use BT.601 channel split conversion and non-8U inputs are linearly scaled to CV_8UC1 working luminance without overflow. | `Allowed` | `VerifiedConversion` | Non-CV_8UC1 inputs are converted to single-channel CV_8UC1 working luminance via BT.601 channel weighting and overflow-safe linear range scaling. | Output Image is a CV_8UC3 visualization canvas with fitted circles, centers, and V2 caliper diagnostics overlaid using safe local SubMat drawing. | Floating-point CV_32F and CV_64F inputs reject NaN and Infinity fail-closed with IMAGE_NONFINITE_INPUT. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Two-channel images are outside the supported CircleMeasurement input contract (supported channels: 1, 3, 4). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`0574ABF95C0E413AC1388FA45421FF87D47B485A82F485CDC728BDD2BF1EB2C4`
- `type:ClearVision.Product.Infrastructure.Operators.CaliperMeasurementEngine`
- `type:ClearVision.Product.Infrastructure.Operators.CircleCaliperFitV2Kernel`
- `type:ClearVision.Product.Infrastructure.Operators.CircleMeasurementCore`
- `type:ClearVision.Product.Infrastructure.Operators.CircleMeasurementImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.GeometricFittingCircleSolver`
- `type:ClearVision.Product.Infrastructure.Operators.GeometricFittingEngine`
- `type:ClearVision.Product.Infrastructure.Operators.GeometricFittingMath`
- `type:ClearVision.Product.Infrastructure.Operators.GeometryRefinementKernel`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.IndustrialCaliperKernel`
- `type:ClearVision.Product.Infrastructure.Operators.MeasurementEvidenceFactory`
- `type:ClearVision.Product.Infrastructure.Operators.MeasurementStatisticsHelper`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Confidence` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `StatusCode` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `StatusMessage` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `UncertaintyPx` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | CaliperFitV2 为 O(C*S*T + I*C)（C 为卡尺数，S 为剖面采样数，T 为平均厚度，I 为精化迭代轮数）；HoughCircle/FitEllipse 为 O(W*H) |
| 典型耗时 (Typical Latency) | CaliperFitV2（96 卡尺 × 129 采样）约 1.5~5 ms；HoughCircle 视分辨率与半径范围约 5~25 ms |
| 内存特征 (Memory Profile) | O(W*H + C*S)（灰度/结果可视化图像缓冲及径向卡尺剖面证据缓冲） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 10 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：精密机加工孔径、圆形法兰、定位销与环形台阶的亚像素圆心坐标及半径计量（推荐 CaliperFitV2 模式）。
- 适合 (Suitable)：视野内位置未知的单个或多个圆形目标全局初定位与半径筛查（推荐 HoughCircle 模式）。
- 不适合 (Not Suitable)：有效圆弧角跨度极小（如小于 60°）且伴随强噪声干扰的无约束圆半径测量（圆心与半径强耦合易发散）。
- 不适合 (Not Suitable)：相机大倾角透视成像呈显著椭圆且需高精度三维真实圆参数的场景（CaliperFitV2 拟合二维正圆模型）。

## 已知限制 / Known Limitations
1. CaliperFitV2 要求种子搜索圆心位于目标圆内部且真实圆边缘落在 [MinRadius, MaxRadius] 环形搜索带内，偏心较大时需由上游定位引导。
2. FitEllipse 模式依赖全局双极性 Otsu 二值化，在强非均匀光照或目标与背景粘连时轮廓易失真。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.3.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
