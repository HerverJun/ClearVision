# 距离变换 / DistanceTransform

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `DistanceTransformOperator` |
| 枚举值 (Enum) | `OperatorType.DistanceTransform` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `SegmentationAndRegion` |
| 分类 (Category) | 分割与区域 |
| 分类顺序 (CategoryOrder) | 3 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:SegmentationAndRegion`, `分类显示:分割与区域`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于计算每个像素到最近零像素的距离，支持多种距离度量和有符号距离。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `二值掩膜距离变换与有符号距离场` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：将 8U/16U/32F（1/3/4 通道）输入图像转为单通道灰度，按源位深物理标称值域比例映射阈值并通过 Cv2.Compare 直接输出标准 CV_8UC1 二值掩膜（可选极性反转）；对全背景或全前景无零参考像素极端掩膜执行确定性有界距离计算以消除 OpenCV FLT_MAX 溢出，常规混合掩膜按选定距离度量计算前景正距离或前景-背景有符号距离场（SDF），最终输出 CV_32FC1 浮点距离图、最大内切距离及 Position 坐标与 Jet 伪彩可视化图。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 8 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `EnsureSingleChannelGray -> Cv2.CheckRange(32F) -> Cv2.Compare(源值域比例阈值生成 CV_8UC1) -> 极端全前景/全背景有界保护 -> Cv2.DistanceTransform -> Cv2.Subtract(有符号) -> Cv2.MinMaxLoc / Cv2.ApplyColorMap`
- `Cv2.CheckRange`
- `Cv2.Compare`
- `Cv2.DistanceTransform`
- `Cv2.Subtract`
- `Cv2.MinMaxLoc`
- `Cv2.ApplyColorMap`
- `Cv2.BitwiseNot`
- `Cv2.CountNonZero`
- `Cv2.Min`
- `Cv2.Max`
- `Cv2.Circle`
- `Cv2.PutText`
- `Cv2.Mean`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `DistanceType` | 距离类型 | `enum` | Euclidean | Euclidean/Euclidean (L2欧氏距离)；Manhattan/Manhattan (L1街区距离)；Chessboard/Chessboard (棋盘距离)；C/3x3 C (切比雪夫距离) | Yes | 像素到最近零值背景点的距离度量方式，Euclidean 为标准欧氏几何距离。 |
| `MaskSize` | 掩码大小 | `int` | 5 | [3, 5] | Yes | 距离变换扫描掩膜尺寸（仅允许 3 或 5：3 为 3×3 快速扫描，5 为 5×5 高精度欧氏近似掩膜）。 |
| `Signed` | 计算有符号距离 | `bool` | false | - | Yes | 是否计算有符号距离场（开启后前景内部距离为正值，背景区域到最近前景边界的距离为负值）。 |
| `Threshold` | 二值阈值 | `double` | 127 | [0, 255] | Yes | 距离变换前的二值化灰度阈值（以 8 位 0~255 为基准，高深位图像自动按比例映射至源物理标称值域）。 |
| `Invert` | 反转输入 | `bool` | false | - | Yes | 是否在距离变换前反转二值掩膜极性（开启后计算暗色目标内部到亮色背景的距离）。 |
| `Normalize` | 输出归一化 | `bool` | false | - | Yes | 伪彩可视化前是否使用线性归一化拉伸至 0~255（有符号模式下可将负背景至正前景全量程拉伸显示）。 |
| `MaxDistanceLimit` | 最大距离限制（0=不限） | `double` | 0 | [0, 10000] | Yes | 距离场数值截断上限（px，设为 0 表示不限制；大于 0 时超过该值的距离幅值将被截断为该上限）。 |
| `ValidateAnalyticAccuracy` | Validate Analytic Accuracy | `bool` | false | - | Yes | 是否对距离变换结果执行解析真值精度自检并附加误差诊断报告（用于计量标定验证，常规在线检测建议关闭）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待计算距离场的二值图或灰度/彩色图像（支持 8U/16U/32F 的 1/3/4 通道输入，自动转单通道灰度后按源值域比例阈值二值化为 CV_8UC1）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 距离可视化图 | `Image` | 经 Jet 伪彩色映射并标注最大距离点坐标与数值的 8 位 BGR 可视化图像。 |
| `DistanceMap` | 浮点距离图 | `Any` | 包装为 ImageWrapper 的单通道 32 位浮点（CV_32FC1）距离矩阵，有符号模式下背景为负值。 |
| `MaxDistance` | 最大距离 | `Float` | 距离场中的最大像素距离值（px，若设置了最大距离上限则为截断后的最大值）。 |
| `MaxLocation` | 最大距离位置 | `Point` | 距离场取得最大距离值的像素坐标（Position 值对象，含 X、Y 坐标，对应最大内切中心）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Verified support for CV_8U, CV_16U, and CV_32F grayscale, BGR, and BGRA images. | Explicit color-to-gray conversion (BGR/BGRA -> Gray) followed by nominal-domain proportional threshold comparison to CV_8UC1 binary mask. | Visualization Image output is always CV_8UC3; DistanceMap port emits CV_32FC1 ImageWrapper. | 8-bit [0..255] reference threshold mapped proportionally to source nominal range ([0..255] for 8U, [0..65535] for 16U, [0..1] or wide positive range for 32F). | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1 | 8U/16U/32F C1 thresholds directly via nominal-domain proportional threshold comparison to CV_8UC1; C3/C4 convert via BGR2GRAY/BGRA2GRAY first. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray; 8U [0..255], 16U [0..65535], and 32F ([0..1] or wide positive float range) map Threshold proportionally and emit a CV_8UC1 binary mask via strict greater-than comparison. | Visualization Image output is always CV_8UC3; DistanceMap output wraps a CV_32FC1 floating-point distance matrix. | 8-bit [0..255] reference threshold mapped proportionally to source depth nominal domain. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | 8U/16U/32F C1 thresholds directly via nominal-domain proportional threshold comparison to CV_8UC1; C3/C4 convert via BGR2GRAY/BGRA2GRAY first. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; 8U [0..255], 16U [0..65535], and 32F ([0..1] or wide positive float range) map Threshold proportionally and emit a CV_8UC1 binary mask via strict greater-than comparison. | Visualization Image output is always CV_8UC3; DistanceMap output wraps a CV_32FC1 floating-point distance matrix. | 8-bit [0..255] reference threshold mapped proportionally to source depth nominal domain. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | 8U/16U/32F C1 thresholds directly via nominal-domain proportional threshold comparison to CV_8UC1; C3/C4 convert via BGR2GRAY/BGRA2GRAY first. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; 8U [0..255], 16U [0..65535], and 32F ([0..1] or wide positive float range) map Threshold proportionally and emit a CV_8UC1 binary mask via strict greater-than comparison. | Visualization Image output is always CV_8UC3; DistanceMap output wraps a CV_32FC1 floating-point distance matrix. | 8-bit [0..255] reference threshold mapped proportionally to source depth nominal domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout; expected 1, 3, or 4 channels. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native OpenCV execution. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Unsupported bit depth for distance transform thresholding; expected CV_8U, CV_16U, or CV_32F. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native OpenCV execution. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`910491F715A5BB70F58F7F476E614B0B510FE02E63FC295E564D86CCFF35388B`
- `type:ClearVision.Product.Infrastructure.Operators.DistanceTransformCore`
- `type:ClearVision.Product.Infrastructure.Operators.DistanceTransformImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `AccuracyReport` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `EffectiveMaskSize` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `HasZeroReference` | `Boolean` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `ImageHeight` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `ImageWidth` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `InputBitDepth` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `IsSigned` | `Boolean` | 源码顶层输出字典初始化中可见字段。 |
| `MaskOccupancy` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `MeanDistance` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `MinDistance` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `ProcessingTimeMs` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `ThresholdUsed` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H) |
| 典型耗时 (Typical Latency) | 尚无独立黄金基准实测数据；已由距离变换单元测试覆盖（1080p 图像通常 2~6 ms） |
| 内存特征 (Memory Profile) | O(W*H) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 8 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：需要求解二值掩膜最大内切圆半径、骨架中心候选点或距离场伪彩热力图的区域形态分析。
- 适合 (Suitable)：阈值稳定分离目标后的前景正距离与背景负距离有符号距离场（SDF）测量。
- 不适合 (Not Suitable)：无法通过单一全局阈值稳定二值化的复杂灰度纹理图像。
- 不适合 (Not Suitable)：对延迟极其敏感且需开启有符号距离（需执行两次全图距离变换与矩阵相减）的超高帧率流水线。

## 已知限制 / Known Limitations
1. 距离计算前会先按 Threshold 与 Invert 二值化输入图像，分割偏差会直接传递至距离场极值。
2. MaskSize 仅支持标准 3×3 或 5×5 Chamfer 扫描掩膜；全前景无背景零像素掩膜无图内零参考点，按图像画幅度量上限有界封顶输出。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
