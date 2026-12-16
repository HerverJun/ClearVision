# 边缘间距缺陷检测 / EdgePairDefect

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `EdgePairDefectOperator` |
| 枚举值 (Enum) | `OperatorType.EdgePairDefect` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `DefectDetection` |
| 分类 (Category) | 缺陷检测 |
| 分类顺序 (CategoryOrder) | 6 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:DefectDetection`, `分类显示:缺陷检测`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于沿边缘对采样间距，按期望宽度与容差判定偏差点并输出缺陷数量和最大偏差。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `双边法向剖面边缘间距凹凸缺陷检测` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：将 8U/16U/32F（1/3/4 通道）输入图像转换并量化至 CV_8UC1 工作域提取 Canny/Sobel 二值边缘图；当显式传入 Line1/Line2 任一端口时严格校验双边几何有效性（禁止静默回退霍夫），未提供时通过 HoughLinesP 自动优选贴近 ExpectedWidth 的平行线对；自动翻转反向 Line2 并对 Line1 均匀采样截面求与 Line2 所在直线的精确法向交点，在自适应法向半径内以 3x3 邻域质心重定位两侧边缘后按基准法向投影计算截面实测宽度，消除反向端点、不等长错位与切向亚像素偏置。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Line1`、`Line2`。
- 参数解析覆盖 7 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `OperatorImageDepthHelper 灰度8位量化 + OpenCvSharp.Canny/Sobel 二值边缘图 + 可选 HoughLinesP 自动寻边 + 双边同向对齐与精确法向交点截面 + 3x3 局部边缘重定位法向投影测宽 + 连续超差段聚类`
- `Cv2.Line`
- `Cv2.Circle`
- `Cv2.PutText`
- `Cv2.HoughLinesP`
- `Cv2.Sobel`
- `Cv2.ConvertScaleAbs`
- `Cv2.AddWeighted`
- `Cv2.Threshold`
- `Cv2.Canny`
- `Cv2.MinMaxLoc`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `OperatorImageDepthHelper.ConvertSingleChannelToByte`
- `OperatorImageDepthHelper.EnsureBgrColor`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ExpectedWidth` | 期望宽度 | `double` | 20 | [0, 100000] | Yes | 两条边缘之间的标准期望像素间距（单位：px，0~100000），同时指导自动寻边与法向偏差计算。 |
| `Tolerance` | 容差 | `double` | 2 | [0, 100000] | Yes | 允许的间距正负容差上限（单位：px，0~100000）；当 \|实测宽度 - ExpectedWidth\| > Tolerance 时判为缺陷。 |
| `NumSamples` | 采样数 | `int` | 100 | [5, 5000] | Yes | 沿边缘对纵向均匀分布的法向截面采样点总数量（5~5000）。 |
| `EdgeMethod` | 边缘方法 | `enum` | Canny | Canny/Canny边缘；Sobel/Sobel梯度 | Yes | 提取局部边缘像素的算子方法：Canny 边缘更细且定位准，Sobel 梯度阈值化对缓变边缘更宽容。 |
| `CannyLowThreshold` | Canny低阈值 | `double` | 60 | [0, 255] | Yes | 仅 Canny 模式生效：Canny 双阈值边缘提取的低滞后阈值（0~255，须不大于 CannyHighThreshold）。 |
| `CannyHighThreshold` | Canny高阈值 | `double` | 160 | [0, 255] | Yes | 仅 Canny 模式生效：Canny 双阈值边缘提取的高强边缘阈值（0~255，须不小于 CannyLowThreshold）。 |
| `SobelThreshold` | Sobel二值阈值 | `double` | 60 | [0, 255] | Yes | 仅 Sobel 模式生效：Sobel X/Y 梯度幅值加权图的二值化阈值（0~255）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待检测双边间距缺陷的输入图像，支持 8U/16U/32F 的 1/3/4 通道灰度图或彩色图。 |
| `Line1` | 边缘直线1 | `LineData` | No | 可选第一条基准边线（LineData、端点字典或 JsonElement）；显式提供任一边线时须同时提供有效 Line1 与 Line2。 |
| `Line2` | 边缘直线2 | `LineData` | No | 可选第二条基准边线（LineData、端点字典或 JsonElement），应与 Line1 近似平行（反向或不等长线段内部自动法向对齐）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 绘制了绿/蓝对齐基准边线、红色超差缺陷中点标记及缺陷段数/最大偏差文本的 8 位 BGR 可视化图像。 |
| `DefectCount` | 缺陷段数量 | `Integer` | 沿边线采样方向宽度偏差绝对值连续超出 Tolerance 的异常区段数量。 |
| `MaxDeviation` | 最大偏差 | `Float` | 所有采样位置法向投影实测间距相对于 ExpectedWidth 的最大绝对偏差值（单位：px）。 |
| `Deviations` | 采样偏差列表 | `Any` | 长度为 NumSamples 的有符号法向宽度偏差列表（List<double>，实测间距减去 ExpectedWidth，单位：px）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `CannyHighThreshold` | metadata; - | visible: -; hidden: ALL(EdgeMethod != Canny) | enabled: -; disabled: ALL(EdgeMethod != Canny) | ALL(EdgeMethod != Canny) | - | - | `EDGE_PAIR_CANNY_THRESHOLDS_ONLY_WHEN_CANNY` |
| `CannyLowThreshold` | metadata; - | visible: -; hidden: ALL(EdgeMethod != Canny) | enabled: -; disabled: ALL(EdgeMethod != Canny) | ALL(EdgeMethod != Canny) | - | - | `EDGE_PAIR_CANNY_THRESHOLDS_ONLY_WHEN_CANNY` |
| `SobelThreshold` | metadata; - | visible: -; hidden: ALL(EdgeMethod != Sobel) | enabled: -; disabled: ALL(EdgeMethod != Sobel) | ALL(EdgeMethod != Sobel) | - | - | `EDGE_PAIR_SOBEL_THRESHOLD_ONLY_WHEN_SOBEL` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Verified support for 8U/16U/32F grayscale, BGR, and BGRA inputs. | Explicit color-to-gray conversion and per-image affine range quantization to CV_8UC1 before Canny/Sobel edge extraction. | Visualization Image output is always CV_8UC3. | 8-bit 0..255 edge threshold working domain. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1 | Input is converted to grayscale and quantized to CV_8UC1 before Canny/Sobel edge extraction and normal profile sampling. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1. | Output Image is CV_8UC3 visualization; DefectCount, MaxDeviation, and Deviations are pixel-domain measurements. | 8-bit 0..255 edge threshold working domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | Input is converted to grayscale and quantized to CV_8UC1 before Canny/Sobel edge extraction and normal profile sampling. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1. | Output Image is CV_8UC3 visualization; DefectCount, MaxDeviation, and Deviations are pixel-domain measurements. | 8-bit 0..255 edge threshold working domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | Input is converted to grayscale and quantized to CV_8UC1 before Canny/Sobel edge extraction and normal profile sampling. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1. | Output Image is CV_8UC3 visualization; DefectCount, MaxDeviation, and Deviations are pixel-domain measurements. | 8-bit 0..255 edge threshold working domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Unsupported bit depth for edge-pair defect inspection. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`D2EAF823B494BFD5A4E451541C95E7F99742F92DFFD7394957F670F0736DF38A`
- `type:ClearVision.Product.Infrastructure.Operators.EdgePairDefectCore`
- `type:ClearVision.Product.Infrastructure.Operators.EdgePairDefectImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `DefectSegments` | `DetectionList` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `MissingEdgeSampleCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 提供基准线时为 O(W*H + N*R)；自动寻边时另加霍夫变换与最多 30 条候选线配对开销，其中 N 为采样点数，R 为局部搜索半径 |
| 典型耗时 (Typical Latency) | 通常 1~6 ms（取决于图像尺寸、采样点数与是否启用自动寻边） |
| 内存特征 (Memory Profile) | O(W*H + N)（8 位量化灰度/二值边缘图与采样偏差数组） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 8 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：引线框架、PCB 铜箔走线、胶条涂布、密封槽或带材两侧边缘的缺口（凹陷）、毛刺（凸起）与宽窄超差检测。
- 适合 (Suitable)：串联在平行线查找或直线测量算子下游，对已知双边区域（含反向或不等长线段）做逐截面法向边缘宽度一致性巡检。
- 不适合 (Not Suitable)：大幅度弯曲蛇形轨迹的双边宽度检测（基准采样插值基于直线段端点）。
- 不适合 (Not Suitable)：局部毛刺高度超过自适应法向搜索半径 max(4, ceil(max(2*Tolerance, 0.25*ExpectedWidth))) 的极端大变形。

## 已知限制 / Known Limitations
1. 当某个采样截面在局部搜索半径内未命中二值边缘像素时，会回退使用基准法向预测点并累加 MissingEdgeSampleCount 计数。
2. 16U/32F 输入在边缘提取前会仿射量化至 8 位灰度工作域，CannyLowThreshold/CannyHighThreshold 与 SobelThreshold 均定义在 0~255 工作域内。
3. DefectCount 统计的是连续超出 Tolerance 的采样区间段数，而非离散超差采样点个数。
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
6. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-16 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
