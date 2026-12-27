# 像素统计 / PixelStatistics

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `PixelStatisticsOperator` |
| 枚举值 (Enum) | `OperatorType.PixelStatistics` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `FeatureExtraction` |
| 分类 (Category) | 特征提取 |
| 分类顺序 (CategoryOrder) | 4 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:FeatureExtraction`, `分类显示:特征提取`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于计算 ROI 或掩码区域内的像素级统计信息。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `全位深数值稳定掩码像素统计与8位直方图/防退化三路快选稳健分位数计算` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：首步按 InvariantCulture 严格校验 ROI 与 Channel 参数并拦截浮点 NaN/Infinity、越界 ROI 及失配掩码；针对 8 位单通道、分通道提取及 3/4 通道 All 模式开辟零堆分配 256 桶直方图快速通道，基于精确 64 位频数加权和与中心化桶偏差计算均值、总体标准差、极值、精确中位数及 0.5 步长 MAD；针对 8S/16U/16S/32S/32F/64F 图像，通过 ArrayPool 租借双精度缓冲，采用两遍 Neumaier 补偿中心化方差（附 Chan 残差修正）彻底消除高均值低方差灾难性相消，并以 Tukey Ninther / Median-of-Three 防退化三路分区快速选择（Quickselect）求解精确中位数与 MAD。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Mask`。
- 参数解析覆盖 5 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `PixelStatisticsCore(TryResolveParameters -> TryResolveRoi -> TryAnalyze8Bit* 256桶中心化补偿方差与0.5步长精确MAD / TryComputeSampleStatisticsInPlace 两遍Neumaier补偿Chan方差与Tukey-Ninther三路快选)`
- `Cv2.Threshold`
- `Cv2.CheckRange`
- `Cv2.CvtColor`
- `MeasurementRoiHelper.ClipToImage`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `RoiX` | ROIX | `int` | 0 | >= 0 | Yes | 像素统计 ROI 左上角水平像素坐标（px，>= 0）。 |
| `RoiY` | ROIY | `int` | 0 | >= 0 | Yes | 像素统计 ROI 左上角垂直像素坐标（px，>= 0）。 |
| `RoiW` | ROI宽 | `int` | 0 | >= 0 | Yes | 像素统计 ROI 水平像素宽度（px，设为 0 时默认延伸至图像右边界）。 |
| `RoiH` | ROI高 | `int` | 0 | >= 0 | Yes | 像素统计 ROI 垂直像素高度（px，设为 0 时默认延伸至图像底边界）。 |
| `Channel` | 通道 | `enum` | Gray | Gray/灰度强度；R/R红色通道；G/G绿色通道；B/B蓝色通道；All/全部通道展平与分通道统计 | Yes | 目标统计通道：Gray 自动转灰度，R/G/B 提取单色通道，All 同时输出所有通道展平总体统计与分通道明细字典。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待计算像素级统计量的输入图像（支持 8U/8S/16U/16S/32S/32F/64F 位深及单通道或多通道图像）。 |
| `Mask` | 统计掩码 | `Image` | No | 可选二值或灰度掩码图像（尺寸须等于原图或裁剪后 ROI 尺寸，仅统计掩码像素值 > 1 的非零前景区域）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Mean` | 均值 | `Float` | 有效样本像素的算术平均强度值。 |
| `StdDev` | 标准差 | `Float` | 有效样本像素的总体标准差，表征强度波动与局部对比度幅度。 |
| `Min` | 最小值 | `Float` | 有效样本像素中的最小强度值（无有效样本时为 0）。 |
| `Max` | 最大值 | `Float` | 有效样本像素中的最大强度值（无有效样本时为 0）。 |
| `Median` | 中值 | `Float` | 有效样本像素排序后的 50% 分位中位数强度（抗极端噪点干扰的稳健中心趋势指标）。 |
| `Range` | 极差 | `Float` | 有效样本像素最大强度与最小强度之差（Max - Min）。 |
| `MedianAbsoluteDeviation` | 中位绝对偏差 | `Float` | 样本偏离中位数绝对值的中位数（MAD = median(\|x - Median\|)），对离群异常亮暗点高度稳健的离散度指标。 |
| `StdError` | 标准误 | `Float` | 样本均值估计的标准误差（StdDev / sqrt(SampleCount)），同时作为测量置信度评估依据。 |
| `NonZeroCount` | 非零样本数 | `Integer` | 有效统计区域（ROI ∩ Mask）内像素数值不等于 0 的样本总个数。 |
| `SampleCount` | 采样数 | `Integer` | 纳入本次统计的有效像素（或 All 多通道展平后通道样本）总个数。 |
| `SelectedChannel` | 所选通道 | `String` | 算子参数实际请求的目标通道标识字符串（Gray、R、G、B 或 All）。 |
| `ChannelsAnalyzed` | 实际分析通道 | `Any` | 本次实际参与统计的通道名称字符串数组（string[]，如单通道回退为 [Gray]，3通道 All 模式为 [B, G, R]）。 |
| `AggregationMode` | 聚合模式 | `String` | 多通道统计聚合方式标识（单通道分析为 SingleChannel，多通道 All 展平合并统计为 FlattenedChannels）。 |
| `ChannelStats` | 分通道统计明细 | `Any` | 多通道 All 模式下以各通道名（B/G/R/A）为键、各自十项统计指标字典为值的嵌套字典（单通道模式下不填充该键）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `Channel` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `PIXEL_STATISTICS_CHANNEL` |
| `RoiH` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `PIXEL_STATISTICS_ROI_H` |
| `RoiW` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `PIXEL_STATISTICS_ROI_W` |
| `RoiX` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `PIXEL_STATISTICS_ROI_X` |
| `RoiY` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `PIXEL_STATISTICS_ROI_Y` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:13, Rejected:15, Unknown:0 | Verified production support is present. | CV_8U, CV_8S, CV_16U, CV_16S, CV_32S, CV_32F, CV_64F | CV_8U, CV_8S, CV_16U, CV_16S, CV_32S, CV_32F, CV_64F | 1, 3, 4 | Exact support is declared per depth/channel pair. | No implicit depth normalization; explicit channel selection only. | No image output. | Statistics retain the admitted input numeric domain. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `Mask` | Allowed:3, Rejected:25, Unknown:0 | Verified production support is present. | CV_8U | CV_8U | 1, 3, 4 | Mask is an 8-bit selection image. | Optional color-to-gray conversion followed by binary thresholding. | No image output. | Non-zero mask domain. | NotApplicableFor8U | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | PixelStatistics does not support 2-channel images. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC2, CV_64FC3, CV_64FC4 | Signed integer and 64-bit floating-point inputs are supported only as single-channel images. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8SC1, CV_16SC1, CV_32SC1 | Single-channel statistics use typed scalar reads without depth conversion. | `Allowed` | `VerifiedSupport` | None. | No image output. | Exact source numeric values are accumulated as double. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_64FC1 | Single-channel statistics use typed scalar reads without depth conversion. | `Allowed` | `VerifiedSupport` | None. | No image output. | Exact source numeric values are accumulated as double. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8UC1, CV_16UC1 | Statistics are computed in the admitted input numeric domain; Channel selects Gray/R/G/B/All at runtime. | `Allowed` | `VerifiedSupport` | Channel split or supported color-to-gray conversion; no depth scaling. | No image output. | Exact source numeric values are accumulated as double. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Default | CV_32FC1 | Statistics are computed in the admitted input numeric domain; Channel selects Gray/R/G/B/All at runtime. | `Allowed` | `VerifiedSupport` | Channel split or supported color-to-gray conversion; no depth scaling. | No image output. | Exact source numeric values are accumulated as double. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Default | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Statistics are computed in the admitted input numeric domain; Channel selects Gray/R/G/B/All at runtime. | `Allowed` | `VerifiedConversion` | Channel split or supported color-to-gray conversion; no depth scaling. | No image output. | Exact source numeric values are accumulated as double. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Default | CV_32FC3, CV_32FC4 | Statistics are computed in the admitted input numeric domain; Channel selects Gray/R/G/B/All at runtime. | `Allowed` | `VerifiedConversion` | Channel split or supported color-to-gray conversion; no depth scaling. | No image output. | Exact source numeric values are accumulated as double. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Mask` | Default | CV_8UC2 | Mask does not support 2-channel images. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Mask` | Default | CV_8UC1 | Mask is converted to single-channel binary 8U before sampling. | `Allowed` | `VerifiedSupport` | C3/C4 mask -> Gray -> binary 8U; C1 is thresholded directly. | No image output. | Non-zero mask values select samples. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Mask` | Default | CV_8UC3, CV_8UC4 | Mask is converted to single-channel binary 8U before sampling. | `Allowed` | `VerifiedConversion` | C3/C4 mask -> Gray -> binary 8U; C1 is thresholded directly. | No image output. | Non-zero mask values select samples. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Mask` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16UC1, CV_16UC2, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_32FC1, CV_32FC2, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Mask supports only CV_8U depth. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`5466C11E758FCB2B4E093126E2F24FE89C778F030390C3B73C907DC7CD9BF996`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.MeasurementRoiHelper`
- `type:ClearVision.Product.Infrastructure.Operators.MeasurementStatisticsHelper`
- `type:ClearVision.Product.Infrastructure.Operators.PixelStatisticsCore`
- `type:ClearVision.Product.Infrastructure.Operators.PixelStatisticsImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 8 位图像为严格线性 O(N)；高深位/浮点图像平均线性 O(N)（N 为有效样本数，Ninther 枢轴抑制极端序列退化） |
| 典型耗时 (Typical Latency) | 1080p 8 位图像直方图快径约 1~3 ms；浮点或 16 位图像快选路径约 4~12 ms |
| 内存特征 (Memory Profile) | 8 位快径为 O(1)（栈上固定 256/511 桶）；高深位路径通过 ArrayPool 租借 O(N) 临时数组 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 12 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：结合任意掩码或矩形 ROI 的高深位/8 位图像亮度均值、高均值微弱波动对比度标准差、极值动态范围及非零像素计数测量。
- 适合 (Suitable)：存在离群坏点或局部反光干扰时利用中位数（Median）与中位绝对偏差（MAD）进行稳健背景强度估计。
- 不适合 (Not Suitable)：需要获取多峰分布峰值、双峰谷底阈值或可视化频率分布曲线图的场景（应改用 HistogramAnalysis 算子）。

## 已知限制 / Known Limitations
1. 掩码二值化内部采用阈值 > 1（Cv2.Threshold 阈值为 1），因此灰度值恰为 1 的掩码像素会被归为背景（建议使用 0/255 标准二值掩码）。
2. 单通道模式下仅输出顶层聚合统计字段，ChannelStats 分通道字典仅在多通道 All 模式下生成。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
