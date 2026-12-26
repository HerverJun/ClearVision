# 平面特征匹配 / PlanarMatching

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `PlanarMatchingOperator` |
| 枚举值 (Enum) | `OperatorType.PlanarMatching` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `MatchingAndLocalization` |
| 分类 (Category) | 匹配与定位 |
| 分类顺序 (CategoryOrder) | 5 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:MatchingAndLocalization`, `分类显示:匹配与定位`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于基于局部特征匹配和单应性验证定位纹理平面目标，输出投影角点、评分与诊断。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多特征单应性平面匹配` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：将模板与搜索图像（或有效 ROI）统一转换至 8 位单通道灰度域提取二进制局部特征描述子，应用双向最近邻/次近邻距离比值过滤与稳定次级排序，在可选多尺度候选集上将缩放特征点按像素中心对齐还原至真实 ROI 像素空间后执行 RANSAC 单应性估计与几何门禁校验，择优折算至全局图像坐标系并输出综合评分、投影角点、单应矩阵与内点诊断指标。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Template`。
- 参数解析覆盖 20 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `ORB/AKAZE/BRISK DetectAndCompute -> BFMatcher 双向比值测试 -> 像素中心反缩放 -> HomographyVerificationHelper -> 多尺度评分优选 (OpenCvSharp)`
- `Cv2.Resize`
- `Cv2.ImDecode`
- `Cv2.Line`
- `Cv2.Circle`
- `Cv2.PutText`
- `Cv2.MinMaxLoc`
- `File.Exists`
- `File.ReadAllBytes`
- `HomographyVerificationHelper.TryEstimateAndVerify`
- `HomographyVerificationHelper.ComputeVerificationScore`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `OperatorImageDepthHelper.ConvertSingleChannelToByte`
- `OperatorImageDepthHelper.EnsureBgrColor`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `TemplatePath` | 模板图像路径 | `file` | "" | - | Yes | 离线模板图像文件路径；未连接 Template 端口时加载并支持最多 20 项引用计数 LRU 特征缓存。 |
| `DetectorType` | 特征检测器 | `enum` | ORB | ORB/ORB特征；AKAZE/AKAZE特征；BRISK/BRISK特征 | Yes | 局部二进制特征检测与描述子算法类型：ORB 速度最快，AKAZE/BRISK 对模糊与尺度更稳健。 |
| `MaxFeatures` | 最大特征数 | `int` | 1000 | [100, 5000] | Yes | 从模板与搜索图像中提取并保留的最大局部特征点数量上限（100~5000）。 |
| `ScaleFactor` | 缩放因子 | `double` | 1.2 | [1.01, 2] | Yes | ORB 检测器内部图像金字塔相邻层之间的尺度缩放倍率（1.01~2.0，仅在 ORB 模式下生效）。 |
| `NLevels` | 金字塔层级 | `int` | 8 | [1, 16] | Yes | ORB 检测器构建的多尺度图像金字塔层数（1~16 层，仅在 ORB 模式下生效）。 |
| `MatchRatio` | 匹配比率（Lowe） | `double` | 0.75 | [0.5, 0.95] | Yes | Lowe 最近邻与次近邻描述子距离比值阈值（0.5~0.95），越小过滤越严格。 |
| `RansacThreshold` | RANSAC阈值（px） | `double` | 3 | [0.5, 10] | Yes | RANSAC 估计单应性矩阵时判定匹配对为内点的最大重投影误差阈值（0.5~10.0 px）。 |
| `MinMatchCount` | 最小匹配数量 | `int` | 10 | [4, 100] | Yes | 进入单应性矩阵拟合所需的最小有效特征匹配对数量阈值（4~100）。 |
| `MinInliers` | 最小内点数 | `int` | 8 | [4, 100] | Yes | 单应性几何校验通过所需的最小 RANSAC 内点绝对数量阈值（4~100）。 |
| `MinInlierRatio` | 最小内点比例 | `double` | 0.25 | [0.1, 1] | Yes | 单应性几何校验通过所需的最小内点占比阈值（0.1~1.0）。 |
| `ScoreThreshold` | 分数阈值 | `double` | 0.5 | [0, 1] | Yes | 判定平面匹配最终成功（IsMatch=true）的最低综合匹配分数阈值（0.0~1.0）。 |
| `AllowCenterOnlyProjection` | Allow Center-Only Projection | `bool` | false | - | Yes | 目标部分超出视野边界时，是否允许仅要求投影中心位于图像内即放行边界校验。 |
| `UseRoi` | 使用ROI | `bool` | false | - | Yes | 是否仅在指定矩形 ROI 内提取场景特征并执行匹配，匹配角点会自动折算回原图全局坐标。 |
| `RoiX` | ROIX | `int` | 0 | [-100000, 100000] | Yes | 启用 UseRoi 时，搜索区域左上角在原图中的 X 像素坐标（单位：px）。 |
| `RoiY` | ROIY | `int` | 0 | [-100000, 100000] | Yes | 启用 UseRoi 时，搜索区域左上角在原图中的 Y 像素坐标（单位：px）。 |
| `RoiWidth` | ROI宽度 | `int` | 0 | [0, 100000] | Yes | 启用 UseRoi 时搜索区域的像素宽度（单位：px，启用 ROI 时必须大于 0）。 |
| `RoiHeight` | ROI高度 | `int` | 0 | [0, 100000] | Yes | 启用 UseRoi 时搜索区域的像素高度（单位：px，启用 ROI 时必须大于 0）。 |
| `EnableMultiScale` | 启用多尺度 | `bool` | true | - | Yes | 是否在 [1-ScaleRange, 1+ScaleRange] 区间构建多组缩放搜索图以增强大尺度变化鲁棒性。 |
| `ScaleRange` | Scale Range (±) | `double` | 0.2 | [0, 1] | Yes | 启用多尺度搜索时相对于原始尺寸的对称缩放浮动比例范围（0.0~1.0，例如 0.2 表示 ±20%）。 |
| `EnableEarlyExit` | 启用提前退出 | `bool` | false | - | Yes | 多尺度遍历中一旦某个候选尺度通过几何校验且达到 ScoreThreshold，是否立即提前结束搜索。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 搜索图像 | `Image` | Yes | 待检索的场景图像（支持 8U/16U/32F 的 1/3/4 通道输入），可配合 UseRoi 限定局部搜索区域。 |
| `Template` | 模板图像 | `Image` | No | 可选在线模板图像（支持 8U/16U/32F 的 1/3/4 通道输入）；连接后优先于 TemplatePath 参数实时提取模板局部特征。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 绘制了平面目标透视投影四边形、中心点以及匹配分数、内点比与耗时叠加文本的 8 位 BGR 可视化图像。 |
| `IsMatch` | 是否匹配 | `Boolean` | 单应性几何校验通过且综合得分达到 ScoreThreshold 时为 true，否则为 false。 |
| `Score` | 分数 | `Float` | 融合特征匹配质量与单应性几何校验的综合匹配得分（范围 0~1）。 |
| `MatchCount` | 匹配数量 | `Integer` | 检出的有效平面目标数量（匹配成功时为 1，失败时为 0）。 |
| `Method` | 方法 | `String` | 实际执行的特征单应性方法标识字符串（如 FeatureHomography:ORB）。 |
| `FailureReason` | 失败原因 | `String` | 平面匹配未通过时的顶层失败原因诊断说明，匹配成功时为空字符串。 |
| `CandidateScore` | 候选特征得分 | `Float` | 单应性几何校验前基于特征匹配数量与描述子距离计算的初筛候选分数（0~1）。 |
| `InlierCount` | 内点数量 | `Integer` | RANSAC 单应性矩阵拟合后满足重投影误差阈值的有效内点匹配对数。 |
| `InlierRatio` | 内点比例 | `Float` | 单应性拟合内点数占通过比值测试候选匹配对总数的比例（0~1）。 |
| `MeanReprojectionError` | 平均重投影误差 | `Float` | 所有单应性内点投影坐标与实际特征点之间的平均重投影距离误差（单位：px）。 |
| `MaxReprojectionError` | 最大重投影误差 | `Float` | 单应性内点集合中的最大单点重投影距离误差（单位：px）。 |
| `AreaRatio` | 投影面积比 | `Float` | 投影四边形面积与模板原始面积的比值，用于监控异常透视压缩或膨胀。 |
| `CornersInsideCount` | 视场内角点数 | `Integer` | 模板四角投影后位于搜索图像有效边界内的角点数量（0~4）。 |
| `ProjectedCenterInside` | 投影中心在视场内 | `Boolean` | 模板中心经单应性矩阵投影后是否落在搜索图像边界内。 |
| `HomographyFailureReason` | 单应性失败原因 | `String` | 单应性矩阵估计或凸性/面积/重投影校验失败的具体原因，通过时为空字符串。 |
| `VerificationPassed` | 几何校验通过 | `Boolean` | RANSAC 单应性矩阵及其内点数、内点率与投影几何合法性校验是否全部通过。 |
| `MatchResult` | 匹配结果详情 | `Any` | 聚合了中心坐标、角点、单应矩阵、评分及各项特征与内点统计字段的结构化字典。 |
| `Homography` | 单应性矩阵 | `Any` | 从模板平面映射到场景图像全局坐标系的 3x3 单应性变换矩阵（double[3][3]）。 |
| `Corners` | 投影角点 | `PointList` | 模板四个角点映射至场景图像全局坐标系的像素坐标列表（4 个 Position 点）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `EnableEarlyExit` | metadata; - | visible: -; hidden: ALL(EnableMultiScale == false) | enabled: -; disabled: ALL(EnableMultiScale == false) | ALL(EnableMultiScale == false) | - | - | `PLANAR_MATCHING_MULTISCALE_PARAMS_ONLY_WHEN_ENABLED` |
| `NLevels` | metadata; - | visible: -; hidden: ALL(DetectorType != ORB) | enabled: -; disabled: ALL(DetectorType != ORB) | ALL(DetectorType != ORB) | - | - | `PLANAR_MATCHING_ORB_PYRAMID_PARAMS_ONLY` |
| `RoiHeight` | metadata; ALL(UseRoi == true) | visible: -; hidden: ALL(UseRoi == false) | enabled: -; disabled: ALL(UseRoi == false) | ALL(UseRoi == false) | - | - | `PLANAR_MATCHING_ROI_ONLY_WHEN_ENABLED` |
| `RoiWidth` | metadata; ALL(UseRoi == true) | visible: -; hidden: ALL(UseRoi == false) | enabled: -; disabled: ALL(UseRoi == false) | ALL(UseRoi == false) | - | - | `PLANAR_MATCHING_ROI_ONLY_WHEN_ENABLED` |
| `RoiX` | metadata; - | visible: -; hidden: ALL(UseRoi == false) | enabled: -; disabled: ALL(UseRoi == false) | ALL(UseRoi == false) | - | - | `PLANAR_MATCHING_ROI_ONLY_WHEN_ENABLED` |
| `RoiY` | metadata; - | visible: -; hidden: ALL(UseRoi == false) | enabled: -; disabled: ALL(UseRoi == false) | ALL(UseRoi == false) | - | - | `PLANAR_MATCHING_ROI_ONLY_WHEN_ENABLED` |
| `ScaleFactor` | metadata; - | visible: -; hidden: ALL(DetectorType != ORB) | enabled: -; disabled: ALL(DetectorType != ORB) | ALL(DetectorType != ORB) | - | - | `PLANAR_MATCHING_ORB_PYRAMID_PARAMS_ONLY` |
| `ScaleRange` | metadata; - | visible: -; hidden: ALL(EnableMultiScale == false) | enabled: -; disabled: ALL(EnableMultiScale == false) | ALL(EnableMultiScale == false) | - | - | `PLANAR_MATCHING_MULTISCALE_PARAMS_ONLY_WHEN_ENABLED` |
| `TemplatePath` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | template_resource | Template | `PLANAR_MATCHING_TEMPLATE_FROM_PORT_OR_FILE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Verified support for 8U/16U/32F grayscale, BGR, and BGRA inputs. | Explicit color-to-gray conversion and per-image affine range quantization to CV_8UC1 before feature extraction. | Visualization Image output is always CV_8UC3. | 8-bit 0..255 feature extraction domain. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `Template` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Verified support for 8U/16U/32F grayscale, BGR, and BGRA inputs. | Explicit color-to-gray conversion and per-image affine range quantization to CV_8UC1 before feature extraction. | Visualization Image output is always CV_8UC3. | 8-bit 0..255 feature extraction domain. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1 | Input is converted to grayscale and quantized to CV_8UC1 before binary feature extraction. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1 before ORB/AKAZE/BRISK feature detection. | Output Image is CV_8UC3 visualization; Homography and Corners are pixel geometry. | 8-bit 0..255 feature extraction working domain. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | Input is converted to grayscale and quantized to CV_8UC1 before binary feature extraction. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1 before ORB/AKAZE/BRISK feature detection. | Output Image is CV_8UC3 visualization; Homography and Corners are pixel geometry. | 8-bit 0..255 feature extraction working domain. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | Input is converted to grayscale and quantized to CV_8UC1 before binary feature extraction. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1 before ORB/AKAZE/BRISK feature detection. | Output Image is CV_8UC3 visualization; Homography and Corners are pixel geometry. | 8-bit 0..255 feature extraction working domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Unsupported bit depth for planar feature matching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Template` | Default | CV_8UC1 | Input is converted to grayscale and quantized to CV_8UC1 before binary feature extraction. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1 before ORB/AKAZE/BRISK feature detection. | Output Image is CV_8UC3 visualization; Homography and Corners are pixel geometry. | 8-bit 0..255 feature extraction working domain. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Template` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | Input is converted to grayscale and quantized to CV_8UC1 before binary feature extraction. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1 before ORB/AKAZE/BRISK feature detection. | Output Image is CV_8UC3 visualization; Homography and Corners are pixel geometry. | 8-bit 0..255 feature extraction working domain. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Template` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | Input is converted to grayscale and quantized to CV_8UC1 before binary feature extraction. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1 before ORB/AKAZE/BRISK feature detection. | Output Image is CV_8UC3 visualization; Homography and Corners are pixel geometry. | 8-bit 0..255 feature extraction working domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Template` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Template` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Unsupported bit depth for planar feature matching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`9E9C19586960DA0381D90E98B72F46ADEAF996EC640995FD47C08FA779984DDE`
- `source:ClearVision.Product/src/ClearVision.Product.Infrastructure/Memory/RefCountedResourceCache.cs`
- `type:ClearVision.Product.Infrastructure.Operators.HomographyVerificationHelper`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`
- `type:ClearVision.Product.Infrastructure.Operators.PlanarMatchingCore`
- `type:ClearVision.Product.Infrastructure.Operators.PlanarMatchingImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Center` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `DetectorParameterDiagnostics` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `FeatureMatchCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Message` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `ProcessingTimeMs` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `SearchFeatures` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `TemplateFeatures` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `VerificationScore` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(S*(F log F + M + R*I))，其中 S 为搜索尺度数，F 为特征点数，M 为描述子匹配复杂度，R*I 为 RANSAC 采样开销 |
| 典型耗时 (Typical Latency) | 暂无独立 Golden 基准数据；已由平面特征匹配回归与算子单测覆盖 |
| 内存特征 (Memory Profile) | O(F + M + W*H)，另加容量上限为 20 的引用计数 LRU 模板特征缓存 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 4 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：存在透视倾斜、平面旋转或轻微尺度变化、满足平面单应性几何模型的纹理目标定位。
- 适合 (Suitable)：需要同时获取匹配分数、3x3 单应矩阵、四角投影点、内点指标与失败原因诊断的检测流程。
- 不适合 (Not Suitable)：非平面三维立体表面、强柔性非刚性形变或缺乏纹理的纯色目标。
- 不适合 (Not Suitable)：未加 ROI 约束或阈值过宽的密集重复纹理场景。

## 已知限制 / Known Limitations
1. 特征检测器仅支持 ORB、AKAZE 与 BRISK 三种免专利二进制特征算法。
2. 多尺度搜索在 [1 - ScaleRange, 1 + ScaleRange] 内采用最多 5 个固定离散尺度候选，而非连续尺度空间寻优。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
6. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。
7. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.2.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
