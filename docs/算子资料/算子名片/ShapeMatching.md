# 旋转尺度模板匹配 / ShapeMatching

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ShapeMatchingOperator` |
| 枚举值 (Enum) | `OperatorType.ShapeMatching` |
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
该算子用于支持灰度模板匹配与 Steger 稀疏梯度形状匹配（空间-姿态联合金字塔粗精搜索与亚像素/亚角度精修）。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `金字塔旋转尺度灰度与稀疏梯度形状匹配` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：构建场景与模板多级金字塔并支持双引擎切换：GrayTemplate 模式在各层按旋转尺度步长执行掩膜感知灰度归一化相关并逐层收缩 ROI 与姿态邻域；SparseGradient 模式提取 Steger 风格稀疏边缘梯度点集（受 MaxModelPoints 约束），顶层经 OpenCV 相关快速初筛，细层在局部空间窗口与姿态邻域内追踪方向点积得分（支持 IgnorePolarity 忽略明暗对比度反转）并完成亚像素、亚角度细化与去重。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Template`。
- 参数解析覆盖 16 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `GrayTemplate: OpenCvSharp 仿射掩膜 MatchTemplate 金字塔搜索；SparseGradient: SparseGradientShapeEngine (单位梯度向量场 + 顶层 FFT TM_CCORR 粗搜 + 细层姿态邻域追踪与亚像素/亚角度精修)`
- `Cv2.ImRead`
- `Cv2.CheckRange`
- `Cv2.MatchTemplate`
- `Cv2.Add`
- `Cv2.MinMaxLoc`
- `Cv2.GaussianBlur`
- `Cv2.Sobel`
- `Cv2.PyrDown`
- `Cv2.CountNonZero`
- `Cv2.Compare`
- `Cv2.FloodFill`
- `Cv2.GetRotationMatrix2D`
- `Cv2.WarpAffine`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `TemplatePath` | 模板路径 | `file` | "" | - | No | 离线模板图像文件路径；未连接 Template 端口时按文件元数据指纹加载并缓存（上限 8 项）。 |
| `MinScore` | 最小分数 | `double` | 0.7 | [0.1, 1] | Yes | 判定目标匹配有效的最低相似度得分阈值（0.1~1.0）。 |
| `MaxMatches` | 最大匹配数 | `int` | 1 | [1, 50] | Yes | 经去重后单帧最多输出的有效匹配目标数量上限（1~50）。 |
| `AngleStart` | 起始角度 | `double` | -30 | [-180, 180] | Yes | 旋转搜索区间的起始角度（单位：°，范围 -180~180）。 |
| `AngleExtent` | 角度范围 | `double` | 60 | [0, 360] | Yes | 从 AngleStart 正向延伸的旋转搜索总角度跨度（单位：°，0~360，终点为 AngleStart+AngleExtent）。 |
| `AngleStep` | 角度步长 | `double` | 1 | [0.1, 10] | Yes | 最细金字塔层级上的角度采样步长（单位：°，0.1~10.0），粗层按层级自动放大步长。 |
| `ScaleMin` | 最小缩放 | `double` | 1 | [0.2, 3] | Yes | 均匀尺度搜索区间的最小缩放倍率下限（0.2~3.0，1.0 表示原始模板大小）。 |
| `ScaleMax` | 最大缩放 | `double` | 1 | [0.2, 3] | Yes | 均匀尺度搜索区间的最大缩放倍率上限（0.2~3.0，须不小于 ScaleMin）。 |
| `ScaleStep` | 缩放步长 | `double` | 0.1 | [0.01, 1] | Yes | 最细金字塔层级上的尺度采样步长（0.01~1.0）；当 ScaleMin 等于 ScaleMax 时仅搜索单一尺度。 |
| `NumLevels` | 金字塔层级 | `int` | 3 | [1, 6] | Yes | 空间与姿态由粗到精搜索构建的图像金字塔最大层数（1~6 层）。 |
| `OriginMode` | Origin Mode | `enum` | Center | Center/中心；TopLeft/左上角；Custom/自定义 | Yes | 输出 ReferenceX/ReferenceY 与 Position 在模板坐标系中的参考原点基准模式。 |
| `OriginX` | Origin X | `double` | 0 | - | Yes | 当 OriginMode 为 Custom 时，自定义参考原点在模板图像中的 X 像素坐标（单位：px）。 |
| `OriginY` | Origin Y | `double` | 0 | - | Yes | 当 OriginMode 为 Custom 时，自定义参考原点在模板图像中的 Y 像素坐标（单位：px）。 |
| `MatchMode` | Match Mode | `enum` | GrayTemplate | GrayTemplate/灰度模板匹配；SparseGradient/稀疏梯度形状匹配(Steger) | Yes | 匹配算法引擎：GrayTemplate 为灰度归一化相关金字塔搜索，SparseGradient 为稀疏边缘梯度点集形状匹配。 |
| `IgnorePolarity` | Ignore Polarity | `bool` | false | - | Yes | 仅 SparseGradient 模式生效：是否忽略边缘明暗对比极性反转（使用梯度点积绝对值或平方度量）。 |
| `MaxModelPoints` | Max Model Points | `int` | 260 | [40, 2000] | Yes | 仅 SparseGradient 模式生效：最细层模板最多提取的稀疏边缘梯度模型点数量上限（40~2000）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 搜索图像 | `Image` | Yes | 待检索的场景图像，支持 CV_8U/CV_16U/CV_32F 的 1/3/4 通道输入。 |
| `Template` | 模板图像 | `Image` | No | 可选在线模板图像（支持 CV_8U/CV_16U/CV_32F 的 1/3/4 通道输入）；连接后优先于 TemplatePath 参数构建旋转尺度匹配模型。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 绘制了检出目标旋转缩放边框、参考点标记及匹配分数/角度叠加文本的可视化图像。 |
| `Matches` | 匹配列表 | `Any` | 匹配目标字典列表，每项包含 X/Y、XSubpixel/YSubpixel、Angle、Scale、Score、CenterX/Y、ReferenceX/Y 及 Width/Height。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `IgnorePolarity` | metadata; - | visible: -; hidden: ALL(MatchMode != SparseGradient) | enabled: -; disabled: ALL(MatchMode != SparseGradient) | ALL(MatchMode != SparseGradient) | - | - | `SHAPE_MATCHING_SPARSE_GRADIENT_ONLY` |
| `MaxModelPoints` | metadata; - | visible: -; hidden: ALL(MatchMode != SparseGradient) | enabled: -; disabled: ALL(MatchMode != SparseGradient) | ALL(MatchMode != SparseGradient) | - | - | `SHAPE_MATCHING_SPARSE_GRADIENT_ONLY` |
| `OriginX` | metadata; - | visible: -; hidden: ALL(OriginMode != Custom) | enabled: -; disabled: ALL(OriginMode != Custom) | ALL(OriginMode != Custom) | - | - | `SHAPE_MATCHING_CUSTOM_ORIGIN_ONLY` |
| `OriginY` | metadata; - | visible: -; hidden: ALL(OriginMode != Custom) | enabled: -; disabled: ALL(OriginMode != Custom) | ALL(OriginMode != Custom) | - | - | `SHAPE_MATCHING_CUSTOM_ORIGIN_ONLY` |
| `TemplatePath` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | template_resource | Template | `SHAPE_MATCHING_TEMPLATE_FROM_PORT_OR_FILE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Verified support for CV_8U, CV_16U, and CV_32F grayscale, BGR, and BGRA inputs (12 allowed, 16 rejected, 0 unknown). | Multi-channel inputs convert to gray and non-8U inputs perform affine range scaling to CV_8UC1 before matching. | Visualization Image output is always CV_8UC3. | 8-bit 0..255 rotation-scale matching domain; CV_32F inputs reject non-finite values fail-closed. | RejectNonFiniteForFloat32 | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `Template` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Verified support for CV_8U, CV_16U, and CV_32F grayscale, BGR, and BGRA inputs (12 allowed, 16 rejected, 0 unknown). | Multi-channel inputs convert to gray and non-8U inputs perform affine range scaling to CV_8UC1 before matching. | Visualization Image output is always CV_8UC3. | 8-bit 0..255 rotation-scale matching domain; CV_32F inputs reject non-finite values fail-closed. | RejectNonFiniteForFloat32 | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Bit depths CV_8S, CV_16S, CV_32S, and CV_64F are not supported by ShapeMatching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1 | CV_8U, CV_16U, and CV_32F inputs with 1, 3, or 4 channels are converted to single-channel 8-bit grayscale for rotation-scale matching. | `Allowed` | `VerifiedSupport` | Multi-channel inputs convert via BGR2GRAY/BGRA2GRAY; non-8U inputs perform per-image affine range scaling to CV_8UC1 before pyramid construction. | Output Image is always a CV_8UC3 visualization canvas; Matches contains pixel-space coordinates, angles, scales, and scores. | 8-bit 0..255 matching working domain; CV_32F inputs reject NaN and Infinity fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | CV_8U, CV_16U, and CV_32F inputs with 1, 3, or 4 channels are converted to single-channel 8-bit grayscale for rotation-scale matching. | `Allowed` | `VerifiedConversion` | Multi-channel inputs convert via BGR2GRAY/BGRA2GRAY; non-8U inputs perform per-image affine range scaling to CV_8UC1 before pyramid construction. | Output Image is always a CV_8UC3 visualization canvas; Matches contains pixel-space coordinates, angles, scales, and scores. | 8-bit 0..255 matching working domain; CV_32F inputs reject NaN and Infinity fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | CV_8U, CV_16U, and CV_32F inputs with 1, 3, or 4 channels are converted to single-channel 8-bit grayscale for rotation-scale matching. | `Allowed` | `VerifiedConversion` | Multi-channel inputs convert via BGR2GRAY/BGRA2GRAY; non-8U inputs perform per-image affine range scaling to CV_8UC1 before pyramid construction. | Output Image is always a CV_8UC3 visualization canvas; Matches contains pixel-space coordinates, angles, scales, and scores. | 8-bit 0..255 matching working domain; CV_32F inputs reject NaN and Infinity fail-closed. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Two-channel image layouts are not supported by ShapeMatching (supported: 1, 3, 4 channels). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Template` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Bit depths CV_8S, CV_16S, CV_32S, and CV_64F are not supported by ShapeMatching. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Template` | Default | CV_8UC1 | CV_8U, CV_16U, and CV_32F inputs with 1, 3, or 4 channels are converted to single-channel 8-bit grayscale for rotation-scale matching. | `Allowed` | `VerifiedSupport` | Multi-channel inputs convert via BGR2GRAY/BGRA2GRAY; non-8U inputs perform per-image affine range scaling to CV_8UC1 before pyramid construction. | Output Image is always a CV_8UC3 visualization canvas; Matches contains pixel-space coordinates, angles, scales, and scores. | 8-bit 0..255 matching working domain; CV_32F inputs reject NaN and Infinity fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Template` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | CV_8U, CV_16U, and CV_32F inputs with 1, 3, or 4 channels are converted to single-channel 8-bit grayscale for rotation-scale matching. | `Allowed` | `VerifiedConversion` | Multi-channel inputs convert via BGR2GRAY/BGRA2GRAY; non-8U inputs perform per-image affine range scaling to CV_8UC1 before pyramid construction. | Output Image is always a CV_8UC3 visualization canvas; Matches contains pixel-space coordinates, angles, scales, and scores. | 8-bit 0..255 matching working domain; CV_32F inputs reject NaN and Infinity fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Template` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | CV_8U, CV_16U, and CV_32F inputs with 1, 3, or 4 channels are converted to single-channel 8-bit grayscale for rotation-scale matching. | `Allowed` | `VerifiedConversion` | Multi-channel inputs convert via BGR2GRAY/BGRA2GRAY; non-8U inputs perform per-image affine range scaling to CV_8UC1 before pyramid construction. | Output Image is always a CV_8UC3 visualization canvas; Matches contains pixel-space coordinates, angles, scales, and scores. | 8-bit 0..255 matching working domain; CV_32F inputs reject NaN and Infinity fail-closed. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Template` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Two-channel image layouts are not supported by ShapeMatching (supported: 1, 3, 4 channels). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`09094EED5E44A1F22F9822954FE826B5868B7FC8367C01C8312896B6C4AD2B94`
- `source:ClearVision.Product/src/ClearVision.Product.Infrastructure/Memory/RefCountedResourceCache.cs`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`
- `type:ClearVision.Product.Infrastructure.Operators.ShapeMatchingCore`
- `type:ClearVision.Product.Infrastructure.Operators.ShapeMatchingImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.SparseGradientShapeEngine`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | GrayTemplate: O(sum_l(A_l * S_l * P_l))；SparseGradient: 顶层 O(A_top * S_top * W_top * H_top log(W_top * H_top)) + 细层 O(C * K * M) |
| 典型耗时 (Typical Latency) | 通常 5~45 ms（取决于图像分辨率、旋转尺度搜索空间及金字塔层数，SparseGradient 在大角度搜索下显著快于逐角度全图灰度模板） |
| 内存特征 (Memory Profile) | O(W*H + M)，另加最多 8 个条目的引用计数离线模板图像缓存 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 10 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：存在显著平面旋转与均匀尺度缩放的刚性工件、标识或轮廓目标亚像素定位。
- 适合 (Suitable)：局部光照波动、非线性对比度变化甚至明暗极性反转（启用 SparseGradient + IgnorePolarity）下的稳健形状定位。
- 适合 (Suitable)：同视野多目标旋转尺度检出并输出带亚像素参考点、角度与尺度的 Matches 列表供下游 ROI 跟随。
- 不适合 (Not Suitable)：发生严重三维透视畸变或非均匀长宽比拉伸的目标（仅建模二维旋转与各向同性均匀缩放）。
- 不适合 (Not Suitable)：近似纯色或缺乏有效边缘梯度的低信号模板（算子会直接返回无匹配诊断结果）。

## 已知限制 / Known Limitations
1. IgnorePolarity 与 MaxModelPoints 仅在 MatchMode 为 SparseGradient 时生效，在 GrayTemplate 模式下会被规则隐藏并忽略。
2. 小尺寸模板配置过高 NumLevels 时，SparseGradient 会自动跳过有效模型点不足 12 个的过小顶层以防漏检。
3. 多目标去重在 GrayTemplate 模式采用 IoU NMS，在 SparseGradient 模式采用尺度自适应中心距离与角度容差联合去重。
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
6. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
7. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。
8. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.4.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
