# 形态学操作 / MorphologicalOperation

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `MorphologicalOperationOperator` |
| 枚举值 (Enum) | `OperatorType.MorphologicalOperation` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `SegmentationAndRegion` |
| 分类 (Category) | 分割与区域 |
| 分类顺序 (CategoryOrder) | 3 |
| 版本 (Version) | `1.0.0` |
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
该算子用于支持腐蚀、膨胀、开运算、闭运算、梯度、顶帽、黑帽等形态学操作。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多模式灰阶与二值图像形态学变换` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：前置按 InvariantCulture 严格校验 7 种标准形态学运算、3 种结构元素形状、各向异性核宽高、迭代次数及双轴锚点边界（拒绝单轴 -1 与越界锚点），并对 CV_32F 输入/输出执行前后端有限值门禁（拦截 NaN/±Infinity 输入与梯度/顶帽/黑帽极端浮点相减上溢），调用 OpenCV MorphologyEx 对 8U/16U/32F 的 1/3/4 通道图像逐通道保位深执行形态学滤波。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 7 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `MorphologicalOperationCore.TryResolveParameters -> Cv2.CheckRange -> MorphologyExecutionHelper.Execute -> Cv2.GetStructuringElement -> Cv2.MorphologyEx`
- `Cv2.CheckRange`
- `Cv2.GetStructuringElement`
- `Cv2.MorphologyEx`
- `MorphologyExecutionHelper.Execute`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Operation` | 操作 | `enum` | Close | Erode/腐蚀；Dilate/膨胀；Open/开运算；Close/闭运算；Gradient/形态学梯度；TopHat/顶帽；BlackHat/黑帽 | Yes | 形态学运算类型：开运算消除细小亮噪点，闭运算弥合暗孔洞与断裂，顶帽/黑帽提取局部亮/暗细节。 |
| `KernelShape` | 核形状 | `enum` | Rect | Rect/矩形；Cross/十字形；Ellipse/椭圆形 | Yes | 结构元素几何形状：矩形具有强方向性，椭圆形接近各向同性适合平滑圆弧轮廓，十字形仅连接四邻域。 |
| `KernelWidth` | 核宽度 | `int` | 3 | [1, 51] | Yes | 结构元素的水平宽度（1~51 px），针对横向纹理或裂纹连接可单独增大宽度。 |
| `KernelHeight` | 核高度 | `int` | 3 | [1, 51] | Yes | 结构元素的垂直高度（1~51 px），可与宽度独立配置以构建各向异性长条形结构元素。 |
| `Iterations` | 迭代次数 | `int` | 1 | [1, 10] | Yes | 基础形态学操作的连续重复迭代次数（1~10 次），多次小核迭代可近似更大感受野。 |
| `AnchorX` | 锚点X | `int` | -1 | - | Yes | 结构元素锚点水平坐标（px，须与 AnchorY 同时为 -1 表示几何中心，或同时为 [0, KernelWidth - 1] 范围内的非负整数）。 |
| `AnchorY` | 锚点Y | `int` | -1 | - | Yes | 结构元素锚点垂直坐标（px，须与 AnchorX 同时为 -1 表示几何中心，或同时为 [0, KernelHeight - 1] 范围内的非负整数；单轴 -1 或越界锚点将被前置拒绝）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待处理的二值图、灰度图或多通道彩色图像（支持 CV_8U、CV_16U、CV_32F 的 1/3/4 通道图像，逐通道独立保位深执行形态学滤波）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 输出图像 | `Image` | 经指定结构元素与形态学运算处理后的结果图像，通道数与位深同输入。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `AnchorX` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `MORPHOLOGICAL_OPERATION_ANCHOR_X` |
| `AnchorY` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `MORPHOLOGICAL_OPERATION_ANCHOR_Y` |
| `Iterations` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `MORPHOLOGICAL_OPERATION_ITERATIONS` |
| `KernelHeight` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `MORPHOLOGICAL_OPERATION_KERNEL_HEIGHT` |
| `KernelShape` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `MORPHOLOGICAL_OPERATION_KERNEL_SHAPE` |
| `KernelWidth` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `MORPHOLOGICAL_OPERATION_KERNEL_WIDTH` |
| `Operation` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `MORPHOLOGICAL_OPERATION_TYPE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3, 4 | Exact per-channel native morphological filtering support is declared for CV_8U, CV_16U, and CV_32F across 1, 3, and 4 channels. | None; per-channel neighborhood extrema filtering runs directly in the native input bit depth without implicit depth rescaling. | Preserve admitted input depth and channel count. | Unsigned integer depths retain native intensity scale with saturating difference arithmetic; CV_32F retains IEEE-754 single-precision values with pre- and post-execution finite checks. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC2, CV_8SC2, CV_16UC2, CV_16SC2, CV_32SC2, CV_32FC2, CV_64FC2 | 2-channel image layouts are not supported; MorphologicalOperation requires 1, 3, or 4 channels. | `Rejected` | `VerifiedRejection` | None | No output; rejected before morphological execution. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | OpenCV MorphologyEx natively executes per-channel morphological operations while preserving bit depth and channel layout. | `Allowed` | `VerifiedSupport` | None | Preserve admitted input depth and channel count. | Preserve native unsigned integer intensity domain with saturating difference arithmetic on Gradient, TopHat, and BlackHat. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | OpenCV MorphologyEx natively executes per-channel morphological operations while preserving bit depth and channel layout. | `Allowed` | `VerifiedSupport` | None | Preserve admitted input depth and channel count. | Preserve IEEE-754 single-precision floating-point values; pre-check rejects NaN/Infinity inputs and post-check rejects overflowed compound outputs. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC3, CV_64FC4 | Signed integer (CV_8S/CV_16S/CV_32S) and 64-bit floating-point (CV_64F) depths are not supported by OpenCV MorphologyEx. | `Rejected` | `VerifiedRejection` | None | No output; rejected before morphological execution. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| `Image` | - | `MORPHOLOGICAL_OPERATION_OUTPUT` |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`87D67FBFECEC7B3048737DDB71D06C809C42D9B2DC46337C6EC1F43CCAC7893E`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.MorphologicalOperationCore`
- `type:ClearVision.Product.Infrastructure.Operators.MorphologicalOperationImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.MorphologyExecutionHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `KernelSize` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H*Kw*Kh*Iterations)（矩形核享受 OpenCV 行列可分离极值滤波优化） |
| 典型耗时 (Typical Latency) | 1080p 单通道图像（3×3~9×9 核，1 次迭代）通常 < 2 ms |
| 内存特征 (Memory Profile) | O(W*H*C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 10 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：二值掩膜去毛刺、消除孤立椒盐噪点（开运算）、桥接断裂边缘与填充内部小孔洞（闭运算）。
- 适合 (Suitable)：光照缓慢起伏背景下的细小亮斑提取（顶帽）或暗色缺陷增强（黑帽）以及边缘轮廓粗提取（梯度）。
- 不适合 (Not Suitable)：仅需对稀疏前景区域做集合形态变换的大图场景（直接处理全图矩阵不如游程编码 Region 形态学算子高效）。
- 不适合 (Not Suitable)：需要保持细线单像素拓扑连通性而不发生蚀断的精细结构（应配合骨架化或保边滤波）。

## 已知限制 / Known Limitations
1. 仅支持 CV_8U、CV_16U、CV_32F 位深的 1/3/4 通道图像，且 CV_32F 输入与运算结果均要求有限浮点值。
2. AnchorX 与 AnchorY 必须同时为 -1（几何中心）或同时为核宽高边界内的非负整数；大尺寸椭圆形结构元素在多次迭代下计算开销明显高于可分离的矩形核。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-26 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
