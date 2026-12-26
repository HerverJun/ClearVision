# 图像拼接 / ImageStitching

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ImageStitchingOperator` |
| 枚举值 (Enum) | `OperatorType.ImageStitching` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `ImagePreprocessing` |
| 分类 (Category) | 图像预处理 |
| 分类顺序 (CategoryOrder) | 2 |
| 版本 (Version) | `1.1.0` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:ImagePreprocessing`, `分类显示:图像预处理`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于将两张图像拼接成更大的全景式输出。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于 ORB 特征单应性配准与距离羽化/多频段金字塔融合的双图拼接` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：将 4 通道输入或单/多通道混拼输入统一规范化为 3 通道 BGR（双单通道输入保持 1 通道）；FeatureBased 模式先将灰度安全量化至 8UC1 提取最多 1200 个 ORB 特征点，经汉明距离 KNN 与 0.75 比率筛选及 RANSAC 单应性矩阵估计（至少 8 对有效匹配），再经纯托管齐次分母同号、局部雅可比保向非奇异、凸四边形与画布面积膨胀防 OOM 校验后透视投影至联合包围盒画布（失败自动回退手动水平重叠拼接）；最后使用欧氏距离变换羽化或自适应层数拉普拉斯金字塔多频段融合消除接缝，并对 32F 输出执行有限值门禁。
- 先校验必填输入：`Image1`、`Image2`；缺失时通常返回失败结果。
- 参数解析覆盖 3 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `ImageStitchingCore.TryResolveParameters / ImageStitchingCore.PlanFeatureStitchCanvas / ImageStitchingCore.PlanManualHorizontalLayout / ImageStitchingCore.DeterminePyramidLevels / ORB.DetectAndCompute / BFMatcher.KnnMatch / Cv2.FindHomography / Cv2.WarpPerspective / Cv2.DistanceTransform / Cv2.PyrDown / Cv2.PyrUp / Cv2.CheckRange`
- `Cv2.FindHomography`
- `Cv2.WarpPerspective`
- `Cv2.DistanceTransform`
- `Cv2.PyrDown`
- `Cv2.PyrUp`
- `Cv2.CheckRange`
- `Cv2.Gemm`
- `Cv2.BitwiseAnd`
- `Cv2.CountNonZero`
- `Cv2.BitwiseOr`
- `Cv2.Subtract`
- `Cv2.Multiply`
- `Cv2.Add`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Method` | 方法 | `enum` | FeatureBased | FeatureBased/特征点自动配准；Manual/手动水平拼接 | Yes | 配准拼接方式：FeatureBased 使用 ORB 特征与单应性矩阵自动配准（失败时回退手动拼接），Manual 按固定重叠率水平左右拼接。 |
| `OverlapPercent` | 重叠比例 | `double` | 20 | [0, 90] | Yes | 手动模式（Method=Manual）两图水平重叠宽度占较窄图像宽度的百分比（单位 %，范围 0.0~90.0）。 |
| `BlendMode` | 融合模式 | `enum` | Linear | Linear/距离羽化融合；MultiBand/多频段金字塔融合 | Yes | 重叠区域接缝融合策略：Linear 采用掩膜距离变换线性羽化过渡，MultiBand 采用拉普拉斯金字塔多频段融合抑制鬼影与曝光差。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image1` | 输入图像1 | `Image` | Yes | 作为拼接基准坐标系（手动模式下位于左侧）的第一幅输入图像，支持 1/3/4 通道（CV_8U/CV_16U/CV_32F）。 |
| `Image2` | 输入图像2 | `Image` | Yes | 待配准投影或向右拼接的第二幅输入图像，位深须与输入图像1一致（4 通道或跨通道输入会自动对齐为 3 通道 BGR）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 拼接图像 | `Image` | 完成几何配准与重叠区接缝融合后的全景拼接图像（双单通道输入输出 1 通道，其余输出 3 通道 BGR，位深与输入一致）。 |
| `OverlapRatio` | 重叠比例 | `Float` | 两幅图像有效区域的实际重叠率（0.0~1.0）：特征模式下为有效掩膜交并比，手动模式下为重叠宽度占较窄图宽度的比例。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `OverlapPercent` | metadata; - | visible: -; hidden: ALL(Method != Manual) | enabled: -; disabled: ALL(Method != Manual) | ALL(Method != Manual) | - | - | `IMAGE_STITCHING_OVERLAP_ONLY_IN_MANUAL` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image1` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3, 4 | Verified reference-frame stitching support for CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels on Image1. | Dual single-channel inputs preserve 1-channel output; 4-channel BGRA or mixed C1/C3/C4 pairs align explicitly to 3-channel BGR; feature extraction quantizes 16U/32F luminance to 8UC1 only for ORB descriptors while warping and blending preserve matching bit depth. | Output Image preserves matching input bit depth (CV_8U/CV_16U/CV_32F) with 1 channel for C1+C1 or 3 channels for all other supported channel combinations. | Unsigned saturation on CV_8U/CV_16U and IEEE-754 finite floating-point blending with pre- and post-execution finite range gates on CV_32F. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `Image2` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3, 4 | Verified secondary-frame stitching support for CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels matching Image1 depth. | Dual single-channel inputs preserve 1-channel output; 4-channel BGRA or mixed C1/C3/C4 pairs align explicitly to 3-channel BGR; feature extraction quantizes 16U/32F luminance to 8UC1 only for ORB descriptors while warping and blending preserve matching bit depth. | Output Image preserves matching input bit depth (CV_8U/CV_16U/CV_32F) with 1 channel for C1+C1 or 3 channels for all other supported channel combinations. | Unsigned saturation on CV_8U/CV_16U and IEEE-754 finite floating-point blending with pre- and post-execution finite range gates on CV_32F. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image1` | Default | CV_16SC1 | Depth CV_16SC1 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16SC3 | Depth CV_16SC3 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16SC4 | Depth CV_16SC4 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32SC1 | Depth CV_32SC1 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32SC3 | Depth CV_32SC3 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32SC4 | Depth CV_32SC4 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_64FC1 | Depth CV_64FC1 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_64FC3 | Depth CV_64FC3 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_64FC4 | Depth CV_64FC4 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8SC1 | Depth CV_8SC1 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8SC3 | Depth CV_8SC3 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8SC4 | Depth CV_8SC4 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16UC1 | Reference input CV_16UC1 defines stitching coordinate frame and bit depth. | `Allowed` | `VerifiedSupport` | Preserves 1-channel for C1+C1; mixed C1+C3/C4 normalizes C1 to 3-channel BGR; feature detection uses 8UC1 luminance copy only. | Output preserves CV_16U depth (1 channel for C1+C1, 3 channels BGR otherwise). | 16-bit unsigned [0, 65535] domain with feather or multi-band blending and unsigned saturation. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16UC3 | Reference input CV_16UC3 defines stitching coordinate frame and bit depth. | `Allowed` | `VerifiedSupport` | Preserves 1-channel for C1+C1; mixed C1+C3/C4 normalizes C1 to 3-channel BGR; feature detection uses 8UC1 luminance copy only. | Output preserves CV_16U depth (1 channel for C1+C1, 3 channels BGR otherwise). | 16-bit unsigned [0, 65535] domain with feather or multi-band blending and unsigned saturation. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16UC4 | Reference input CV_16UC4 defines stitching coordinate frame and bit depth. | `Allowed` | `VerifiedConversion` | BGRA converts explicitly to 3-channel BGR before stitching (alpha channel dropped). | Output preserves CV_16U depth (1 channel for C1+C1, 3 channels BGR otherwise). | 16-bit unsigned [0, 65535] domain with feather or multi-band blending and unsigned saturation. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32FC1 | Reference input CV_32FC1 defines stitching coordinate frame and bit depth. | `Allowed` | `VerifiedSupport` | Preserves 1-channel for C1+C1; mixed C1+C3/C4 normalizes C1 to 3-channel BGR; feature detection uses 8UC1 luminance copy only. | Output preserves CV_32F depth (1 channel for C1+C1, 3 channels BGR otherwise). | 32-bit IEEE-754 finite floating-point domain with pre- and post-execution finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32FC3 | Reference input CV_32FC3 defines stitching coordinate frame and bit depth. | `Allowed` | `VerifiedSupport` | Preserves 1-channel for C1+C1; mixed C1+C3/C4 normalizes C1 to 3-channel BGR; feature detection uses 8UC1 luminance copy only. | Output preserves CV_32F depth (1 channel for C1+C1, 3 channels BGR otherwise). | 32-bit IEEE-754 finite floating-point domain with pre- and post-execution finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32FC4 | Reference input CV_32FC4 defines stitching coordinate frame and bit depth. | `Allowed` | `VerifiedConversion` | BGRA converts explicitly to 3-channel BGR before stitching (alpha channel dropped). | Output preserves CV_32F depth (1 channel for C1+C1, 3 channels BGR otherwise). | 32-bit IEEE-754 finite floating-point domain with pre- and post-execution finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8UC1 | Reference input CV_8UC1 defines stitching coordinate frame and bit depth. | `Allowed` | `VerifiedSupport` | Preserves 1-channel for C1+C1; mixed C1+C3/C4 normalizes C1 to 3-channel BGR; feature detection uses 8UC1 luminance copy only. | Output preserves CV_8U depth (1 channel for C1+C1, 3 channels BGR otherwise). | 8-bit unsigned [0, 255] domain with feather or multi-band blending and unsigned saturation. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8UC3 | Reference input CV_8UC3 defines stitching coordinate frame and bit depth. | `Allowed` | `VerifiedSupport` | Preserves 1-channel for C1+C1; mixed C1+C3/C4 normalizes C1 to 3-channel BGR; feature detection uses 8UC1 luminance copy only. | Output preserves CV_8U depth (1 channel for C1+C1, 3 channels BGR otherwise). | 8-bit unsigned [0, 255] domain with feather or multi-band blending and unsigned saturation. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8UC4 | Reference input CV_8UC4 defines stitching coordinate frame and bit depth. | `Allowed` | `VerifiedConversion` | BGRA converts explicitly to 3-channel BGR before stitching (alpha channel dropped). | Output preserves CV_8U depth (1 channel for C1+C1, 3 channels BGR otherwise). | 8-bit unsigned [0, 255] domain with feather or multi-band blending and unsigned saturation. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16SC2 | Two-channel (CV_16SC2) layout is unsupported for ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16UC2 | Two-channel (CV_16UC2) layout is unsupported for ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32FC2 | Two-channel (CV_32FC2) layout is unsupported for ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32SC2 | Two-channel (CV_32SC2) layout is unsupported for ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_64FC2 | Two-channel (CV_64FC2) layout is unsupported for ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8SC2 | Two-channel (CV_8SC2) layout is unsupported for ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8UC2 | Two-channel (CV_8UC2) layout is unsupported for ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16SC1 | Depth CV_16SC1 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16SC3 | Depth CV_16SC3 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16SC4 | Depth CV_16SC4 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32SC1 | Depth CV_32SC1 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32SC3 | Depth CV_32SC3 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32SC4 | Depth CV_32SC4 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_64FC1 | Depth CV_64FC1 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_64FC3 | Depth CV_64FC3 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_64FC4 | Depth CV_64FC4 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8SC1 | Depth CV_8SC1 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8SC3 | Depth CV_8SC3 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8SC4 | Depth CV_8SC4 is not supported by ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16UC1 | Secondary input CV_16UC1 must match Image1 depth; warped and blended onto joint panorama canvas. | `Allowed` | `VerifiedSupport` | Preserves 1-channel for C1+C1; mixed C1+C3/C4 normalizes C1 to 3-channel BGR; feature detection uses 8UC1 luminance copy only. | Output preserves CV_16U depth (1 channel for C1+C1, 3 channels BGR otherwise). | 16-bit unsigned [0, 65535] domain with feather or multi-band blending and unsigned saturation. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16UC3 | Secondary input CV_16UC3 must match Image1 depth; warped and blended onto joint panorama canvas. | `Allowed` | `VerifiedSupport` | Preserves 1-channel for C1+C1; mixed C1+C3/C4 normalizes C1 to 3-channel BGR; feature detection uses 8UC1 luminance copy only. | Output preserves CV_16U depth (1 channel for C1+C1, 3 channels BGR otherwise). | 16-bit unsigned [0, 65535] domain with feather or multi-band blending and unsigned saturation. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16UC4 | Secondary input CV_16UC4 must match Image1 depth; warped and blended onto joint panorama canvas. | `Allowed` | `VerifiedConversion` | BGRA converts explicitly to 3-channel BGR before stitching (alpha channel dropped). | Output preserves CV_16U depth (1 channel for C1+C1, 3 channels BGR otherwise). | 16-bit unsigned [0, 65535] domain with feather or multi-band blending and unsigned saturation. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32FC1 | Secondary input CV_32FC1 must match Image1 depth; warped and blended onto joint panorama canvas. | `Allowed` | `VerifiedSupport` | Preserves 1-channel for C1+C1; mixed C1+C3/C4 normalizes C1 to 3-channel BGR; feature detection uses 8UC1 luminance copy only. | Output preserves CV_32F depth (1 channel for C1+C1, 3 channels BGR otherwise). | 32-bit IEEE-754 finite floating-point domain with pre- and post-execution finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32FC3 | Secondary input CV_32FC3 must match Image1 depth; warped and blended onto joint panorama canvas. | `Allowed` | `VerifiedSupport` | Preserves 1-channel for C1+C1; mixed C1+C3/C4 normalizes C1 to 3-channel BGR; feature detection uses 8UC1 luminance copy only. | Output preserves CV_32F depth (1 channel for C1+C1, 3 channels BGR otherwise). | 32-bit IEEE-754 finite floating-point domain with pre- and post-execution finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32FC4 | Secondary input CV_32FC4 must match Image1 depth; warped and blended onto joint panorama canvas. | `Allowed` | `VerifiedConversion` | BGRA converts explicitly to 3-channel BGR before stitching (alpha channel dropped). | Output preserves CV_32F depth (1 channel for C1+C1, 3 channels BGR otherwise). | 32-bit IEEE-754 finite floating-point domain with pre- and post-execution finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8UC1 | Secondary input CV_8UC1 must match Image1 depth; warped and blended onto joint panorama canvas. | `Allowed` | `VerifiedSupport` | Preserves 1-channel for C1+C1; mixed C1+C3/C4 normalizes C1 to 3-channel BGR; feature detection uses 8UC1 luminance copy only. | Output preserves CV_8U depth (1 channel for C1+C1, 3 channels BGR otherwise). | 8-bit unsigned [0, 255] domain with feather or multi-band blending and unsigned saturation. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8UC3 | Secondary input CV_8UC3 must match Image1 depth; warped and blended onto joint panorama canvas. | `Allowed` | `VerifiedSupport` | Preserves 1-channel for C1+C1; mixed C1+C3/C4 normalizes C1 to 3-channel BGR; feature detection uses 8UC1 luminance copy only. | Output preserves CV_8U depth (1 channel for C1+C1, 3 channels BGR otherwise). | 8-bit unsigned [0, 255] domain with feather or multi-band blending and unsigned saturation. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8UC4 | Secondary input CV_8UC4 must match Image1 depth; warped and blended onto joint panorama canvas. | `Allowed` | `VerifiedConversion` | BGRA converts explicitly to 3-channel BGR before stitching (alpha channel dropped). | Output preserves CV_8U depth (1 channel for C1+C1, 3 channels BGR otherwise). | 8-bit unsigned [0, 255] domain with feather or multi-band blending and unsigned saturation. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16SC2 | Two-channel (CV_16SC2) layout is unsupported for ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16UC2 | Two-channel (CV_16UC2) layout is unsupported for ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32FC2 | Two-channel (CV_32FC2) layout is unsupported for ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32SC2 | Two-channel (CV_32SC2) layout is unsupported for ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_64FC2 | Two-channel (CV_64FC2) layout is unsupported for ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8SC2 | Two-channel (CV_8SC2) layout is unsupported for ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8UC2 | Two-channel (CV_8UC2) layout is unsupported for ImageStitching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native feature matching or blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`BA17340BBD162F77B7816FFC8432347FC15D83B1C5DDBB952974C80447D978C0`
- `type:ClearVision.Product.Infrastructure.Memory.MatPool`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.ImageStitchingCore`
- `type:ClearVision.Product.Infrastructure.Operators.ImageStitchingImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `BlendImplementation` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `BlendModeApplied` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `FallbackTriggered` | `Boolean` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `MethodApplied` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(F² + W_out×H_out×C) |
| 典型耗时 (Typical Latency) | 含 ORB 特征匹配、托管像素级距离权重循环及金字塔构建，百万像素双图拼接通常在数十至上百毫秒量级 |
| 内存特征 (Memory Profile) | O(W_out×H_out×C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 15 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：大尺寸 PCB、长条形铝型材或宽幅卷材的双相机重叠视场全景拼图
- 适合 (Suitable)：表面具有丰富角点与纹理特征且近似处于同一平面的相邻工位局部图像无缝合成
- 不适合 (Not Suitable)：大面积纯色、高反光无纹理或高重复规则网格表面在 FeatureBased 模式下的自动配准（特征不足或误匹配将回退或错位）
- 不适合 (Not Suitable)：存在显著三维景深视差的非平面大角度多视角图像拼接（单一平面单应性矩阵无法消除视差重影）

## 已知限制 / Known Limitations
1. 特征配准失败时不会直接报错，而是自动降级为按默认或指定 OverlapPercent 计算水平重叠的左右手动平移拼接（ManualHorizontalStitch）
2. 4 通道 BGRA 输入与 1/3/4 通道混合拼接会自动转为 3 通道 BGR 输出（丢弃 Alpha 通道）；仅支持 CV_8U/CV_16U/CV_32F 且两图位深须一致
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
