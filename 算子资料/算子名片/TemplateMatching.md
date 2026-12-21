# 模板匹配 / TemplateMatch

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `TemplateMatchOperator` |
| 枚举值 (Enum) | `OperatorType.TemplateMatching` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `MatchingAndLocalization` |
| 分类 (Category) | 匹配与定位 |
| 分类顺序 (CategoryOrder) | 5 |
| 版本 (Version) | `1.4.0` |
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
该算子用于执行经典模板匹配与归一化梯度向量匹配（NGVC），支持空间-姿态金字塔粗精搜索；多目标结果通过基于 IoU 的 NMS 去重。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多域模板匹配与归一化梯度向量匹配（NGVC）` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：将源图像与模板转换至指定匹配域（原始灰度、Otsu 自适应 Canny 边缘、Sobel 归一化梯度幅值或逐像素单位归一化梯度向量场 NGVC），支持固定位姿滑动相关或启用 EnablePoseSearch 执行空间-姿态金字塔旋转尺度粗精搜索；对响应峰进行 3x3 局部二次曲面插值（含 Hessian 退化保护）提取亚像素偏移与峰曲率，并以确定性 IoU 非极大值抑制输出最多 MaxMatches 个目标。
- 先校验必填输入：`Image`、`Template`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Mask`。
- 参数解析覆盖 20 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `OpenCvSharp.Cv2.MatchTemplate (Gray/Edge/Gradient) + 逐像素单位梯度向量互相关 (NGVC) + 3x3 二次曲面亚像素插值 + 确定性 IoU NMS`
- `Cv2.MatchTemplate`
- `Cv2.Rectangle`
- `Cv2.DrawMarker`
- `Cv2.PutText`
- `Cv2.CheckRange`
- `Cv2.Line`
- `Cv2.MinMaxLoc`
- `Cv2.GaussianBlur`
- `Cv2.Threshold`
- `Cv2.Canny`
- `Cv2.Sobel`
- `Cv2.Magnitude`
- `Cv2.Normalize`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Method` | 匹配方法 | `enum` | CCoeffNormed | CCoeffNormed/归一化相关系数；SqDiff/平方差；SqDiffNormed/归一化平方差；CCorr/互相关；CCorrNormed/归一化互相关；CCoeff/相关系数 | Yes | OpenCV 经典滑动模板相似度度量方法；在 GradientVector 域下自动隐藏并由向量点积接管。 |
| `Domain` | 匹配域 | `enum` | Gray | Gray/灰度域；Edge/边缘域；Gradient/梯度幅值域；GradientVector/归一化梯度向量域(NGVC) | Yes | 参与匹配计算的特征表示空间：Gray 为灰度，Edge 为边缘，Gradient 为梯度幅值，GradientVector 为抗高光单位梯度向量。 |
| `Threshold` | 匹配分数阈值 | `double` | 0.8 | [0, 1] | Yes | 判定目标匹配有效的最低规范化分数阈值（0.0~1.0）。 |
| `MaxMatches` | 最大匹配数 | `int` | 1 | [1, 100] | Yes | 经 IoU 非极大值抑制后单帧最多输出的匹配目标数量上限（1~100）。 |
| `UseRoi` | 使用 ROI | `bool` | false | - | Yes | 是否仅在 RoiX、RoiY、RoiWidth、RoiHeight 指定的矩形子区域内搜索模板。 |
| `RoiX` | ROIX | `int` | 0 | >= 0 | Yes | 启用 UseRoi 时，搜索区域左上角在输入图像中的 X 像素坐标（单位：px）。 |
| `RoiY` | ROIY | `int` | 0 | >= 0 | Yes | 启用 UseRoi 时，搜索区域左上角在输入图像中的 Y 像素坐标（单位：px）。 |
| `RoiWidth` | ROI宽度 | `int` | 0 | >= 0 | Yes | 启用 UseRoi 时搜索区域的像素宽度（单位：px，须不小于模板宽度）。 |
| `RoiHeight` | ROI高度 | `int` | 0 | >= 0 | Yes | 启用 UseRoi 时搜索区域的像素高度（单位：px，须不小于模板高度）。 |
| `OriginMode` | Origin Mode | `enum` | Center | Center/中心；TopLeft/左上角；Custom/自定义 | Yes | 输出 Position 参考点在模板图像坐标系中的基准原点模式（中心、左上角或自定义坐标）。 |
| `OriginX` | Origin X | `double` | 0 | - | Yes | 当 OriginMode 为 Custom 时，自定义参考点在模板图像中的 X 像素坐标（单位：px）。 |
| `OriginY` | Origin Y | `double` | 0 | - | Yes | 当 OriginMode 为 Custom 时，自定义参考点在模板图像中的 Y 像素坐标（单位：px）。 |
| `EnablePoseSearch` | 启用姿态搜索 | `bool` | false | - | Yes | 是否开启旋转角度与缩放尺度的金字塔多姿态联合搜索（关闭时仅做纯平移快速匹配）。 |
| `AngleStart` | 角度起点 | `double` | 0 | [-180, 180] | Yes | 启用姿态搜索时的旋转搜索起始角度（单位：°，范围 -180~180）。 |
| `AngleExtent` | 角度范围 | `double` | 0 | [0, 360] | Yes | 启用姿态搜索时从 AngleStart 正向延伸的旋转角度总跨度（单位：°，范围 0~360）。 |
| `AngleStep` | 角度步长 | `double` | 1 | [0.1, 45] | Yes | 启用姿态搜索时在最细层上的旋转角度采样步长（单位：°，0.1~45.0）。 |
| `ScaleMin` | 最小尺度 | `double` | 1 | [0.2, 3] | Yes | 启用姿态搜索时的最小缩放倍率下限（0.2~3.0，须不大于 ScaleMax）。 |
| `ScaleMax` | 最大尺度 | `double` | 1 | [0.2, 3] | Yes | 启用姿态搜索时的最大缩放倍率上限（0.2~3.0，须不小于 ScaleMin）。 |
| `ScaleStep` | 尺度步长 | `double` | 0.05 | [0.01, 1] | Yes | 启用姿态搜索时在最细层上的缩放尺度采样间隔（0.01~1.0）。 |
| `PyramidLevels` | 姿态搜索金字塔层数 | `int` | 1 | [1, 4] | Yes | 启用姿态搜索时由粗到精加速搜索构建的图像金字塔层数（1~4 层）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待检索的源图像，尺寸必须不小于模板图像，支持灰度图或彩色图。 |
| `Template` | 模板图像 | `Image` | Yes | 用于滑动比对的目标模板图像，宽高不得大于源图像或有效搜索 ROI。 |
| `Mask` | 搜索掩膜 | `Image` | No | 可选搜索区域或模板有效像素掩膜图像（非零区域参与匹配或允许峰值落点）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 标注了所有检出目标绿色矩形框、红色参考点十字与规范化分数的可视化图像。 |
| `Position` | 匹配位置 | `Point` | 最优匹配目标按 OriginMode 折算并叠加亚像素偏移后的参考点坐标 Position(X, Y)。 |
| `Score` | 匹配分数 | `Float` | 最优匹配目标的主匹配分数（与 NormalizedScore 一致，范围 0~1，越大越相似）。 |
| `NormalizedScore` | 规范化分数 | `Float` | 将各类匹配方法统一映射到 [0, 1] 区间且单调递增的规范化相似度得分。 |
| `RawResponse` | 原始响应值 | `Float` | 底层相关矩阵或梯度点积在最佳匹配峰值处的未归一化原始数值响应。 |
| `SubpixelOffsetX` | 亚像素峰值 X 偏移 | `Float` | 基于响应面邻域二次插值估计的峰值相对于整像素网格点的 X 亚像素偏移（单位：px）。 |
| `SubpixelOffsetY` | 亚像素峰值 Y 偏移 | `Float` | 基于响应面邻域二次插值估计的峰值相对于整像素网格点的 Y 亚像素偏移（单位：px）。 |
| `PeakCurvature` | 响应峰曲率 | `Float` | 最佳匹配点局部响应面的二阶曲率指标，反映相关峰的尖锐度与定位确定性。 |
| `Angle` | 匹配角度 | `Float` | 最优匹配目标的旋转角度（单位：°；未启用姿态搜索时固定为 0）。 |
| `Scale` | 匹配尺度 | `Float` | 最优匹配目标的缩放尺度倍率（未启用姿态搜索时固定为 1.0）。 |
| `IsMatch` | 是否匹配 | `Boolean` | 是否至少检出 1 个规范化分数不低于 Threshold 阈值的有效匹配目标。 |
| `Matches` | 匹配列表 | `Any` | 经 IoU NMS 去重后的匹配目标字典列表，含 Position、Center、TopLeft、Score、Angle、Scale 及亚像素指标。 |
| `MatchCount` | 匹配数量 | `Integer` | 达到分数阈值并通过 NMS 去重保留的有效匹配目标总数量。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `AngleExtent` | metadata; - | visible: -; hidden: ALL(EnablePoseSearch != true) | enabled: -; disabled: ALL(EnablePoseSearch != true) | ALL(EnablePoseSearch != true) | - | - | `TEMPLATE_MATCHING_POSE_SEARCH` |
| `AngleStart` | metadata; - | visible: -; hidden: ALL(EnablePoseSearch != true) | enabled: -; disabled: ALL(EnablePoseSearch != true) | ALL(EnablePoseSearch != true) | - | - | `TEMPLATE_MATCHING_POSE_SEARCH` |
| `AngleStep` | metadata; - | visible: -; hidden: ALL(EnablePoseSearch != true) | enabled: -; disabled: ALL(EnablePoseSearch != true) | ALL(EnablePoseSearch != true) | - | - | `TEMPLATE_MATCHING_POSE_SEARCH` |
| `Method` | metadata; - | visible: -; hidden: ALL(Domain == GradientVector) | enabled: -; disabled: ALL(Domain == GradientVector) | ALL(Domain == GradientVector) | - | - | `TEMPLATE_MATCHING_METHOD_FIXED_FOR_GRADIENT_VECTOR` |
| `OriginX` | metadata; - | visible: -; hidden: ALL(OriginMode != Custom) | enabled: -; disabled: ALL(OriginMode != Custom) | ALL(OriginMode != Custom) | - | - | `TEMPLATE_MATCHING_CUSTOM_ORIGIN` |
| `OriginY` | metadata; - | visible: -; hidden: ALL(OriginMode != Custom) | enabled: -; disabled: ALL(OriginMode != Custom) | ALL(OriginMode != Custom) | - | - | `TEMPLATE_MATCHING_CUSTOM_ORIGIN` |
| `PyramidLevels` | metadata; - | visible: -; hidden: ALL(EnablePoseSearch != true) | enabled: -; disabled: ALL(EnablePoseSearch != true) | ALL(EnablePoseSearch != true) | - | - | `TEMPLATE_MATCHING_POSE_SEARCH` |
| `RoiHeight` | metadata; - | visible: -; hidden: ALL(UseRoi != true) | enabled: -; disabled: ALL(UseRoi != true) | ALL(UseRoi != true) | - | - | `TEMPLATE_MATCHING_ROI_ONLY_WHEN_ENABLED` |
| `RoiWidth` | metadata; - | visible: -; hidden: ALL(UseRoi != true) | enabled: -; disabled: ALL(UseRoi != true) | ALL(UseRoi != true) | - | - | `TEMPLATE_MATCHING_ROI_ONLY_WHEN_ENABLED` |
| `RoiX` | metadata; - | visible: -; hidden: ALL(UseRoi != true) | enabled: -; disabled: ALL(UseRoi != true) | ALL(UseRoi != true) | - | - | `TEMPLATE_MATCHING_ROI_ONLY_WHEN_ENABLED` |
| `RoiY` | metadata; - | visible: -; hidden: ALL(UseRoi != true) | enabled: -; disabled: ALL(UseRoi != true) | ALL(UseRoi != true) | - | - | `TEMPLATE_MATCHING_ROI_ONLY_WHEN_ENABLED` |
| `ScaleMax` | metadata; - | visible: -; hidden: ALL(EnablePoseSearch != true) | enabled: -; disabled: ALL(EnablePoseSearch != true) | ALL(EnablePoseSearch != true) | - | - | `TEMPLATE_MATCHING_POSE_SEARCH` |
| `ScaleMin` | metadata; - | visible: -; hidden: ALL(EnablePoseSearch != true) | enabled: -; disabled: ALL(EnablePoseSearch != true) | ALL(EnablePoseSearch != true) | - | - | `TEMPLATE_MATCHING_POSE_SEARCH` |
| `ScaleStep` | metadata; - | visible: -; hidden: ALL(EnablePoseSearch != true) | enabled: -; disabled: ALL(EnablePoseSearch != true) | ALL(EnablePoseSearch != true) | - | - | `TEMPLATE_MATCHING_POSE_SEARCH` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Exact support for CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels (9 allowed, 19 rejected, 0 unknown). | Color and high-depth inputs are normalized to single-channel CV_8UC1 before matching; CV_32F rejects NaN and Infinity. | Output Image is CV_8UC3 visualization canvas; geometric outputs are pixel-space coordinates. | CV_32F inputs reject non-finite values fail-closed via CheckRange. | RejectNonFiniteFor32F | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `Mask` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Exact support for CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels (9 allowed, 19 rejected, 0 unknown). | Color and high-depth inputs are normalized to single-channel CV_8UC1 before matching; CV_32F rejects NaN and Infinity. | Output Image is CV_8UC3 visualization canvas; geometric outputs are pixel-space coordinates. | CV_32F inputs reject non-finite values fail-closed via CheckRange. | RejectNonFiniteFor32F | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `Template` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Exact support for CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels (9 allowed, 19 rejected, 0 unknown). | Color and high-depth inputs are normalized to single-channel CV_8UC1 before matching; CV_32F rejects NaN and Infinity. | Output Image is CV_8UC3 visualization canvas; geometric outputs are pixel-space coordinates. | CV_32F inputs reject non-finite values fail-closed via CheckRange. | RejectNonFiniteFor32F | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC3, CV_64FC4 | Bit depths CV_8S, CV_16S, CV_32S, and CV_64F are not supported by TemplateMatchOperator (supported: CV_8U, CV_16U, CV_32F). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1 | CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels are accepted and converted to single-channel grayscale prior to matching. | `Allowed` | `VerifiedSupport` | C3/C4 inputs are converted to grayscale; CV_16U and CV_32F inputs are scaled to CV_8UC1 via OperatorImageDepthHelper.EnsureSingleChannelGray. | Visualization Output Image is always CV_8UC3; coordinates and scores are floating-point scalars. | 8-bit 0..255 working domain; CV_32F inputs reject NaN and Infinity fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels are accepted and converted to single-channel grayscale prior to matching. | `Allowed` | `VerifiedConversion` | C3/C4 inputs are converted to grayscale; CV_16U and CV_32F inputs are scaled to CV_8UC1 via OperatorImageDepthHelper.EnsureSingleChannelGray. | Visualization Output Image is always CV_8UC3; coordinates and scores are floating-point scalars. | 8-bit 0..255 working domain; CV_32F inputs reject NaN and Infinity fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels are accepted and converted to single-channel grayscale prior to matching. | `Allowed` | `VerifiedConversion` | C3/C4 inputs are converted to grayscale; CV_16U and CV_32F inputs are scaled to CV_8UC1 via OperatorImageDepthHelper.EnsureSingleChannelGray. | Visualization Output Image is always CV_8UC3; coordinates and scores are floating-point scalars. | 8-bit 0..255 working domain; CV_32F inputs reject NaN and Infinity fail-closed. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_8SC2, CV_16UC2, CV_16SC2, CV_32SC2, CV_32FC2, CV_64FC2 | Two-channel images are not supported by TemplateMatchOperator (supported channels: 1, 3, 4). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Mask` | Default | CV_8SC1, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC3, CV_64FC4 | Bit depths CV_8S, CV_16S, CV_32S, and CV_64F are not supported by TemplateMatchOperator (supported: CV_8U, CV_16U, CV_32F). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Mask` | Default | CV_8UC1 | CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels are accepted and converted to single-channel grayscale prior to matching. | `Allowed` | `VerifiedSupport` | C3/C4 inputs are converted to grayscale; CV_16U and CV_32F inputs are scaled to CV_8UC1 via OperatorImageDepthHelper.EnsureSingleChannelGray. | Visualization Output Image is always CV_8UC3; coordinates and scores are floating-point scalars. | 8-bit 0..255 working domain; CV_32F inputs reject NaN and Infinity fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Mask` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels are accepted and converted to single-channel grayscale prior to matching. | `Allowed` | `VerifiedConversion` | C3/C4 inputs are converted to grayscale; CV_16U and CV_32F inputs are scaled to CV_8UC1 via OperatorImageDepthHelper.EnsureSingleChannelGray. | Visualization Output Image is always CV_8UC3; coordinates and scores are floating-point scalars. | 8-bit 0..255 working domain; CV_32F inputs reject NaN and Infinity fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Mask` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels are accepted and converted to single-channel grayscale prior to matching. | `Allowed` | `VerifiedConversion` | C3/C4 inputs are converted to grayscale; CV_16U and CV_32F inputs are scaled to CV_8UC1 via OperatorImageDepthHelper.EnsureSingleChannelGray. | Visualization Output Image is always CV_8UC3; coordinates and scores are floating-point scalars. | 8-bit 0..255 working domain; CV_32F inputs reject NaN and Infinity fail-closed. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Mask` | Default | CV_8UC2, CV_8SC2, CV_16UC2, CV_16SC2, CV_32SC2, CV_32FC2, CV_64FC2 | Two-channel images are not supported by TemplateMatchOperator (supported channels: 1, 3, 4). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Template` | Default | CV_8SC1, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC3, CV_64FC4 | Bit depths CV_8S, CV_16S, CV_32S, and CV_64F are not supported by TemplateMatchOperator (supported: CV_8U, CV_16U, CV_32F). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Template` | Default | CV_8UC1 | CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels are accepted and converted to single-channel grayscale prior to matching. | `Allowed` | `VerifiedSupport` | C3/C4 inputs are converted to grayscale; CV_16U and CV_32F inputs are scaled to CV_8UC1 via OperatorImageDepthHelper.EnsureSingleChannelGray. | Visualization Output Image is always CV_8UC3; coordinates and scores are floating-point scalars. | 8-bit 0..255 working domain; CV_32F inputs reject NaN and Infinity fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Template` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels are accepted and converted to single-channel grayscale prior to matching. | `Allowed` | `VerifiedConversion` | C3/C4 inputs are converted to grayscale; CV_16U and CV_32F inputs are scaled to CV_8UC1 via OperatorImageDepthHelper.EnsureSingleChannelGray. | Visualization Output Image is always CV_8UC3; coordinates and scores are floating-point scalars. | 8-bit 0..255 working domain; CV_32F inputs reject NaN and Infinity fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Template` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels are accepted and converted to single-channel grayscale prior to matching. | `Allowed` | `VerifiedConversion` | C3/C4 inputs are converted to grayscale; CV_16U and CV_32F inputs are scaled to CV_8UC1 via OperatorImageDepthHelper.EnsureSingleChannelGray. | Visualization Output Image is always CV_8UC3; coordinates and scores are floating-point scalars. | 8-bit 0..255 working domain; CV_32F inputs reject NaN and Infinity fail-closed. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Template` | Default | CV_8UC2, CV_8SC2, CV_16UC2, CV_16SC2, CV_32SC2, CV_32FC2, CV_64FC2 | Two-channel images are not supported by TemplateMatchOperator (supported channels: 1, 3, 4). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`DD499B7D35C534160BD2DE44FB847F2032BFC3E083229B0FB76B8A5FC4446593`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`
- `type:ClearVision.Product.Infrastructure.Operators.TemplateMatchCore`
- `type:ClearVision.Product.Infrastructure.Operators.TemplateMatchImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `FailureReason` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `Found` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Message` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `PoseSearchEnabled` | `Boolean` | 源码顶层输出字典初始化中可见字段。 |
| `TemplateHeight` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `TemplateWidth` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 固定位姿约为 O(W*H log(W*H))（OpenCV 频域/滑动卷积）；启用姿态搜索约为 O(sum_l(A_l * S_l * P_l)) |
| 典型耗时 (Typical Latency) | 固定位姿通常 1~10 ms；启用旋转尺度姿态金字塔搜索视姿态网格大小约 10~80 ms |
| 内存特征 (Memory Profile) | O(W*H + W_t*H_t)，用于特征域特征图、双通道梯度向量场与响应矩阵 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 12 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：位移为主或小范围旋转缩放下的印刷标识、丝印图案、电子元器件与基准 Mark 点高精度定位。
- 适合 (Suitable)：存在局部镜面反光、非均匀照明或低对比度衰减的场景（推荐使用 GradientVector 归一化梯度向量域）。
- 适合 (Suitable)：需要同时输出规范化分数、亚像素峰值偏移、响应峰曲率及多目标列表的定量定位任务。
- 不适合 (Not Suitable)：存在显著三维透视倾斜或局部柔性形变的目标（应改用平面特征匹配或局部可变形匹配算子）。
- 不适合 (Not Suitable)：大角度全周（0°~360°）加宽尺度范围的高速稀疏轮廓定位（推荐优先使用旋转尺度模板匹配的 SparseGradient 模式）。

## 已知限制 / Known Limitations
1. 模板图像宽高不得超过源图像或有效搜索 ROI 尺寸，否则直接返回执行失败。
2. 当 Domain 选为 GradientVector 时，底层固定采用归一化梯度向量点积相关，Method 参数不参与计算。
3. SqDiff 与 SqDiffNormed 原始响应越小越优，算子已将其统一映射为越大越优的 NormalizedScore（0~1）与 Threshold 比较。
4. OpenCV 原生带模板掩膜的 MatchTemplate 仅支持 SqDiff 与 CCorrNormed；其余方法在姿态搜索时回退为分数图掩膜过滤。
5. 输入图像、模板与可选搜索掩膜均要求 CV_8U/CV_16U/CV_32F 且通道数为 1/3/4；CV_32F 输入若含 NaN/Infinity 将直接 Fail-Closed 拦截。
6. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
7. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
8. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.4.0 | 2026-12-21 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
