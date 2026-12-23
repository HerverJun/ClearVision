# 区域膨胀 / RegionDilation

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `RegionDilationOperator` |
| 枚举值 (Enum) | `OperatorType.RegionDilation` |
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
该算子用于使用指定结构元素对区域执行膨胀（基于区域的形态学）。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `游程编码行区间归并区域膨胀` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：在每次迭代中以纯托管方式将源区域每条游程直接与结构元素行区间做 long 算术映射并按行线性归并重叠/相邻区间，彻底消除 HashSet 点集展开 OOM；内置坐标界限、候选区间预算与输出总面积溢出门禁；可视化直接按裁剪后 RLE 游程在安全画布上叠加渲染。
- 先校验必填输入：`Region`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Image`。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `RegionDilationCore.BuildKernelRowSpans -> long 区间映射与线性归并 -> 安全视口裁剪 RLE 叠加渲染`
- `Cv2.CheckRange`
- `Cv2.PutText`
- `Cv2.AddWeighted`
- `Cv2.Split`
- `Cv2.Add`
- `Cv2.MinMaxLoc`
- `Cv2.Compare`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `OperatorImageDepthHelper.EnsureBgrColor`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `KernelShape` | 结构元素形状 | `enum` | Rectangle | Rectangle/矩形；Ellipse/椭圆形；Cross/十字形 | Yes | 离散结构元素的几何形状：矩形沿外接框扩张，椭圆形按近似圆弧均匀外扩，十字形仅向四邻域方向生长。 |
| `KernelWidth` | 核宽度 | `int` | 3 | [1, 99] | Yes | 单次膨胀结构元素的水平宽度（1~99 px），决定左右方向的外扩跨度。 |
| `KernelHeight` | 核高度 | `int` | 3 | [1, 99] | Yes | 单次膨胀结构元素的垂直高度（1~99 px），决定上下方向的外扩跨度。 |
| `Iterations` | 迭代次数 | `int` | 1 | [1, 100] | Yes | 区域膨胀的连续重复迭代次数（1~100 次），总外扩半径随迭代次数线性累加。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Region` | 输入区域 | `Region` | Yes | 区域膨胀的主输入，必须是 Region/像素区域；Image 或 Contour 不能直接替代。 |
| `Image` | 参考图像（可选） | `Image` | No | 仅用于参考图和结果可视化，不参与区域膨胀计算，也不是主输入。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Region` | 膨胀后区域 | `Region` | 膨胀运算得到的 Region/像素区域。 |
| `Image` | 可视化图像 | `Image` | 在参考图或区域底图上绘制的预览结果。 |
| `Area` | 膨胀后面积 | `Integer` | 膨胀运算后输出 Region 包含的前景像素总面积（像素²）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U | 1, 3, 4 | Exact support for optional CV_8U/CV_16U/CV_16S/CV_32F/CV_64F reference images with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown). | Optional reference image is converted only to CV_8UC3 for overlay rendering; it does not participate in RLE region dilation. | Visualization output image is CV_8UC3; Region output contains exact dilated RLE runs. | Floating-point 32F/64F reference images reject NaN and Infinity fail-closed. | RejectNonFiniteFor32FAnd64F | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC3, CV_32SC4 | CV_8S and CV_32S depths are not supported for RegionDilation optional reference image visualization. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are accepted as optional reference background images and rendered onto a CV_8UC3 visualization canvas. | `Allowed` | `VerifiedSupport` | Optional reference image is only converted to CV_8UC3 for visualization overlay; region dilation itself runs purely on RLE coordinates. | Output visualization image is CV_8UC3; Region output is unaffected by the reference image. | Native depth domain accepted for visualization; floating-point 32F/64F reference images reject NaN and Infinity fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are accepted as optional reference background images and rendered onto a CV_8UC3 visualization canvas. | `Allowed` | `VerifiedSupport` | Optional reference image is only converted to CV_8UC3 for visualization overlay; region dilation itself runs purely on RLE coordinates. | Output visualization image is CV_8UC3; Region output is unaffected by the reference image. | Native depth domain accepted for visualization; floating-point 32F/64F reference images reject NaN and Infinity fail-closed. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_8SC2, CV_16UC2, CV_16SC2, CV_32SC2, CV_32FC2, CV_64FC2 | Two-channel images are outside the supported RegionDilation optional Image contract (supported: 1, 3, 4 channels). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`E831B8A485ECB7C288573C23703CC5771150142A75D37E5F0B39BD4F01ED474F`
- `source:ClearVision.Product/src/ClearVision.Product.Core/ValueObjects/Region.cs`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`
- `type:ClearVision.Product.Infrastructure.Operators.RegionDilationCore`
- `type:ClearVision.Product.Infrastructure.Operators.RegionDilationImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `AreaIncrease` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `IncreaseRatio` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Kernel` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Message` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `OriginalArea` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `ProcessingTimeMs` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(I * R * Kh * log(R * Kh))（I 为迭代次数，R 为游程数，Kh 为核高度） |
| 典型耗时 (Typical Latency) | 纯托管游程区间归并较逐像素 HashSet 展开显著提速 |
| 内存特征 (Memory Profile) | O(R * Kh) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：外扩前景缺陷或屏蔽掩膜边界、在布尔运算前弥合细微间隙，以及为检测 ROI 增加像素级安全容差边距。
- 不适合 (Not Suitable)：要求膨胀结果自动裁剪在原图像边界内且下游无显式边界交集裁剪的流程。
- 不适合 (Not Suitable)：总像素面积超过安全上限（200,000,000 像素）的超大规模膨胀场景。

## 已知限制 / Known Limitations
1. 基于无界坐标集合设计，靠近图像边缘的区域膨胀后可能产生负坐标或超出原图宽高的游程。
2. 结构元素为矩形、椭圆、十字形的离散栅格化近似，多次迭代椭圆核会产生多边形化效应。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-23 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
