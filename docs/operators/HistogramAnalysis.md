# 直方图分析 / HistogramAnalysis

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `HistogramAnalysisOperator` |
| 枚举值 (Enum) | `OperatorType.HistogramAnalysis` |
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
该算子用于统计指定通道的直方图及灰度/强度分布指标。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `8位固定值域通道直方图与双峰谷底分布分析` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：裁剪目标 ROI 并提取指定通道（Gray/R/G/B），在固定 8 位 [0, 256) 值域内按指定分箱数计算一维直方图与精确均值/标准差，定位众数箱、中位数箱及前四大局部峰中最高双峰间的谷底箱，换算箱中心强度并渲染 512×220 直方图曲线图。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 6 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `MeasurementRoiHelper.ResolveRoi -> ExtractChannel -> Cv2.MeanStdDev -> Cv2.CalcHist([0,256)) -> 双峰谷底搜索与折线图绘制`
- `OperatorBase.Get*Param(...)`
- `Cv2.MeanStdDev`
- `Cv2.CalcHist`
- `Cv2.CvtColor`
- `Cv2.Line`
- `MeasurementRoiHelper.ResolveRoi`
- `MeasurementStatisticsHelper.ComputeConfidenceFromUncertainty`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Channel` | 通道 | `enum` | Gray | Gray/灰度强度；R/R红色通道；G/G绿色通道；B/B蓝色通道 | Yes | 待统计的色彩或灰度通道：Gray 对多通道图先转灰度，R/G/B 提取对应色彩分量（单通道输入仅回退克隆原通道）。 |
| `BinCount` | 分箱数量 | `int` | 256 | [2, 256] | Yes | 8U 原生域的离散直方图箱数。 |
| `RoiX` | ROIX | `int` | 0 | >= 0 | Yes | 直方图统计 ROI 左上角水平像素坐标（px，>= 0）。 |
| `RoiY` | ROIY | `int` | 0 | >= 0 | Yes | 直方图统计 ROI 左上角垂直像素坐标（px，>= 0）。 |
| `RoiW` | ROI宽 | `int` | 0 | >= 0 | Yes | 直方图统计 ROI 水平像素宽度（px，设为 0 时默认延伸至图像右边界）。 |
| `RoiH` | ROI高 | `int` | 0 | >= 0 | Yes | 直方图统计 ROI 垂直像素高度（px，设为 0 时默认延伸至图像底边界）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待统计 8 位强度分布的单通道灰度图（仅支持 Gray 通道）或 3/4 通道彩色图像。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 直方图曲线图 | `Image` | 绘制了归一化黄色折线频率分布曲线的 512×220 黑底 8 位 BGR 可视化图像。 |
| `Mean` | 均值 | `Float` | 选定通道在有效 ROI 内的精确算术平均强度值（0~255）。 |
| `StdDev` | 标准差 | `Float` | 选定通道在有效 ROI 内的像素强度标准差，反映局部对比度离散程度。 |
| `Mode` | 模式 | `Float` | 直方图最高频数分箱对应的箱中心灰度强度值（0~255）。 |
| `Median` | 中值 | `Float` | 累积频数达到总样本数 50% 所在分箱对应的箱中心灰度强度值（0~255）。 |
| `Peak` | 主峰值强度 | `Float` | 直方图全局最大频数峰值分箱对应的箱中心灰度强度值（与众数箱一致）。 |
| `Valley` | 双峰谷底强度 | `Float` | 前两大局部主导峰之间最低频数谷底分箱的箱中心强度值（未检出间隔>=2的双峰时为 NaN）。 |
| `ModeBinIndex` | 众数箱索引 | `Integer` | 像素频数最高的直方图分箱下标索引（0 ~ BinCount-1）。 |
| `MedianBinIndex` | 中位数箱索引 | `Integer` | 累积像素数首次达到或超过 50% 处的直方图分箱下标索引（0 ~ BinCount-1）。 |
| `PeakBinIndex` | 主峰箱索引 | `Integer` | 直方图全局最高峰对应的分箱下标索引（0 ~ BinCount-1）。 |
| `ValleyBinIndex` | 谷底箱索引 | `Integer` | 前两大主导局部峰值之间的最低谷底分箱下标索引（不存在有效双峰谷底时输出 -1）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:51, Unknown:0 | Verified production support is present. | CV_8U | CV_8U | 1, 3, 4 | 8U-only histogram domain selected by the exact Channel + Depth + Channels variant. | Gray conversion or native channel selection only; no depth scaling. | CV_8UC3 histogram chart. | Fixed [0,256) histogram range with BinCount 2..256. | NotApplicableFor8U | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Channel=B | CV_8UC1 | A named B/G/R channel is unavailable on C1 input. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_NUMERICAL_ORACLE` |
| `Image` | Channel=B | CV_8UC3, CV_8UC4 | Channel=B selects the corresponding native byte channel. | `Allowed` | `VerifiedSupport` | Select channel without depth scaling. | CV_8UC3 histogram chart. | Fixed [0,256) intensity domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Channel=B | CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4, CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | HistogramAnalysis is intentionally restricted to the verified 8-bit domain. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE2_CLOSURE` |
| `Image` | Channel=G | CV_8UC1 | A named B/G/R channel is unavailable on C1 input. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_NUMERICAL_ORACLE` |
| `Image` | Channel=G | CV_8UC3, CV_8UC4 | Channel=G selects the corresponding native byte channel. | `Allowed` | `VerifiedSupport` | Select channel without depth scaling. | CV_8UC3 histogram chart. | Fixed [0,256) intensity domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Channel=G | CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4, CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | HistogramAnalysis is intentionally restricted to the verified 8-bit domain. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE2_CLOSURE` |
| `Image` | Channel=Gray | CV_8UC1 | Channel=Gray. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray; C1 is native. | CV_8UC3 histogram chart. | Fixed [0,256) intensity domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Channel=Gray | CV_8UC3, CV_8UC4 | Channel=Gray. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; C1 is native. | CV_8UC3 histogram chart. | Fixed [0,256) intensity domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Channel=Gray | CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4, CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | HistogramAnalysis is intentionally restricted to the verified 8-bit domain. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE2_CLOSURE` |
| `Image` | Channel=R | CV_8UC1 | A named B/G/R channel is unavailable on C1 input. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_NUMERICAL_ORACLE` |
| `Image` | Channel=R | CV_8UC3, CV_8UC4 | Channel=R selects the corresponding native byte channel. | `Allowed` | `VerifiedSupport` | Select channel without depth scaling. | CV_8UC3 histogram chart. | Fixed [0,256) intensity domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Channel=R | CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4, CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | HistogramAnalysis is intentionally restricted to the verified 8-bit domain. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE2_CLOSURE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`37994666668470E65352C9F9C9D5794E70FFEDEFDC8B62E22E8B464E522F4208`
- `type:ClearVision.Product.Infrastructure.Operators.HistogramImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `BinWidth` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `Confidence` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `HistogramMass` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `HistogramRangeMax` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `HistogramRangeMin` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `ModeCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `OutputMatType` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `RangePolicy` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `SampleCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `StatusCode` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `StatusMessage` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `UncertaintyPx` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `ValueUnit` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W_roi*H_roi + B)（B 为离散分箱数 BinCount） |
| 典型耗时 (Typical Latency) | 1080p 图像通常 1~3 ms |
| 内存特征 (Memory Profile) | O(W_roi*H_roi + B)（外加固定 512×220×3 曲线图缓冲） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 4 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：相机曝光度、背光稳定性、对比度分布监控，以及为下游全局阈值分割提取双峰直方图的谷底（Valley）参考阈值。
- 不适合 (Not Suitable)：超出 [0, 256) 强度值域的 16 位高动态原始图像或浮点物理量图像的原生全量程直方图统计。

## 已知限制 / Known Limitations
1. 直方图统计区间固定为 8U 原生域 [0, 256)，众数、中位数、峰值与谷底均受分箱宽度（256/BinCount）的均匀量化不确定度影响。
2. 当直方图为严格单峰或最高两处局部峰相邻（箱间距 < 2）时，Valley 输出为 NaN 且 ValleyBinIndex 为 -1。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
