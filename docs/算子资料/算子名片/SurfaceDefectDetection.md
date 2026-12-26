# 表面缺陷检测 / SurfaceDefectDetection

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `SurfaceDefectDetectionOperator` |
| 枚举值 (Enum) | `OperatorType.SurfaceDefectDetection` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `DefectDetection` |
| 分类 (Category) | 缺陷检测 |
| 分类顺序 (CategoryOrder) | 6 |
| 版本 (Version) | `2.0.1` |
| 生命周期 (Lifecycle) | 实验 `Experimental` |
| 生命周期说明 (Lifecycle Note) | 基于梯度、参考差分和局部对比度的传统缺陷候选，需要现场样本调参与误检验证。 |
| 默认隐藏 (Default Hidden) | No |
| AI 默认推荐 (Default AI Recommendation) | Yes |
| AI 必须披露状态 (Requires Disclosure) | Yes |
| Execution | `Implemented` |
| AlgorithmQuality | `Unknown` |
| ProductionReadiness | `Experimental` |
| FieldValidation | `NotValidated` |
| Quality Evidence Refs |  |
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Experimental`, `experimental`, `industrial-remediation`, `surface-defect`, `分类:DefectDetection`, `分类显示:缺陷检测`, `生命周期:Experimental`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于使用梯度、配准后的参考差分或局部对比度检测表面缺陷。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多模式传统表面缺陷响应增强与连通域精筛` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：支持三种缺陷响应构建路径：GradientMagnitude（背景归一化后计算 Sobel 梯度幅值并按原始截断/极值/分位数映射为 8 位响应）、ReferenceDiff（对无缺陷参考图做相位相关亚像素平移配准与差值改善校验后求归一化绝对差）及 LocalContrast（可选 CLAHE 增强后与大核高斯背景求绝对差）；随后经手动、Otsu 或参考均值/MAD 稳健统计阈值分割与形态学清理，并按面积、区域响应门限、细长比、紧凑纹理圆度/填充率及局部环形响应显著度筛除背景纹理伪影。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Reference`。
- 参数解析覆盖 24 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `OpenCvSharp (Sobel 梯度幅值 / PhaseCorrelate 平移配准差分 / CLAHE + 高斯背景差分) + Otsu/稳健统计阈值 + 形态学与形状响应多级过滤`
- `OperatorBase.Get*Param(...)`
- `Cv2.CountNonZero`
- `Cv2.GetStructuringElement`
- `Cv2.FindContours`
- `Cv2.MeanStdDev`
- `Cv2.ContourArea`
- `Cv2.DrawContours`
- `Cv2.BoundingRect`
- `Cv2.Rectangle`
- `Cv2.PutText`
- `Cv2.Sobel`
- `Cv2.Magnitude`
- `Cv2.Absdiff`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Method` | 方法 | `enum` | GradientMagnitude | GradientMagnitude/梯度幅值；ReferenceDiff/参考图差分；LocalContrast/局部对比度 | Yes | 表面缺陷响应构建方法：梯度幅值适合边缘陡峭划痕，参考图差分适合固定图案，局部对比度适合斑块脏污。 |
| `Threshold` | 阈值 | `double` | 35 | [0, 255] | Yes | 缺陷响应二值化灰度阈值（0~255）；Manual 模式下直接作为分割阈值，ReferenceStats 下作为最低保底阈值。 |
| `MinArea` | 最小面积 | `int` | 20 | [0, 10000000] | Yes | 判定为有效表面缺陷连通域的最小轮廓像素面积下限（单位：px²，须不大于 MaxArea）。 |
| `MaxArea` | 最大面积 | `int` | 1000000 | [0, 10000000] | Yes | 判定为有效表面缺陷连通域的最大轮廓像素面积上限（单位：px²，须大于 0 且不小于 MinArea）。 |
| `MorphCleanSize` | 形态清理尺寸 | `int` | 3 | [1, 301] | Yes | 二值掩膜形态学去噪与桥接的矩形结构元素核尺寸（1~301 px，偶数会自动向上取奇数）。 |
| `MorphMode` | Morph Mode | `enum` | OpenClose | None/不启用；OpenClose/先开后闭；CloseOpen/先闭后开；CloseOnly/仅闭运算 | Yes | 阈值分割后二值掩膜的形态学清理顺序：先开后闭适合去散点噪点，先闭后开或仅闭运算适合连接断续细划痕。 |
| `AlignmentMode` | 配准模式 | `enum` | PhaseCorrelation | None/不配准；PhaseCorrelation/相位相关平移配准 | Yes | 仅 ReferenceDiff 模式生效：差分前对参考图执行的平移对齐方式，PhaseCorrelation 支持亚像素平移配准与恶化拦截。 |
| `NormalizationMode` | 归一化模式 | `enum` | LocalMean | None/不归一化；LocalMean/局部高斯背景差分；ClaheLocalMean/CLAHE增强+局部背景差分 | Yes | 光照背景归一化模式：通过减去高斯模糊背景抑制缓变光照不均，ClaheLocalMean 先做局部自适应对比度增强。 |
| `ThresholdMode` | 阈值模式 | `enum` | Auto | Auto/自动推导；Manual/手动固定阈值；Otsu/Otsu大津法；ReferenceStats/响应统计自适应 | Yes | 响应图分割阈值策略：Auto 在参考差分下用响应统计自适应、其余方法下用 Otsu，也可显式指定手动或统计阈值。 |
| `BackgroundKernelSize` | 背景核大小 | `int` | 31 | [3, 301] | Yes | 估计局部平滑背景的高斯模糊核尺寸（3~301 px，应明显大于目标缺陷宽度，偶数自动取奇数）。 |
| `ClaheClipLimit` | CLAHE Clip Limit | `double` | 2 | [0.1, 40] | Yes | 仅 ClaheLocalMean 模式生效：CLAHE 局部直方图均衡对比度限制阈值（0.1~40.0），过大易放大背景底噪。 |
| `ClaheTileGridSize` | CLAHE Tile Grid Size | `int` | 8 | [2, 64] | Yes | 仅 ClaheLocalMean 模式生效：CLAHE 图像分块网格边长数量（2~64，构建 N×N 局部均衡网格）。 |
| `ReferenceStatsSigma` | 参考统计 Sigma | `double` | 2.5 | [0.1, 10] | Yes | ReferenceStats 阈值模式下叠加在响应均值（或稳健中位数）之上的标准差倍数系数（0.1~10.0）。 |
| `RobustReferenceStats` | Robust Reference Stats | `bool` | false | - | Yes | ReferenceStats 阈值模式下是否改用直方图中位数与 MAD 稳健标准差估计，防止大面积缺陷拉高自适应阈值。 |
| `ResponseNormalizeMode` | Response Normalize Mode | `enum` | RawClamp | RawClamp/原始截断(0-255)；MinMax/全局极值拉伸；PercentileClip/1%-99%分位数拉伸 | Yes | 仅 GradientMagnitude 模式生效：将 32 位浮点 Sobel 梯度幅值转换为 8 位响应灰度图的归一化方式。 |
| `ComponentFilterMode` | Component Filter Mode | `enum` | AreaOnly | AreaOnly/仅面积过滤；ResponseStats/面积+响应强度统计；ShapeAndResponseStats/面积+形状与局部显著度 | Yes | 候选连通域精筛级别：支持仅按面积过滤、叠加区域均值/峰值响应门限，或进一步启用细长比与紧凑纹理噪点剔除。 |
| `SmallNoiseAreaMax` | Small Noise Area Max | `int` | 0 | [0, 10000000] | Yes | 仅 ShapeAndResponseStats 模式生效：需校验最小细长比的小面积连通域上限（px²，0 表示禁用细小非细长噪点剔除）。 |
| `MinElongationForSmallComponent` | Min Elongation For Small Component | `double` | 0 | [0, 50] | Yes | 仅 ShapeAndResponseStats 模式生效：面积不大于 SmallNoiseAreaMax 的小连通域保留所需的最小长宽细长比（0~50）。 |
| `CompactNoiseAreaMax` | Compact Noise Area Max | `int` | 0 | [0, 10000000] | Yes | 仅 ShapeAndResponseStats 模式生效：参与紧凑圆形纹理噪点剔除与局部环形显著度检验的最大面积上限（px²，0 为禁用）。 |
| `CompactNoiseCircularityMin` | Compact Noise Circularity Min | `double` | 0 | [0, 1] | Yes | 仅 ShapeAndResponseStats 模式生效：判定小连通域为紧凑纹理伪影的最小圆度阈值（0.0~1.0，与填充率同时达标时剔除）。 |
| `CompactNoiseFillRatioMin` | Compact Noise Fill Ratio Min | `double` | 0 | [0, 1] | Yes | 仅 ShapeAndResponseStats 模式生效：判定小连通域为紧凑纹理伪影的最小外接旋转矩形填充率阈值（0.0~1.0）。 |
| `MinLocalResponseProminence` | Min Local Response Prominence | `double` | 0 | [0, 255] | Yes | 仅 ShapeAndResponseStats 模式生效：面积不超 CompactNoiseAreaMax 的候选峰值相对周围膨胀环均值的最小显著度差值（0~255）。 |
| `EnableCandidateProfile` | Enable Candidate Profile | `bool` | false | - | Yes | 是否启用预设候选参数配置方案（开启并选定 taxonomy_v2 时自动覆盖为局部对比度与形状响应精筛组合）。 |
| `CandidateProfile` | Candidate Profile | `enum` | default | default/默认配置；taxonomy_v2/表面缺陷分类配置v2 | Yes | 预设表面缺陷候选参数方案：taxonomy_v2 针对微弱纹理表面启用 CLAHE 局部对比度与多维形状显著度去噪。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 待检图像 | `Image` | Yes | 待检测表面缺陷的输入图像，支持灰度图、彩色图及高比特位深图像。 |
| `Reference` | 参考图像 | `Image` | No | 无缺陷标准参考图像；在 Method 为 ReferenceDiff 时必填，尺寸不一致时内部自动缩放对齐。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 在彩色化原图上以红色矩形框标注检出缺陷区域并叠加缺陷数、面积、生效阈值与配准分的可视化图像。 |
| `DefectMask` | 缺陷掩膜 | `Image` | 检出有效缺陷连通域填充为白色（255）、背景为黑色（0）的 8 位单通道二值掩膜图像。 |
| `ResponseImage` | 响应图像 | `Image` | 阈值分割前生成的 8 位单通道缺陷显著性响应灰度图像，便于观察缺陷信噪比与调参。 |
| `DefectCount` | 缺陷数量 | `Integer` | 通过面积区间及响应/形状多级筛选后保留的有效表面缺陷连通域数量。 |
| `DefectArea` | 缺陷总面积 | `Float` | 所有保留有效缺陷轮廓的累计像素总面积（单位：px²）。 |
| `AlignmentScore` | 配准得分 | `Float` | ReferenceDiff 模式下相位相关平移配准响应得分（未启用配准时为 1.0，非差分模式为 0）。 |
| `RejectedReason` | 剔除原因 | `String` | 配准或校验拒绝原因说明字符串（正常通过时为空字符串；差分模式拒绝时会直接触发算子失败）。 |
| `Diagnostics` | 诊断信息 | `Any` | 包含实际生效阈值、配准偏移量、形态学前后像素面积及各级连通域剔除计数的完整诊断字典。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `AlignmentMode` | metadata; - | visible: -; hidden: ALL(Method != ReferenceDiff) | enabled: -; disabled: ALL(Method != ReferenceDiff) | ALL(Method != ReferenceDiff) | - | - | `SURFACE_DEFECT_ALIGNMENT_ONLY_IN_REFERENCE_DIFF` |
| `BackgroundKernelSize` | metadata; - | visible: -; hidden: ALL(NormalizationMode == None && Method != LocalContrast) | enabled: -; disabled: ALL(NormalizationMode == None && Method != LocalContrast) | ALL(NormalizationMode == None && Method != LocalContrast) | - | - | `SURFACE_DEFECT_BG_KERNEL_ONLY_WITH_LOCAL_NORMALIZATION` |
| `CandidateProfile` | metadata; - | visible: -; hidden: ALL(EnableCandidateProfile == false) | enabled: -; disabled: ALL(EnableCandidateProfile == false) | ALL(EnableCandidateProfile == false) | - | - | `SURFACE_DEFECT_CANDIDATE_PROFILE_ONLY_WHEN_ENABLED` |
| `ClaheClipLimit` | metadata; - | visible: -; hidden: ALL(NormalizationMode != ClaheLocalMean) | enabled: -; disabled: ALL(NormalizationMode != ClaheLocalMean) | ALL(NormalizationMode != ClaheLocalMean) | - | - | `SURFACE_DEFECT_CLAHE_ONLY_IN_CLAHE_NORMALIZATION` |
| `ClaheTileGridSize` | metadata; - | visible: -; hidden: ALL(NormalizationMode != ClaheLocalMean) | enabled: -; disabled: ALL(NormalizationMode != ClaheLocalMean) | ALL(NormalizationMode != ClaheLocalMean) | - | - | `SURFACE_DEFECT_CLAHE_ONLY_IN_CLAHE_NORMALIZATION` |
| `CompactNoiseAreaMax` | metadata; - | visible: -; hidden: ALL(ComponentFilterMode != ShapeAndResponseStats) | enabled: -; disabled: ALL(ComponentFilterMode != ShapeAndResponseStats) | ALL(ComponentFilterMode != ShapeAndResponseStats) | - | - | `SURFACE_DEFECT_SHAPE_FILTER_ONLY_IN_SHAPE_AND_RESPONSE_STATS` |
| `CompactNoiseCircularityMin` | metadata; - | visible: -; hidden: ALL(ComponentFilterMode != ShapeAndResponseStats) | enabled: -; disabled: ALL(ComponentFilterMode != ShapeAndResponseStats) | ALL(ComponentFilterMode != ShapeAndResponseStats) | - | - | `SURFACE_DEFECT_SHAPE_FILTER_ONLY_IN_SHAPE_AND_RESPONSE_STATS` |
| `CompactNoiseFillRatioMin` | metadata; - | visible: -; hidden: ALL(ComponentFilterMode != ShapeAndResponseStats) | enabled: -; disabled: ALL(ComponentFilterMode != ShapeAndResponseStats) | ALL(ComponentFilterMode != ShapeAndResponseStats) | - | - | `SURFACE_DEFECT_SHAPE_FILTER_ONLY_IN_SHAPE_AND_RESPONSE_STATS` |
| `MinElongationForSmallComponent` | metadata; - | visible: -; hidden: ALL(ComponentFilterMode != ShapeAndResponseStats) | enabled: -; disabled: ALL(ComponentFilterMode != ShapeAndResponseStats) | ALL(ComponentFilterMode != ShapeAndResponseStats) | - | - | `SURFACE_DEFECT_SHAPE_FILTER_ONLY_IN_SHAPE_AND_RESPONSE_STATS` |
| `MinLocalResponseProminence` | metadata; - | visible: -; hidden: ALL(ComponentFilterMode != ShapeAndResponseStats) | enabled: -; disabled: ALL(ComponentFilterMode != ShapeAndResponseStats) | ALL(ComponentFilterMode != ShapeAndResponseStats) | - | - | `SURFACE_DEFECT_SHAPE_FILTER_ONLY_IN_SHAPE_AND_RESPONSE_STATS` |
| `MorphCleanSize` | metadata; - | visible: -; hidden: ALL(MorphMode == None) | enabled: -; disabled: ALL(MorphMode == None) | ALL(MorphMode == None) | - | - | `SURFACE_DEFECT_MORPH_CLEAN_SIZE_ONLY_WITH_MORPH` |
| `ReferenceStatsSigma` | metadata; - | visible: -; hidden: ALL(ThresholdMode != ReferenceStats); ANY(ThresholdMode != Auto \|\| Method != ReferenceDiff) | enabled: -; disabled: ALL(ThresholdMode != ReferenceStats); ANY(ThresholdMode != Auto \|\| Method != ReferenceDiff) | ALL(ThresholdMode != ReferenceStats); ANY(ThresholdMode != Auto \|\| Method != ReferenceDiff) | - | - | `SURFACE_DEFECT_REFERENCE_STATS_ONLY_IN_REFERENCE_STATS_MODE` |
| `ResponseNormalizeMode` | metadata; - | visible: -; hidden: ALL(Method != GradientMagnitude) | enabled: -; disabled: ALL(Method != GradientMagnitude) | ALL(Method != GradientMagnitude) | - | - | `SURFACE_DEFECT_RESPONSE_NORMALIZE_ONLY_IN_GRADIENT_MAGNITUDE` |
| `RobustReferenceStats` | metadata; - | visible: -; hidden: ALL(ThresholdMode != ReferenceStats); ANY(ThresholdMode != Auto \|\| Method != ReferenceDiff) | enabled: -; disabled: ALL(ThresholdMode != ReferenceStats); ANY(ThresholdMode != Auto \|\| Method != ReferenceDiff) | ALL(ThresholdMode != ReferenceStats); ANY(ThresholdMode != Auto \|\| Method != ReferenceDiff) | - | - | `SURFACE_DEFECT_REFERENCE_STATS_ONLY_IN_REFERENCE_STATS_MODE` |
| `SmallNoiseAreaMax` | metadata; - | visible: -; hidden: ALL(ComponentFilterMode != ShapeAndResponseStats) | enabled: -; disabled: ALL(ComponentFilterMode != ShapeAndResponseStats) | ALL(ComponentFilterMode != ShapeAndResponseStats) | - | - | `SURFACE_DEFECT_SHAPE_FILTER_ONLY_IN_SHAPE_AND_RESPONSE_STATS` |
| `Threshold` | metadata; - | visible: -; hidden: ALL(EnableCandidateProfile == false && ThresholdMode != Manual && ThresholdMode != ReferenceStats); ANY(ThresholdMode == Otsu \|\| Method != ReferenceDiff) | enabled: -; disabled: ALL(EnableCandidateProfile == false && ThresholdMode != Manual && ThresholdMode != ReferenceStats); ANY(ThresholdMode == Otsu \|\| Method != ReferenceDiff) | ALL(EnableCandidateProfile == false && ThresholdMode != Manual && ThresholdMode != ReferenceStats); ANY(ThresholdMode == Otsu \|\| Method != ReferenceDiff) | - | - | `SURFACE_DEFECT_THRESHOLD_IGNORED_IN_OTSU` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:3, Rejected:1, Unknown:0 | Verified production support is present. | CV_8U | CV_8U | 1, 3, 4 | 8U C1/C3/C4 execution for the verified defect modes. | C3/C4 -> Gray for analysis; no depth scaling. | Image output is CV_8UC3; masks and responses remain 8-bit. | Legacy 0..255 intensity domain. | NotApplicableFor8U | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `Reference` | Allowed:3, Rejected:1, Unknown:0 | Verified production support is present. | CV_8U | CV_8U | 1, 3, 4 | Optional 8U reference image for ReferenceDiff. | C3/C4 -> Gray for analysis; no depth scaling. | Image output is CV_8UC3; masks and responses remain 8-bit. | Legacy 0..255 intensity domain. | NotApplicableFor8U | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1 | GradientMagnitude/LocalContrast/ReferenceDiff legacy 8U paths. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for analysis; no depth scaling. | CV_8U outputs. | Legacy 8-bit intensity domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4 | GradientMagnitude/LocalContrast/ReferenceDiff legacy 8U paths. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for analysis; no depth scaling. | CV_8U outputs. | Legacy 8-bit intensity domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2 | Unsupported image channel count. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Reference` | Default | CV_8UC1 | Reference is consumed only by ReferenceDiff. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for analysis; no depth scaling. | CV_8U outputs. | Legacy 8-bit intensity domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Reference` | Default | CV_8UC3, CV_8UC4 | Reference is consumed only by ReferenceDiff. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for analysis; no depth scaling. | CV_8U outputs. | Legacy 8-bit intensity domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Reference` | Default | CV_8UC2 | Unsupported image channel count. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`71BCCD25EF5048881D63AF7B0B782BF46CE46A1FE987904802FC51FFCF74FD3E`
- `type:ClearVision.Product.Infrastructure.Memory.MatPool`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`
- `type:ClearVision.Product.Infrastructure.Operators.SurfaceDefectDetectionCore`
- `type:ClearVision.Product.Infrastructure.Operators.SurfaceDefectDetectionImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | GradientMagnitude/LocalContrast 约为 O(W*H*K)（高斯背景滤波与连通域统计）；ReferenceDiff 另加相位相关 FFT 开销 O(W*H log(W*H)) |
| 典型耗时 (Typical Latency) | 通常 3~25 ms（取决于图像分辨率、BackgroundKernelSize 核尺寸及候选连通域数量） |
| 内存特征 (Memory Profile) | O(W*H)，用于归一化灰度图、8 位响应图、二值掩膜及配准中间缓冲 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 5 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：金属、玻璃、薄膜、注塑件等均匀或缓变背景表面的划痕、脏污、凹坑、异物检测。
- 适合 (Suitable)：具备标准无缺陷 Golden 模板且仅存在刚性纯平移偏移的配准差分检测（ReferenceDiff + PhaseCorrelation）。
- 适合 (Suitable)：存在微弱颗粒背景噪声、需利用细长比与紧凑圆度/局部环形显著度保留细划痕并抑制噪点的场景。
- 不适合 (Not Suitable)：待检图与参考图之间存在明显旋转、缩放或非刚性形变的 ReferenceDiff 模式（PhaseCorrelation 仅补偿纯平移）。
- 不适合 (Not Suitable)：背景本身含有复杂随机图案或高语义类别差异、传统灰度梯度难以区分的缺陷（宜结合深度学习缺陷分割）。

## 已知限制 / Known Limitations
1. ReferenceDiff 模式必须提供有效 Reference 图像；若相位相关配准响应异常、平移超限或配准后平均差值反而恶化，算子会直接返回执行失败并给出拒绝原因。
2. Auto 阈值模式在 ReferenceDiff 下自动解析为 ReferenceStats（均值/稳健中位数 + Sigma 倍标准差并以 Threshold 为保底下限），在其余两种方法下自动解析为 Otsu。
3. 非 8 位高比特输入图像在内部经 OperatorImageDepthHelper 统一转换至单通道灰度处理，响应图最终输出为 8 位单通道图像。
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
6. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
7. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 2.0.1 | 2026-12-26 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
