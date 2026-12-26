# 候选框筛选 / BoundingBoxFilter

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `BoundingBoxFilterOperator` |
| 枚举值 (Enum) | `OperatorType.BoxFilter` |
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
该算子用于按面积、类别、区域或分数过滤检测结果。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `检测边界框多维条件过滤与安全视口叠加可视化` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：严格按 CultureInfo.InvariantCulture 与有限值门禁校验参数与多格式检测列表（拒绝重复参数、null 项、NaN/±Infinity 及负宽高）；面积采用双精度乘法防溢出；按活跃 FilterMode 物理隔离专属参数后执行面积区间、类别集合（空留白保留全部）、中心点半开区间矩形落入或置信度阈值筛选并叠加 MinScore 后置门限；可选 Image 经 28 变体契约准入转为 CV_8UC3 画布并在 [-16384, 16384] 安全视口裁剪后绘制。
- 先校验必填输入：`Detections`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Image`。
- 参数解析覆盖 9 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `BoundingBoxFilterCore（TryParseParameters / TryEvaluate / BuildVisualizationDetections / TryClipRectToSafeViewport）+ OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas + OpenCvSharp.Cv2.Rectangle / Cv2.PutText`
- `Cv2.Rectangle`
- `Cv2.PutText`
- `Cv2.CheckRange`
- `OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `FilterMode` | 过滤模式 | `enum` | Area | Area/按面积；Class/按类别；Region/按区域；Score/按分数 | Yes | 主筛选维度：按框像素面积区间、目标类别白名单、中心点所在矩形区域或置信度分数过滤。 |
| `MinArea` | 最小面积 | `int` | 0 | >= 0 | Yes | Area 模式下的最小包围盒面积阈值（平方像素，含边界），需小于等于 MaxArea。 |
| `MaxArea` | 最大面积 | `int` | 9999999 | >= 0 | Yes | Area 模式下的最大包围盒面积阈值（平方像素，含边界），需大于等于 MinArea。 |
| `TargetClasses` | 目标类别 | `string` | "" | - | No | Class 模式下允许保留的目标类别名称列表，多个类别以英文逗号分隔（忽略大小写）；留空则保留全部类别。 |
| `MinScore` | 最小分数 | `double` | 0 | [0, 1] | Yes | 最低置信度阈值（0.0~1.0）；在 Score 模式作为主条件，在其他模式下大于 0 时也会作为后置附加过滤条件生效。 |
| `RegionX` | 区域X | `int` | 0 | - | Yes | Region 模式下有效筛选矩形左上角 X 坐标（像素），仅保留中心点落入该矩形的候选框。 |
| `RegionY` | 区域Y | `int` | 0 | - | Yes | Region 模式下有效筛选矩形左上角 Y 坐标（像素），仅保留中心点落入该矩形的候选框。 |
| `RegionW` | 区域宽度 | `int` | 0 | - | Yes | Region 模式下有效筛选矩形宽度（像素，右边界开区间）；小于等于 0 时输出空结果。 |
| `RegionH` | 区域高度 | `int` | 0 | - | Yes | Region 模式下有效筛选矩形高度（像素，下边界开区间）；小于等于 0 时输出空结果。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Detections` | 检测结果 | `DetectionList` | Yes | 待筛选的候选框列表，支持 DetectionList、DetectionResult 序列、单个 DetectionResult 或含 X/Y/Width/Height 键的字典集合。 |
| `Image` | 输入图像 | `Image` | No | 可选底图（支持 CV_8U/CV_16U/CV_32F 的 1/3/4 通道图像）；提供非空图像时将在转换后的 CV_8UC3 画布上叠加绘制输入框（IN）、区域框与保留框（KEEP）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Detections` | 筛选结果 | `DetectionList` | 满足当前过滤模式及最低分数门限的保留检测框列表（DetectionList）。 |
| `Image` | 结果图像 | `Image` | 叠加了筛选前后候选框与区域边框的 CV_8UC3 可视化图像；未提供输入图像时不包含该输出键。 |
| `Count` | 保留数量 | `Integer` | 通过筛选条件保留下来的检测框总数量。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `MaxArea` | metadata; - | visible: -; hidden: ALL(FilterMode != Area) | enabled: -; disabled: ALL(FilterMode != Area) | ALL(FilterMode != Area) | - | - | `BOX_FILTER_AREA_MODE_ONLY` |
| `MinArea` | metadata; - | visible: -; hidden: ALL(FilterMode != Area) | enabled: -; disabled: ALL(FilterMode != Area) | ALL(FilterMode != Area) | - | - | `BOX_FILTER_AREA_MODE_ONLY` |
| `RegionH` | metadata; - | visible: -; hidden: ALL(FilterMode != Region) | enabled: -; disabled: ALL(FilterMode != Region) | ALL(FilterMode != Region) | - | - | `BOX_FILTER_REGION_MODE_ONLY` |
| `RegionW` | metadata; - | visible: -; hidden: ALL(FilterMode != Region) | enabled: -; disabled: ALL(FilterMode != Region) | ALL(FilterMode != Region) | - | - | `BOX_FILTER_REGION_MODE_ONLY` |
| `RegionX` | metadata; - | visible: -; hidden: ALL(FilterMode != Region) | enabled: -; disabled: ALL(FilterMode != Region) | ALL(FilterMode != Region) | - | - | `BOX_FILTER_REGION_MODE_ONLY` |
| `RegionY` | metadata; - | visible: -; hidden: ALL(FilterMode != Region) | enabled: -; disabled: ALL(FilterMode != Region) | ALL(FilterMode != Region) | - | - | `BOX_FILTER_REGION_MODE_ONLY` |
| `TargetClasses` | optional; - | visible: -; hidden: ALL(FilterMode != Class) | enabled: -; disabled: ALL(FilterMode != Class) | ALL(FilterMode != Class) | - | - | `BOX_FILTER_CLASS_MODE_ONLY` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Exact support is declared for optional CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) visualization background images. | CV_8UC3 clones directly; CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to single-channel grayscale and apply per-frame affine intensity range scaling to [0, 255] before GRAY2BGR canvas conversion via OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas. | Optional visualization Image output is always CV_8UC3; bounding-box filtering runs purely on managed coordinates independent of image depth. | Bounding-box area and region center checks execute in IEEE-754 double precision; optional visualization canvas maps source intensity domain affinely to 8-bit BGR (constant frames map to 0). | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Signed integer and 64-bit floating-point bit depths are outside the verified visualization canvas contract for BoundingBoxFilter. | `Rejected` | `VerifiedRejection` | None | No output; rejected before BoundingBoxFilter overlay rendering. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout; BoundingBoxFilter visualization requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA. | `Rejected` | `VerifiedRejection` | None | No output; rejected before BoundingBoxFilter overlay rendering. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3 | Verified optional CV_8U, CV_16U, and CV_32F 1/3/4-channel visualization background input for BoundingBoxFilter overlay rendering. | `Allowed` | `VerifiedSupport` | CV_8UC3 background image is cloned directly as the 8-bit BGR overlay canvas. | Optional visualization Image output is always CV_8UC3 with viewport-clipped detection boxes and ROI rectangle. | Box filtering uses IEEE-754 double precision; visualization canvas maps source intensity range affinely to 8-bit BGR. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | Verified optional CV_8U, CV_16U, and CV_32F 1/3/4-channel visualization background input for BoundingBoxFilter overlay rendering. | `Allowed` | `VerifiedConversion` | CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to single-channel grayscale and apply per-frame affine intensity range scaling to [0, 255] before GRAY2BGR conversion. | Optional visualization Image output is always CV_8UC3 with viewport-clipped detection boxes and ROI rectangle. | Box filtering uses IEEE-754 double precision; visualization canvas maps source intensity range affinely to 8-bit BGR. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | Verified optional CV_8U, CV_16U, and CV_32F 1/3/4-channel visualization background input for BoundingBoxFilter overlay rendering. | `Allowed` | `VerifiedConversion` | CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to single-channel grayscale and apply per-frame affine intensity range scaling to [0, 255] before GRAY2BGR conversion. | Optional visualization Image output is always CV_8UC3 with viewport-clipped detection boxes and ROI rectangle. | Box filtering uses IEEE-754 double precision; visualization canvas maps source intensity range affinely to 8-bit BGR. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`003F87D723A1D333F2591222D6568F0865740EB35BC393A1EAC4BAE1AE10ED43`
- `type:ClearVision.Product.Infrastructure.Operators.BoundingBoxFilterCore`
- `type:ClearVision.Product.Infrastructure.Operators.BoundingBoxFilterImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `ReceivedCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `ReceivedVisualizationCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `VisualizationCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(N) 过滤；启用图像可视化去重时最坏 O(N^2) |
| 典型耗时 (Typical Latency) | 纯数据 < 0.3 ms；含图像绘制约 1~4 ms |
| 内存特征 (Memory Profile) | O(N)，含图像输出时额外克隆一帧 CV_8UC3 图像内存 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 4 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：在目标检测后剔除面积过大过小的噪点框或非关注类别。
- 适合 (Suitable)：限定矩形有效检测区域（按框中心点落入判定）并过滤低置信度候选框。
- 不适合 (Not Suitable)：消除同类别高重叠冗余框（应使用候选框抑制 BoxNms 算子）。
- 不适合 (Not Suitable)：任意多边形或旋转矩形区域的精确几何裁剪。

## 已知限制 / Known Limitations
1. Region 模式在 RegionW<=0 或 RegionH<=0 时将视作无效空区域并过滤掉所有候选框。
2. 可视化图层内部会对置信度 >= max(MinScore, 0.25) 的框做 IoU>0.45 简化抽稀显示，不影响 Detections 实际数据输出。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-26 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
