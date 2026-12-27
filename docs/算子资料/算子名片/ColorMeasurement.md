# 颜色测量 / ColorMeasurement

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ColorMeasurementOperator` |
| 枚举值 (Enum) | `OperatorType.ColorMeasurement` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `Measurement` |
| 分类 (Category) | 测量 |
| 分类顺序 (CategoryOrder) | 7 |
| 版本 (Version) | `2.1.0` |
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
该算子用于在选定 ROI 内统计 Lab 色差或 HSV 颜色特征。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `ROI 感知均匀 CIE Lab 色差计量与 HSV 圆周方向统计` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：裁剪有效 ROI 并统一为保持原位深的三通道 BGR（支持 CV_8U / CV_16U / CV_32F 灰度、BGR、BGRA 输入）：LabDeltaE 模式按位深物理满量程（/255、/65535、[0,1]）转换至标准 sRGB/D65 CIE L*a*b*（8 位路径启用 24 位 RGB 缓存），单遍同步统计均值、标准差与最多 4096 点等步长抽样（Welford 在线方差）的 ΔE76/CIEDE2000 标准误；HsvStats 模式剔除低饱和/低明度（<12/255）无彩像素后计算圆周矢量平均色调角与圆周标准差，并通过零拷贝共享图像视图直通输出。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`ReferenceColor`。
- 参数解析覆盖 9 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `ColorMeasurementCore（Bgr8ToLab / Bgr16ToLab / NormalizedBgrToLab / NormalizedBgrToHsv / DeltaE76 / DeltaE00 / TryResolveRoi）, CieLabConverter, MeasurementStatisticsHelper, Cv2.CvtColor`
- `Cv2.CvtColor`
- `MeasurementStatisticsHelper.ComputeConfidenceFromUncertainty`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `MeasurementMode` | Measurement Mode | `enum` | LabDeltaE | LabDeltaE/Lab 色差测量；HsvStats/HSV 颜色统计 | Yes | 颜色测量模式：LabDeltaE 计算 CIE L*a*b* 均值与色差，HsvStats 统计圆周色调、饱和度与明度。 |
| `DeltaEMethod` | DeltaE方法 | `enum` | CIEDE2000 | CIE76/CIE76 欧氏色差；CIEDE2000/CIEDE2000 感知均匀色差 | Yes | LabDeltaE 模式下采用的标准色差计算公式，工业涂装与印刷色差质检推荐使用 CIEDE2000。 |
| `RoiX` | ROIX | `int` | 0 | - | Yes | 颜色测量矩形 ROI 的左上角 X 像素坐标（px），超出图像边界时自动裁剪。 |
| `RoiY` | ROIY | `int` | 0 | - | Yes | 颜色测量矩形 ROI 的左上角 Y 像素坐标（px），超出图像边界时自动裁剪。 |
| `RoiW` | ROI宽 | `int` | 0 | >= 0 | Yes | 颜色测量矩形 ROI 的像素宽度（px）；设为 0 表示从 RoiX 自动延伸至图像右边界。 |
| `RoiH` | ROI高 | `int` | 0 | >= 0 | Yes | 颜色测量矩形 ROI 的像素高度（px）；设为 0 表示从 RoiY 自动延伸至图像下边界。 |
| `RefL` | 参考L | `double` | 0 | [0, 100] | Yes | 未连接完整 ReferenceColor 输入时的参考 CIE L* 明度分量（标准范围 0~100）。 |
| `RefA` | 参考A | `double` | 0 | - | Yes | 未连接完整 ReferenceColor 输入时的参考 CIE a* 红绿轴色度分量（负值偏绿，正值偏红）。 |
| `RefB` | 参考B | `double` | 0 | - | Yes | 未连接完整 ReferenceColor 输入时的参考 CIE b* 黄蓝轴色度分量（负值偏蓝，正值偏黄）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待执行 ROI 颜色统计或色差测量的输入图像（支持 CV_8U / CV_16U / CV_32F 的单通道灰度、BGR 或 BGRA 图像）。 |
| `ReferenceColor` | 参考颜色 | `Any` | No | 标准参考 Lab 颜色（支持含 L/A/B 键的字典或长度为 3 的 double[]/float[] 数组）；未提供时回退使用 RefL/RefA/RefB 参数。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `LabMean` | Lab 均值 | `Any` | ROI 像素转换至 CIE L*a*b* 空间的均值字典（Dictionary<string, object>，含 L、A、B 浮点分量）；HsvStats 模式下为空字典。 |
| `ReferenceLab` | 参考 Lab | `Any` | 参与色差对比的参考 CIE L*a*b* 字典（Dictionary<string, object>，含 L、A、B 分量）；HsvStats 模式下为空字典。 |
| `DeltaE` | 色差 DeltaE | `Float` | ROI 平均 Lab 颜色与参考颜色之间的色差值（ΔE76 或 ΔE00）；HsvStats 模式下为 NaN。 |
| `HueMean` | 色调均值 | `Float` | HsvStats 模式下有效彩色像素的圆周矢量平均色调角（deg，范围 0°~360°）；无有效像素或 LabDeltaE 模式下为 NaN。 |
| `SaturationMean` | 饱和度均值 | `Float` | HsvStats 模式下 ROI 像素的平均饱和度百分比（范围 0~100）；LabDeltaE 模式下为 NaN。 |
| `ValueMean` | 明度均值 | `Float` | HsvStats 模式下 ROI 像素的平均明度百分比（范围 0~100）；LabDeltaE 模式下为 NaN。 |
| `HueValid` | 色调有效 | `Boolean` | 指示 HsvStats 模式下是否存在满足最小饱和度与明度门限（S≥12/255 且 V≥12/255）的有效色调像素。 |
| `Image` | 结果图像 | `Image` | 共享引用的输入原图零拷贝视图（ImageWrapper 共享视图）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `DeltaEMethod` | metadata; - | visible: -; hidden: ALL(MeasurementMode != LabDeltaE) | enabled: -; disabled: ALL(MeasurementMode != LabDeltaE) | ALL(MeasurementMode != LabDeltaE) | - | - | `COLOR_MEAS_LAB_PARAMS_ONLY_IN_LAB_MODE` |
| `RefA` | metadata; - | visible: -; hidden: ALL(MeasurementMode != LabDeltaE) | enabled: -; disabled: ALL(MeasurementMode != LabDeltaE) | ALL(MeasurementMode != LabDeltaE) | - | ReferenceColor | `COLOR_MEAS_LAB_PARAMS_ONLY_IN_LAB_MODE` |
| `RefB` | metadata; - | visible: -; hidden: ALL(MeasurementMode != LabDeltaE) | enabled: -; disabled: ALL(MeasurementMode != LabDeltaE) | ALL(MeasurementMode != LabDeltaE) | - | ReferenceColor | `COLOR_MEAS_LAB_PARAMS_ONLY_IN_LAB_MODE` |
| `RefL` | metadata; - | visible: -; hidden: ALL(MeasurementMode != LabDeltaE) | enabled: -; disabled: ALL(MeasurementMode != LabDeltaE) | ALL(MeasurementMode != LabDeltaE) | - | ReferenceColor | `COLOR_MEAS_LAB_PARAMS_ONLY_IN_LAB_MODE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3, 4 | Exact support is declared for CV_8U, CV_16U, and CV_32F grayscale/BGR/BGRA inputs. | C1/C4 convert to 3-channel BGR preserving depth; fixed physical sRGB domain scaling without dynamic range stretching. | Passthrough shared view preserves source depth and channels; color metrics are double precision. | CV_8U uses [0,255], CV_16U uses [0,65535], and CV_32F uses [0.0,1.0] physical sRGB domain. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Signed integer and 64-bit float depths do not have a verified sRGB colorimetric input contract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_NUMERICAL_ORACLE` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Two-channel images have no defined BGR/grayscale colorimetric interpretation. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_NUMERICAL_ORACLE` |
| `Image` | Default | CV_8UC3, CV_16UC3 | Verified 8-bit, 16-bit unsigned, and 32-bit float grayscale, BGR, and BGRA color-measurement inputs. | `Allowed` | `VerifiedSupport` | C1 -> BGR and C4 -> BGR preserving source depth; physical sRGB scaling (/255 for 8U, /65535 for 16U, [0,1] for 32F). | Passthrough shared view preserves source depth and channels; scalar color metrics are double precision. | CV_8U uses [0,255], CV_16U uses [0,65535], and CV_32F uses [0.0,1.0] sRGB domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Default | CV_32FC3 | Verified 8-bit, 16-bit unsigned, and 32-bit float grayscale, BGR, and BGRA color-measurement inputs. | `Allowed` | `VerifiedSupport` | C1 -> BGR and C4 -> BGR preserving source depth; physical sRGB scaling (/255 for 8U, /65535 for 16U, [0,1] for 32F). | Passthrough shared view preserves source depth and channels; scalar color metrics are double precision. | CV_8U uses [0,255], CV_16U uses [0,65535], and CV_32F uses [0.0,1.0] sRGB domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Default | CV_8UC1, CV_8UC4, CV_16UC1, CV_16UC4 | Verified 8-bit, 16-bit unsigned, and 32-bit float grayscale, BGR, and BGRA color-measurement inputs. | `Allowed` | `VerifiedConversion` | C1 -> BGR and C4 -> BGR preserving source depth; physical sRGB scaling (/255 for 8U, /65535 for 16U, [0,1] for 32F). | Passthrough shared view preserves source depth and channels; scalar color metrics are double precision. | CV_8U uses [0,255], CV_16U uses [0,65535], and CV_32F uses [0.0,1.0] sRGB domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |
| `Image` | Default | CV_32FC1, CV_32FC4 | Verified 8-bit, 16-bit unsigned, and 32-bit float grayscale, BGR, and BGRA color-measurement inputs. | `Allowed` | `VerifiedConversion` | C1 -> BGR and C4 -> BGR preserving source depth; physical sRGB scaling (/255 for 8U, /65535 for 16U, [0,1] for 32F). | Passthrough shared view preserves source depth and channels; scalar color metrics are double precision. | CV_8U uses [0,255], CV_16U uses [0,65535], and CV_32F uses [0.0,1.0] sRGB domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_NUMERICAL_ORACLE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`50D23474D0FDEA7D27C837EAD5DF6C2BABB4CC60BD75EDA2084CD78983B650F5`
- `type:ClearVision.Product.Infrastructure.ImageProcessing.CieLabConverter`
- `type:ClearVision.Product.Infrastructure.Operators.ColorMeasurementCore`
- `type:ClearVision.Product.Infrastructure.Operators.ColorMeasurementImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.MeasurementStatisticsHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Confidence` | `Float` | 源码通过顶层输出字典索引赋值写入。 |
| `DeltaESampleCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `DeltaEStdDev` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `DeltaEStdError` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `HueCircularStdDeg` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `HueStdErrorDeg` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `LabStdDev` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `MeasurementUncertainty` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `SampleCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `StatusCode` | `String` | 源码通过顶层输出字典索引赋值写入。 |
| `StatusMessage` | `String` | 源码通过顶层输出字典索引赋值写入。 |
| `UncertaintyPx` | `Float` | 源码通过顶层输出字典索引赋值写入。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W_roi * H_roi)（ROI 像素单遍遍历与等步长色差抽样） |
| 典型耗时 (Typical Latency) | 常规 200×200 ROI 约 0.5~2.5 ms |
| 内存特征 (Memory Profile) | O(U)（8 位 Lab 模式下 U 为 ROI 内唯一颜色缓存项数，高深位 Lab/HSV 模式 O(1) 零中间缓冲，原图共享视图零拷贝直通） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 10 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：注塑件、印刷品、涂装表面或指示灯在固定 ROI 内相对标准色板的 CIEDE2000 色差检验。
- 适合 (Suitable)：彩色线序、色环或药片分类所需的抗 0°/360° 环绕跳变圆周平均色调与饱和度统计。
- 不适合 (Not Suitable)：未经白平衡锁定与固定光源标定的开放自然光场景绝对色度计量。
- 不适合 (Not Suitable)：ROI 内同时包含大面积背景杂色与细小目标、未做前景掩膜分割的混合区域平均测色。

## 已知限制 / Known Limitations
1. BGR 转 CIE Lab 默认按标准 sRGB/D65 假设转换（CV_32F 按 [0,1] 物理域解释），高精度绝对色度测量需配合工业相机色彩标定。
2. HsvStats 模式下当全部像素饱和度或明度低于 12/255（如纯黑、纯白、中性灰）时，HueValid 输出 false 且 HueMean 为 NaN。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 2.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
