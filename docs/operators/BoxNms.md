# 候选框抑制 / BoxNms

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `BoxNmsOperator` |
| 枚举值 (Enum) | `OperatorType.BoxNms` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `DataProcessing` |
| 分类 (Category) | 数据处理 |
| 分类顺序 (CategoryOrder) | 11 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:DataProcessing`, `分类显示:数据处理`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于对检测框执行非极大值抑制。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `双精度贪心非极大值抑制与安全视口可视化（Double-Precision Greedy NMS）` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：严格按 CultureInfo.InvariantCulture 与有限值门禁校验参数与多格式检测列表（拒绝 null 项、NaN/±Infinity 及负宽高，零面积退化框前置隔离并计入 Diagnostics）；全程在 IEEE-754 double 域采用局部偏移一维交集与防溢出并集计算 IoU，按类别（Trim + OrdinalIgnoreCase）或跨类别（ClassAgnostic）依八级全序确定性规则执行贪心抑制（IoU > IouThreshold）与 MaxDetections 截断；可选 SourceImage/Image 经统一 28 变体契约准入转为 CV_8UC3 画布，并在 [-16384, 16384] 视口裁剪后以四边线段安全绘制。
- 先校验必填输入：`Detections`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Image`、`SourceImage`。
- 参数解析覆盖 5 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `BoxNmsCore（TryParseParameters / TryExecute / ComputeIoU / BuildOverlayPlan）+ OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas + OpenCvSharp 安全线段标注`
- `Cv2.CheckRange`
- `Cv2.Line`
- `Cv2.PutText`
- `OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `IouThreshold` | IoU阈值 | `double` | 0.45 | [0.1, 1] | Yes | 交并比（IoU）抑制阈值（0.1~1.0）；低分框与已保留框的双精度 IoU 严格大于该值时被抑制。 |
| `ScoreThreshold` | 分数阈值 | `double` | 0.25 | [0, 1] | Yes | 预筛选最低置信度阈值（0.0~1.0），低于此分数的候选框在执行 NMS 前直接剔除。 |
| `MaxDetections` | 最大检测数 | `int` | 100 | [1, 1000] | Yes | 允许保留的最大检测框总数（1~1000），超出部分按确定性置信度次序截断并归入被抑制列表。 |
| `ShowSuppressed` | 显示被抑制框 | `bool` | true | - | Yes | 在输出可视化图像时是否同时以红色细框绘制被抑制的候选框（标记前缀 S）。 |
| `ClassAgnostic` | 跨类别抑制 | `bool` | false | - | Yes | 是否忽略类别标签跨所有类别统一执行贪心 IoU 抑制；默认 false（仅在归一化相同 Label 组内抑制）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Detections` | 检测结果 | `DetectionList` | Yes | 待执行非极大值抑制的检测框集合，支持 DetectionList、DetectionResult 序列、字典列表或 JSON 检测数组。 |
| `Image` | 输入图像 | `Image` | No | 可选备用可视化底图（支持 CV_8U/CV_16U/CV_32F 的 1/3/4 通道图像）；当未提供 SourceImage 时在此图像转换后的 CV_8UC3 画布上绘制保留框与被抑制框。 |
| `SourceImage` | 原始图像 | `Image` | No | 优先使用的洁净原始底图（支持 CV_8U/CV_16U/CV_32F 的 1/3/4 通道图像），避免在上游已绘制过标注的图像上重复叠画。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Detections` | 保留检测框 | `DetectionList` | 经 IoU 抑制与最大数量截断后最终保留的检测框列表。 |
| `Image` | 结果图像 | `Image` | 绘制了保留框（绿色 K）及可选被抑制框（红色 S）的 CV_8UC3 可视化图像；无输入图时不生成该输出。 |
| `Count` | 保留数量 | `Integer` | 最终保留输出的检测框数量。 |
| `InputCount` | 输入数量 | `Integer` | 进入算子时的原始输入检测框总数量（含零面积退化框与低于分数阈值的框）。 |
| `SuppressedCount` | 抑制数量 | `Integer` | 因 IoU 严格大于阈值或超出 MaxDetections 截断而被抑制的候选框总数。 |
| `SuppressedDetections` | 被抑制检测框 | `DetectionList` | 被 IoU 抑制或超出最大数量截断的检测框集合（不含低于 ScoreThreshold 的预筛框与零面积退化框）。 |
| `Diagnostics` | 诊断信息 | `Any` | 包含输入数、退化隔离数、低分过滤数、候选数、保留数、IoU 抑制数、截断抑制数及生效阈值快照的诊断字典。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `ClassAgnostic` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `BOX_NMS_CLASS_AGNOSTIC_OPTIONAL` |
| `ShowSuppressed` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `BOX_NMS_SHOW_SUPPRESSED_OPTIONAL` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Exact support is declared for optional CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) visualization background images. | CV_8UC3 clones directly; CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to single-channel grayscale and apply per-frame affine intensity range scaling to [0, 255] before GRAY2BGR canvas conversion via OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas. | Optional visualization Image output is always CV_8UC3; NMS suppression runs purely on double-precision bounding-box coordinates independent of image depth. | Bounding-box IoU and area ordering execute in IEEE-754 double precision; optional visualization canvas maps source intensity domain affinely to 8-bit BGR (constant frames map to 0). | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `SourceImage` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Exact support is declared for optional CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) visualization background images. | CV_8UC3 clones directly; CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to single-channel grayscale and apply per-frame affine intensity range scaling to [0, 255] before GRAY2BGR canvas conversion via OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas. | Optional visualization Image output is always CV_8UC3; NMS suppression runs purely on double-precision bounding-box coordinates independent of image depth. | Bounding-box IoU and area ordering execute in IEEE-754 double precision; optional visualization canvas maps source intensity domain affinely to 8-bit BGR (constant frames map to 0). | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Signed integer and 64-bit floating-point bit depths are outside the verified visualization canvas contract for BoxNms. | `Rejected` | `VerifiedRejection` | None | No output; rejected before NMS overlay rendering. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout; BoxNms visualization requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA. | `Rejected` | `VerifiedRejection` | None | No output; rejected before NMS overlay rendering. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3 | Verified optional CV_8U, CV_16U, and CV_32F 1/3/4-channel visualization background input for BoxNms overlay rendering. | `Allowed` | `VerifiedSupport` | CV_8UC3 background image is cloned directly as the 8-bit BGR overlay canvas. | Optional visualization Image output is always CV_8UC3 with viewport-clipped detection boxes. | NMS suppression uses IEEE-754 double-precision box coordinates; visualization canvas maps source intensity range affinely to 8-bit BGR. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | Verified optional CV_8U, CV_16U, and CV_32F 1/3/4-channel visualization background input for BoxNms overlay rendering. | `Allowed` | `VerifiedConversion` | CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to single-channel grayscale and apply per-frame affine intensity range scaling to [0, 255] before GRAY2BGR conversion. | Optional visualization Image output is always CV_8UC3 with viewport-clipped detection boxes. | NMS suppression uses IEEE-754 double-precision box coordinates; visualization canvas maps source intensity range affinely to 8-bit BGR. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | Verified optional CV_8U, CV_16U, and CV_32F 1/3/4-channel visualization background input for BoxNms overlay rendering. | `Allowed` | `VerifiedConversion` | CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to single-channel grayscale and apply per-frame affine intensity range scaling to [0, 255] before GRAY2BGR conversion. | Optional visualization Image output is always CV_8UC3 with viewport-clipped detection boxes. | NMS suppression uses IEEE-754 double-precision box coordinates; visualization canvas maps source intensity range affinely to 8-bit BGR. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `SourceImage` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Signed integer and 64-bit floating-point bit depths are outside the verified visualization canvas contract for BoxNms. | `Rejected` | `VerifiedRejection` | None | No output; rejected before NMS overlay rendering. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `SourceImage` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout; BoxNms visualization requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA. | `Rejected` | `VerifiedRejection` | None | No output; rejected before NMS overlay rendering. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `SourceImage` | Default | CV_8UC3 | Verified optional CV_8U, CV_16U, and CV_32F 1/3/4-channel visualization background input for BoxNms overlay rendering. | `Allowed` | `VerifiedSupport` | CV_8UC3 background image is cloned directly as the 8-bit BGR overlay canvas. | Optional visualization Image output is always CV_8UC3 with viewport-clipped detection boxes. | NMS suppression uses IEEE-754 double-precision box coordinates; visualization canvas maps source intensity range affinely to 8-bit BGR. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `SourceImage` | Default | CV_8UC1, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | Verified optional CV_8U, CV_16U, and CV_32F 1/3/4-channel visualization background input for BoxNms overlay rendering. | `Allowed` | `VerifiedConversion` | CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to single-channel grayscale and apply per-frame affine intensity range scaling to [0, 255] before GRAY2BGR conversion. | Optional visualization Image output is always CV_8UC3 with viewport-clipped detection boxes. | NMS suppression uses IEEE-754 double-precision box coordinates; visualization canvas maps source intensity range affinely to 8-bit BGR. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `SourceImage` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | Verified optional CV_8U, CV_16U, and CV_32F 1/3/4-channel visualization background input for BoxNms overlay rendering. | `Allowed` | `VerifiedConversion` | CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to single-channel grayscale and apply per-frame affine intensity range scaling to [0, 255] before GRAY2BGR conversion. | Optional visualization Image output is always CV_8UC3 with viewport-clipped detection boxes. | NMS suppression uses IEEE-754 double-precision box coordinates; visualization canvas maps source intensity range affinely to 8-bit BGR. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`9A4253B4D497B0EBC204CABCE3A01549A52246739E3C403A4C03C653247138F8`
- `type:ClearVision.Product.Infrastructure.Operators.BoxNmsCore`
- `type:ClearVision.Product.Infrastructure.Operators.BoxNmsImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(M log M + M^2)，M 为通过零面积隔离与 ScoreThreshold 后的有效候选框数 |
| 典型耗时 (Typical Latency) | 纯数据 < 0.3 ms；含 1080p 图像画布转换与裁剪标注约 1~4 ms |
| 内存特征 (Memory Profile) | O(N)，含图像输出时额外生成一帧 CV_8UC3 可视化画布 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 3 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：深度学习目标检测或多尺度滑动窗口输出重叠候选框的双精度后处理去重（支持同类别分组或跨类别统一抑制）。
- 适合 (Suitable)：大视场拼接超大坐标检测框去重，以及在 CV_8U/CV_16U/CV_32F（1/3/4 通道）洁净原图上安全对比绘制保留框与被抑制框的调试审计场景。
- 不适合 (Not Suitable)：旋转边界框（OBB）或任意多边形实例分割掩码的几何交并比抑制。

## 已知限制 / Known Limitations
1. 低于 ScoreThreshold 的框与零面积退化框（Width == 0 或 Height == 0）在预筛选阶段隔离，不计入 SuppressedDetections 与 SuppressedCount，但完整记录于 Diagnostics 诊断计数中。
2. 超出 MaxDetections 上限被截断的高分保留框会归入 SuppressedDetections 列表并计入 SuppressedCount 与 MaxDetectionsTrimmedCount。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-24 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
