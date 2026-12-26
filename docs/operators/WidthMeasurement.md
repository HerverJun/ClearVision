# 宽度测量 / WidthMeasurement

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `WidthMeasurementOperator` |
| 枚举值 (Enum) | `OperatorType.WidthMeasurement` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `Measurement` |
| 分类 (Category) | 测量 |
| 分类顺序 (CategoryOrder) | 7 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:Measurement`, `分类显示:测量`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于沿平行边缘或参考直线执行多扫描亚像素卡尺测宽，并支持 MAD 鲁棒离群剔除。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `双参考线引导的多截面物理空间高斯导数卡尺测宽与跨扫描一致性配对` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：由外部 Line1/Line2 或 Canny+HoughLinesP 自动平行线配对建立两侧参考边界，沿重叠跨度均布 10~256 条正交或指定角度卡尺扫描带；每条剖面在物理像素空间执行一维高斯导数阶跃边缘亚像素定位（σ=1.1 px），跨全体扫描线联合锚点先验筛选极性与位置一致的边缘对，最后经带 0.25 px 量化下限保护（保持 50% 崩溃点）的 MAD 鲁棒离群剔除统计均值、极值、P95 与标准差。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Line1`、`Line2`。
- 参数解析覆盖 8 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `WidthMeasurementCore（BuildReferenceScanPairs / DetectPhysicalStepEdges / SelectConsistentEdgePairsAcrossScans / ComputeSummary 多扫描一致性测宽）, IndustrialCaliperKernel.SampleBandProfile, Cv2.Canny/HoughLinesP`
- `Cv2.Canny`
- `Cv2.Split`
- `Cv2.Add`
- `Cv2.MinMaxLoc`
- `Cv2.Compare`
- `Cv2.HoughLinesP`
- `Cv2.Line`
- `Cv2.Circle`
- `Cv2.GetTextSize`
- `Cv2.PutText`
- `IndustrialCaliperKernel.SampleBandProfile`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `MeasureMode` | 测量模式 | `enum` | AutoEdge | AutoEdge/自动平行线检测；ManualLines/外部双参考线引导 | Yes | 参考边界来源模式：AutoEdge 自动从图像检出最优平行线段对，ManualLines 使用输入端口 Line1/Line2 引导扫描。 |
| `SampleCount` | 采样数 | `int` | 24 | [10, 256] | Yes | 基准采样线数（兼容历史 NumSamples）；未显式配置 MultiScanCount 时作为实际扫描线数，并作为 MultiScanCount 的下界。 |
| `Direction` | 方向 | `enum` | Perpendicular | Perpendicular/正交法向测量；Custom/自定义角度测量 | Yes | 多扫描卡尺线的测宽横截方向：Perpendicular 垂直于双参考线平均走向，Custom 按 CustomAngle 角度横截。 |
| `CustomAngle` | 自定义角度 | `double` | 0 | [-180, 180] | Yes | Direction 为 Custom 时多扫描卡尺线的横截角度（°，范围 -180°~180°）。 |
| `RobustMode` | Robust Mode | `bool` | true | - | Yes | 是否对多扫描宽度序列启用保持 50% 崩溃点的 MAD 中位数绝对偏差鲁棒离群值剔除。 |
| `OutlierSigmaK` | Outlier Sigma K | `double` | 3 | [0.5, 10] | Yes | RobustMode 开启时判定异常宽度样本的鲁棒标准差 σ 倍数门限（范围 0.5~10.0，默认 3.0）。 |
| `MinValidSamples` | Min Valid Samples | `int` | 0 | [0, 256] | Yes | 判定测宽成功所需的最少有效扫描样本数下限（0~256）；设为 0 表示不限制最少有效样本数。 |
| `MultiScanCount` | Multi Scan Count | `int` | 24 | [10, 256] | Yes | 多扫描卡尺实际执行的总扫描线数，须大于等于 SampleCount。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待执行多扫描亚像素卡尺宽度测量的输入图像（支持单通道灰度图及 BGR/BGRA 彩色图像）。 |
| `Line1` | 直线 1 | `LineData` | No | ManualLines 模式下定义被测目标第一侧参考边界的直线（LineData 或含端点坐标的字典，单位 px）。 |
| `Line2` | 直线 2 | `LineData` | No | ManualLines 模式下定义被测目标第二侧参考边界的直线（LineData 或含端点坐标的字典，单位 px）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 叠加绘制了两侧参考线、抽样亚像素卡尺测宽连线及均值/最小/最大宽度标注的可视化图像。 |
| `Width` | 宽度 | `Float` | 经可选 MAD 鲁棒离群剔除后的主测量平均像素宽度（px，与 MeanWidth 数值一致）。 |
| `MeanWidth` | 平均宽度 | `Float` | 所有保留有效扫描样本的算术平均像素宽度（px）。 |
| `MinWidth` | 最小宽度 | `Float` | 所有保留有效扫描样本中的最小像素宽度（px），可用于识别局部缩颈缺陷。 |
| `MaxWidth` | 最大宽度 | `Float` | 所有保留有效扫描样本中的最大像素宽度（px），可用于识别局部涨边或溢胶。 |
| `P95Width` | P95 宽度 | `Float` | 保留有效宽度样本升序排列后的第 95 百分位像素宽度（px）。 |
| `StdDev` | 标准差 | `Float` | 保留有效宽度样本的样本标准差（px），反映被测目标沿长度方向的宽度波动。 |
| `ValidSampleRate` | 有效样本率 | `Float` | 经亚像素优选与鲁棒离群剔除后保留的有效样本数占总扫描线数 MultiScanCount 的比例（范围 0~1）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `CustomAngle` | metadata; - | visible: -; hidden: ALL(Direction != Custom) | enabled: -; disabled: ALL(Direction != Custom) | ALL(Direction != Custom) | - | - | `WIDTH_CUSTOM_ANGLE_ONLY_IN_CUSTOM_DIRECTION` |
| `OutlierSigmaK` | metadata; - | visible: -; hidden: ALL(RobustMode == false) | enabled: -; disabled: ALL(RobustMode == false) | ALL(RobustMode == false) | - | - | `WIDTH_OUTLIER_SIGMA_ONLY_IN_ROBUST_MODE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U | 1, 3, 4 | Exact support for CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown). | CV_8UC1 used directly; 3/4-channel inputs converted via BT.601 luminance weighting (channel split for CV_16S/CV_64F) and non-8U inputs scaled via overflow-safe linear range scaling. | Output Image is CV_8UC3 with safe local SubMat overlay supporting wide canvases up to 32768 px. | Non-finite values in CV_32F/CV_64F inputs are rejected fail-closed. | OverflowSafeLinearRangeScaling_RejectNonFiniteFor32FAnd64F | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | CV_8S and CV_32S depths are not supported for WidthMeasurement input images. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are supported for multi-scan subpixel caliper width measurement; multi-channel CV_16S/CV_64F use BT.601 channel split conversion and non-8U inputs are linearly scaled to CV_8UC1 working luminance without overflow. | `Allowed` | `VerifiedSupport` | Non-CV_8UC1 inputs are converted to single-channel CV_8UC1 working luminance via BT.601 channel weighting and overflow-safe linear range scaling. | Output Image is a CV_8UC3 visualization canvas with reference lines, sampled subpixel caliper lines, endpoint markers, and width statistics overlaid using safe local SubMat drawing. | Floating-point CV_32F and CV_64F inputs reject NaN and Infinity fail-closed with IMAGE_NONFINITE_INPUT. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are supported for multi-scan subpixel caliper width measurement; multi-channel CV_16S/CV_64F use BT.601 channel split conversion and non-8U inputs are linearly scaled to CV_8UC1 working luminance without overflow. | `Allowed` | `VerifiedConversion` | Non-CV_8UC1 inputs are converted to single-channel CV_8UC1 working luminance via BT.601 channel weighting and overflow-safe linear range scaling. | Output Image is a CV_8UC3 visualization canvas with reference lines, sampled subpixel caliper lines, endpoint markers, and width statistics overlaid using safe local SubMat drawing. | Floating-point CV_32F and CV_64F inputs reject NaN and Infinity fail-closed with IMAGE_NONFINITE_INPUT. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are supported for multi-scan subpixel caliper width measurement; multi-channel CV_16S/CV_64F use BT.601 channel split conversion and non-8U inputs are linearly scaled to CV_8UC1 working luminance without overflow. | `Allowed` | `VerifiedConversion` | Non-CV_8UC1 inputs are converted to single-channel CV_8UC1 working luminance via BT.601 channel weighting and overflow-safe linear range scaling. | Output Image is a CV_8UC3 visualization canvas with reference lines, sampled subpixel caliper lines, endpoint markers, and width statistics overlaid using safe local SubMat drawing. | Floating-point CV_32F and CV_64F inputs reject NaN and Infinity fail-closed with IMAGE_NONFINITE_INPUT. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Two-channel images are outside the supported WidthMeasurement input contract (supported channels: 1, 3, 4). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`B8D7E6F520BDB099D6BB2C465926F576CF143D08FC10B5B93D35A331E9BD5329`
- `type:ClearVision.Product.Infrastructure.Operators.CaliperMeasurementEngine`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.IndustrialCaliperKernel`
- `type:ClearVision.Product.Infrastructure.Operators.MeasurementStatisticsHelper`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`
- `type:ClearVision.Product.Infrastructure.Operators.WidthMeasurementCore`
- `type:ClearVision.Product.Infrastructure.Operators.WidthMeasurementImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Confidence` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `ExecutedScanCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `ImageHeight` | `Integer` | 由带自定义尺寸字段名的图像输出封装附加。 |
| `ImageWidth` | `Integer` | 由带自定义尺寸字段名的图像输出封装附加。 |
| `RefinedSampleCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `StatusCode` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `StatusMessage` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `UncertaintyPx` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `ValidSampleCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | ManualLines 模式为 O(K * S * T + K * E^2)（K 为扫描线数，S 为剖面采样数，T 为条带厚度，E 为候选边缘数）；AutoEdge 模式附加 O(W*H) |
| 典型耗时 (Typical Latency) | ManualLines（24 条扫描线）约 0.5~2.5 ms；AutoEdge 含 2MP 图像平行线检测约 3~10 ms |
| 内存特征 (Memory Profile) | O(W*H + K*S)（灰度/结果可视化图像及多扫描剖面与边缘候选缓冲） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 12 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：胶路宽度、PCB 铜箔走线宽度、带材厚度、机械凹槽及引脚宽度的多截面亚像素统计测量。
- 适合 (Suitable)：边缘局部存在毛刺、脏污或缺口，需依赖跨扫描线一致性配对与 MAD 鲁棒离群剔除获取稳健平均宽度及最小/最大极值的质检场景。
- 不适合 (Not Suitable)：复杂多直线背景中不加 ROI 约束直接运行 AutoEdge 模式（HoughLinesP 可能误配背景平行结构，生产流程推荐由上游提供 Line1/Line2 使用 ManualLines）。
- 不适合 (Not Suitable)：被测宽度小于 2 px 或参考线段重叠跨度短于 4 px 的极细微结构。

## 已知限制 / Known Limitations
1. AutoEdge 模式仅匹配夹角不超过 10°、间距不小于 2 px 且霍夫线段长度不低于 50 px 的平行线对；短边缘或大锥度目标请改用 ManualLines 模式。
2. Custom 自定义角度模式下若横截角度与参考边界近似平行导致无法跨越双线，将因无法生成有效参考扫描对而返回 NoFeature 失败。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
