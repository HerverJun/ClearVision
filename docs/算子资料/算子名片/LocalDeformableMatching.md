# 局部可变形匹配 / LocalDeformableMatching

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `LocalDeformableMatchingOperator` |
| 枚举值 (Enum) | `OperatorType.LocalDeformableMatching` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `MatchingAndLocalization` |
| 分类 (Category) | 匹配与定位 |
| 分类顺序 (CategoryOrder) | 5 |
| 版本 (Version) | `1.2.0` |
| 生命周期 (Lifecycle) | 实验 `Experimental` |
| 生命周期说明 (Lifecycle Note) | TPS 局部形变与多候选搜索为实验能力，尚需目标域数据验证鲁棒性和性能。 |
| 默认隐藏 (Default Hidden) | No |
| AI 默认推荐 (Default AI Recommendation) | Yes |
| AI 必须披露状态 (Requires Disclosure) | Yes |
| Execution | `Implemented` |
| AlgorithmQuality | `Unknown` |
| ProductionReadiness | `Experimental` |
| FieldValidation | `NotValidated` |
| Quality Evidence Refs |  |
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Experimental`, `分类:MatchingAndLocalization`, `分类显示:匹配与定位`, `生命周期:Experimental`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于实验性局部可变形匹配，基于移动最小二乘形变估计，并提供刚性匹配校验回退。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `由粗到精局部可变形匹配` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：先通过归一化相关生成候选窗口，再在多级图像金字塔上由粗到精执行 ORB 特征匹配与初始刚性单应性估计，随后用移动最小二乘（MLS）迭代优化控制网格局部形变、校验遮挡率与形变幅度上限，并对通过验证的多目标应用 IoU 非极大值抑制。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Template`。
- 参数解析覆盖 15 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `归一化模板候选窗口 -> ORB 金字塔特征配准 -> 单应性种子估计 -> MLS 控制网格局部形变 -> 遮挡与形变量校验 -> NMS (OpenCvSharp)`
- `Cv2.PerspectiveTransform`
- `Cv2.MatchTemplate`
- `Cv2.MinMaxLoc`
- `Cv2.PyrDown`
- `Cv2.Absdiff`
- `Cv2.Threshold`
- `Cv2.BitwiseAnd`
- `Cv2.BitwiseNot`
- `Cv2.CountNonZero`
- `Cv2.BoundingRect`
- `Cv2.ImRead`
- `Cv2.PutText`
- `Cv2.Line`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `TemplatePath` | 模板图像路径 | `file` | "" | - | Yes | 离线模板图像文件路径；未连接 Template 输入端口时加载并缓存最多 10 项模板金字塔。 |
| `PyramidLevels` | 金字塔层级 | `int` | 3 | [1, 6] | Yes | 由粗到精特征配准与形变迭代的图像金字塔总层数（1~6 层）。 |
| `TPSGridSize` | Control Grid Size | `int` | 4 | [2, 8] | Yes | 局部形变控制网格单边划分维度（2~8，生成 N×N 均匀控制点网格）。 |
| `TPSLambda` | MLS Smoothing (Legacy TPSLambda) | `double` | 0.01 | [0.001, 1] | Yes | 移动最小二乘（MLS）形变平滑正则系数（0.001~1.0），越大形变场越刚性平滑。 |
| `MaxDeformation` | 最大形变（px） | `double` | 20 | [5, 100] | Yes | 控制点允许偏离刚性基准位置的最大局部形变位移上限（5.0~100.0 px）。 |
| `OcclusionThreshold` | 遮挡阈值 | `double` | 0.3 | [0.1, 0.9] | Yes | 允许目标区域被遮挡的最大像素面积占比阈值（0.1~0.9），超出则判定校验失败。 |
| `MinMatchScore` | 最小匹配分数 | `double` | 0.6 | [0, 1] | Yes | 接受形变匹配结果为有效目标的最低综合相似度得分阈值（0.0~1.0）。 |
| `EnableFallback` | 启用刚性回退 | `bool` | false | - | Yes | 当局部形变迭代未通过校验时，是否允许回退采用通过验证的刚性单应性匹配结果。 |
| `MaxIterations` | 最大细化迭代次数 | `int` | 5 | [1, 20] | Yes | 每个金字塔层级上执行 MLS 控制网格形变优化的最大迭代次数（1~20）。 |
| `ConvergenceThreshold` | 收敛阈值 | `double` | 0.5 | [0.1, 5] | Yes | 相邻两次迭代平均灰度残差变化量小于该阈值（0.1~5.0）时提前判定形变收敛。 |
| `MaxMatches` | 最大匹配数量 | `int` | 5 | [1, 20] | Yes | 单帧最多输出的有效可变形匹配目标数量上限（1~20）。 |
| `CandidateThreshold` | 候选种子阈值 | `double` | 0.65 | [0.1, 1] | Yes | 初筛阶段归一化相关系数生成候选搜索窗口的种子分数阈值（0.1~1.0）。 |
| `EnableNms` | 启用NMS | `bool` | true | - | Yes | 是否对多个通过校验的候选目标包围框执行非极大值抑制以消除重叠检出。 |
| `NmsThreshold` | NMS IoU阈值 | `double` | 0.35 | [0, 1] | Yes | 启用 NMS 时抑制重叠候选目标的交并比（IoU）阈值（0.0~1.0）。 |
| `ParallelCandidates` | 并行候选评估 | `bool` | true | - | Yes | 是否启用多线程并行评估多个候选窗口的金字塔特征与局部形变。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 搜索图像 | `Image` | Yes | 待检索的场景图像，支持灰度图或彩色图。 |
| `Template` | 模板图像 | `Image` | No | 可选在线模板图像；连接后优先于 TemplatePath 参数实时构建多尺度模板金字塔。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 绘制了最优目标控制点形变网格、所有检出目标投影四边形及分数/遮挡率/形变量文本的可视化图像。 |
| `MatchResult` | 最优匹配结果 | `Any` | 得分最高目标的结构化匹配字典，包含 Score、Position、Corners、OcclusionRate、DeformationMagnitude 等字段。 |
| `Matches` | 匹配列表 | `Any` | 经阈值校验与可选 NMS 保留的全部目标匹配字典列表（按 Score 降序排列）。 |
| `MatchCount` | 匹配数量 | `Integer` | 通过形变与遮挡校验并最终保留的有效匹配目标个数。 |
| `DeformationField` | 形变场 | `Any` | 最优匹配目标的控制网格形变场字典，包含网格尺寸、原始控制点、形变后控制点及位移矢量信息。 |
| `OcclusionMask` | 遮挡掩膜 | `Image` | 最优匹配目标形变配准后残差超过遮挡像素阈值区域的单通道二值遮挡掩膜图像。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `NmsThreshold` | metadata; - | visible: -; hidden: ALL(EnableNms != true) | enabled: -; disabled: ALL(EnableNms != true) | ALL(EnableNms != true) | - | - | `LOCAL_DEFORMABLE_NMS_ONLY_WHEN_ENABLED` |
| `TemplatePath` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | template_resource | Template | `LOCAL_DEFORMABLE_TEMPLATE_FROM_PORT_OR_FILE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Verified support for 8U, 16U, and finite 32F grayscale, BGR, and BGRA inputs. | Explicit color-to-gray conversion and per-image affine range scaling to CV_8UC1 prior to feature extraction and template matching. | Visualization Image output is CV_8UC3; OcclusionMask output is CV_8UC1. | 8-bit 0..255 working intensity domain. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `Template` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Verified support for 8U, 16U, and finite 32F grayscale, BGR, and BGRA inputs. | Explicit color-to-gray conversion and per-image affine range scaling to CV_8UC1 prior to feature extraction and template matching. | Visualization Image output is CV_8UC3; OcclusionMask output is CV_8UC1. | 8-bit 0..255 working intensity domain. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | Finite 32-bit floating-point grayscale, BGR, or BGRA input is converted to 8-bit working grayscale before ORB/MLS matching. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; non-8U gray -> explicit affine range quantization to CV_8UC1 prior to ORB/template/MLS matching. | Visualization output Image is CV_8UC3; OcclusionMask output remains CV_8UC1. | 8-bit 0..255 working intensity domain for feature extraction and occlusion scoring. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_8UC1 | ORB/template/MLS paths support 8U/16U grayscale, BGR, and BGRA inputs via explicit conversion to CV_8UC1. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray; non-8U gray -> explicit affine range quantization to CV_8UC1 prior to ORB/template/MLS matching. | Visualization output Image is CV_8UC3; OcclusionMask output remains CV_8UC1. | 8-bit 0..255 working intensity domain for feature extraction and occlusion scoring. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | ORB/template/MLS paths support 8U/16U grayscale, BGR, and BGRA inputs via explicit conversion to CV_8UC1. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; non-8U gray -> explicit affine range quantization to CV_8UC1 prior to ORB/template/MLS matching. | Visualization output Image is CV_8UC3; OcclusionMask output remains CV_8UC1. | 8-bit 0..255 working intensity domain for feature extraction and occlusion scoring. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout for local deformable matching. | `Rejected` | `VerifiedRejection` | None | No output; rejected prior to native image processing. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Unsupported bit depth for local deformable matching. | `Rejected` | `VerifiedRejection` | None | No output; rejected prior to native image processing. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | Finite 32-bit floating-point grayscale, BGR, or BGRA input is converted to 8-bit working grayscale before ORB/MLS matching. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; non-8U gray -> explicit affine range quantization to CV_8UC1 prior to ORB/template/MLS matching. | Visualization output Image is CV_8UC3; OcclusionMask output remains CV_8UC1. | 8-bit 0..255 working intensity domain for feature extraction and occlusion scoring. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_8UC1 | ORB/template/MLS paths support 8U/16U grayscale, BGR, and BGRA inputs via explicit conversion to CV_8UC1. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray; non-8U gray -> explicit affine range quantization to CV_8UC1 prior to ORB/template/MLS matching. | Visualization output Image is CV_8UC3; OcclusionMask output remains CV_8UC1. | 8-bit 0..255 working intensity domain for feature extraction and occlusion scoring. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | ORB/template/MLS paths support 8U/16U grayscale, BGR, and BGRA inputs via explicit conversion to CV_8UC1. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; non-8U gray -> explicit affine range quantization to CV_8UC1 prior to ORB/template/MLS matching. | Visualization output Image is CV_8UC3; OcclusionMask output remains CV_8UC1. | 8-bit 0..255 working intensity domain for feature extraction and occlusion scoring. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout for local deformable matching. | `Rejected` | `VerifiedRejection` | None | No output; rejected prior to native image processing. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Unsupported bit depth for local deformable matching. | `Rejected` | `VerifiedRejection` | None | No output; rejected prior to native image processing. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`1482BE6C54B6D5DCF89BDA03D05BDE6A13EF81CE89970B681D6BC681979A901F`
- `type:ClearVision.Product.Infrastructure.Operators.HomographyVerificationHelper`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.LocalDeformableMatchingCore`
- `type:ClearVision.Product.Infrastructure.Operators.LocalDeformableMatchingExactImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.LocalDeformableMovingLeastSquaresHelper`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `ControlPoints` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `DeformationMagnitude` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `DeformationModel` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `FailureReason` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `InlierCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `InlierRatio` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `IsMatch` | `Boolean` | 源码顶层输出字典初始化中可见字段。 |
| `LegacyParameterCompatibility` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Message` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `Method` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `OcclusionRate` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `OriginalFailureReason` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `ProcessingTimeMs` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Score` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `VerificationPassed` | `Boolean` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(C*L*(F+M) + C*G*I*P)，其中 C 为候选窗口数，L 为金字塔层数，F/M 为特征与匹配数，G 为网格点数，I 为迭代次数，P 为窗口像素数 |
| 典型耗时 (Typical Latency) | 暂无独立 Golden 基准数据；已由局部可变形匹配算子回归单测覆盖 |
| 内存特征 (Memory Profile) | O(W*H + C*G + F)，另加容量上限为 10 的静态模板金字塔缓存 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 8 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：可能发生局部非刚性形变、轻微局部遮挡或多实例共存的富纹理柔性目标（如软包标签、织物、印刷品）。
- 适合 (Suitable)：除匹配分数外还需输出形变矢量场、遮挡掩膜与刚性回退诊断信息的检测流程。
- 不适合 (Not Suitable)：ORB 角点与纹理支撑不足的纯色或弱纹理模板。
- 不适合 (Not Suitable)：未限制候选数量、金字塔层数与控制网格密度的高帧率严苛实时产线。

## 已知限制 / Known Limitations
1. 底层采用移动最小二乘（MLS）相似形变模型，沿用 TPSGridSize / TPSLambda 参数名仅作历史兼容。
2. 候选种子生成依赖归一化模板匹配，强重复背景场景建议收紧 ROI 或提高 CandidateThreshold。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
6. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.2.0 | 2026-12-26 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
