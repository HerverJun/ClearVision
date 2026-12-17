# 颜色分析 / ColorDetection

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ColorDetectionOperator` |
| 枚举值 (Enum) | `OperatorType.ColorDetection` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `FeatureExtraction` |
| 分类 (Category) | 特征提取 |
| 分类顺序 (CategoryOrder) | 4 |
| 版本 (Version) | `2.1.0` |
| 生命周期 (Lifecycle) | 实验 `Experimental` |
| 生命周期说明 (Lifecycle Note) | 颜色检查多模式仍处于工业化验证阶段，阈值和白平衡策略需按现场样本确认。 |
| 默认隐藏 (Default Hidden) | No |
| AI 默认推荐 (Default AI Recommendation) | Yes |
| AI 必须披露状态 (Requires Disclosure) | Yes |
| Execution | `Implemented` |
| AlgorithmQuality | `Unknown` |
| ProductionReadiness | `Experimental` |
| FieldValidation | `NotValidated` |
| Quality Evidence Refs |  |
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Experimental`, `color-inspection`, `experimental`, `industrial-remediation`, `分类:FeatureExtraction`, `分类显示:特征提取`, `生命周期:Experimental`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于对图像执行平均色、主色和范围分析，并支持 HSV 区间检查与 Lab DeltaE 色差分析。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多色彩空间统计、确定性K-Means++主色与CIEDE2000色差分析` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：将准入图像（CV_8U/CV_16U/CV_32F 的 1/3/4 通道）按物理 sRGB 量纲固定比例缩放至 CV_8UC3 并裁剪有效 ROI 后按活跃模式隔离分派：Average 计算 HSV/Lab 空间均值；Dominant 对大 ROI 按面积插值降采样至不超过 64×64（小 ROI 保持真实像素不放大）后执行纯托管确定性加权 K-Means++ 与 Lloyd 聚类提取主色比例；Range/HsvInspection 支持跨 0°/180° 色相环绕掩膜统计覆盖率；LabDeltaE 基于精确 sRGB->CIE Lab 转换计算 ROI 平均色与参考色的 CIE76 或 CIEDE2000 色差，并全程附带灰世界白平衡偏差诊断。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`ReferenceColor`。
- 参数解析覆盖 18 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `ColorDetectionCore(TryResolveParameters/ExtractDominantColors/TryResolveReferenceLab) -> Cv2.CvtColor(BGR2HSV/BGR2Lab) -> Cv2.Mean / Cv2.InRange / CieLabConverter.ComputeMeanLabBgr8U -> ColorDifference.DeltaE00`
- `Cv2.CvtColor`
- `Cv2.Mean`
- `Cv2.InRange`
- `Cv2.Rectangle`
- `Cv2.PutText`
- `Cv2.Resize`
- `Cv2.CountNonZero`
- `Cv2.BitwiseAnd`
- `Cv2.AddWeighted`
- `Cv2.CheckRange`
- `Cv2.BitwiseOr`
- `OperatorImageDepthHelper.EnsureBgrColor`
- `OperatorExecutionOutput.Success(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ColorSpace` | 颜色空间 | `enum` | HSV | HSV/HSV圆柱色彩空间；Lab/CIE Lab均匀感知色空间 | Yes | Average 与 Range 模式使用的目标色彩空间（HsvInspection 固定用 HSV，Dominant 固定用 BGR，LabDeltaE 固定用 CIE Lab）。 |
| `AnalysisMode` | 分析模式 | `enum` | Average | Average/平均颜色统计（兼容）；Dominant/K-Means主色提取（兼容）；Range/颜色区间占比（兼容）；HsvInspection/HSV色相环绕区间检测；LabDeltaE/CIE Lab色差检验 | Yes | 颜色分析工作模式：支持均值统计、确定性 K-Means 主色聚类、HSV 环绕区间覆盖率检验或相对于参考色的 Lab DeltaE 色差计算。 |
| `HueLow` | H下限 | `int` | 0 | [0, 255] | Yes | HSV 模式下色相 H（0~180，若大于 H 上限则自动启用跨 0° 红色环绕匹配）或 Lab Range 模式下第一通道（0~255，须不大于上限）的下限。 |
| `HueHigh` | H上限 | `int` | 180 | [0, 255] | Yes | HSV 模式下色相 H（0~180）或 Lab Range 模式下第一通道（0~255）的上限。 |
| `SatLow` | S下限 | `int` | 50 | [0, 255] | Yes | HSV 模式下饱和度 S（0~255）或 Lab Range 模式下第二通道的下限（须不大于 S 上限）。 |
| `SatHigh` | S上限 | `int` | 255 | [0, 255] | Yes | HSV 模式下饱和度 S（0~255）或 Lab Range 模式下第二通道的上限。 |
| `ValLow` | V下限 | `int` | 50 | [0, 255] | Yes | HSV 模式下明度 V（0~255）或 Lab Range 模式下第三通道的下限（须不大于 V 上限）。 |
| `ValHigh` | V上限 | `int` | 255 | [0, 255] | Yes | HSV 模式下明度 V（0~255）或 Lab Range 模式下第三通道的上限。 |
| `DominantK` | 主色数量K | `int` | 3 | [1, 10] | Yes | Dominant 主色提取模式下确定性 K-Means 聚类的主色簇数量上限 K（1~10 个，可视化最多绘制前 5 名色条）。 |
| `DeltaEMethod` | DeltaE方法 | `enum` | CIEDE2000 | CIE76/CIE76欧氏色差；CIEDE2000/CIEDE2000工业感知色差 | Yes | LabDeltaE 模式下的色差度量公式：CIEDE2000 修正了人眼色度非均匀性，更贴合工业印刷与表面涂装质检标准。 |
| `RefL` | 参考L | `double` | 0 | - | Yes | LabDeltaE 模式下的标准参考色明度分量 L*（通常 0~100；未连接 ReferenceColor 端口时需同时提供 RefL/RefA/RefB）。 |
| `RefA` | 参考A | `double` | 0 | - | Yes | LabDeltaE 模式下的标准参考色红绿轴色度分量 a*（正值偏红，负值偏绿）。 |
| `RefB` | 参考B | `double` | 0 | - | Yes | LabDeltaE 模式下的标准参考色黄蓝轴色度分量 b*（正值偏黄，负值偏蓝）。 |
| `RoiX` | ROIX | `int` | 0 | - | Yes | 颜色分析感兴趣区域左上角水平坐标（px，超出图像边界部分会自动裁剪）。 |
| `RoiY` | ROIY | `int` | 0 | - | Yes | 颜色分析感兴趣区域左上角垂直坐标（px，超出图像边界部分会自动裁剪）。 |
| `RoiW` | ROI宽 | `int` | 0 | - | Yes | 颜色分析感兴趣区域宽度（px，设为 0 时自动延伸至图像右边界）。 |
| `RoiH` | ROI高 | `int` | 0 | - | Yes | 颜色分析感兴趣区域高度（px，设为 0 时自动延伸至图像下边界）。 |
| `WhiteBalanceTolerance` | 白平衡容差 | `double` | 12 | [0, 255] | Yes | 灰世界白平衡诊断的 BGR 三通道均值最大极差容差（0~255 灰度级，超过该容差则标记白平衡状态为 Suspect）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待分析的彩色或灰度图像（支持 CV_8U / CV_16U / CV_32F 的单通道灰度、BGR 或 BGRA 图像，内部按物理 sRGB 满量程统一转换为 CV_8UC3 处理）。 |
| `ReferenceColor` | 参考颜色 | `Any` | No | 可选的 Lab 参考标准色输入（仅在 LabDeltaE 模式下优先于 RefL/RefA/RefB 参数生效，支持长度为 3 的有限 double[]/float[] 或同时含 L/A/B 键的字典；显式传入残缺值时直接失败关闭）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 绘制了黄色 ROI 边框及均值/主色比例条/覆盖率/DeltaE 标注文本的可视化 BGR 图像（固定 CV_8UC3）。 |
| `ColorInfo` | 颜色信息 | `Any` | 汇总当前模式核心结果的字典对象（包含 Mode、AnalysisMode、ColorSpace、PrimaryData、WhiteBalanceStatus 等键值）。 |
| `AnalysisMode` | 分析模式 | `String` | 实际归一化的颜色分析模式名称字符串（Average、Dominant、Range、HsvInspection 或 LabDeltaE）。 |
| `ColorSpace` | 颜色空间 | `String` | 本次分析实际采用的颜色空间标识字符串（HSV、Lab 或主色聚类模式下的 BGR）。 |
| `DeltaE` | 色差值DeltaE | `Float` | LabDeltaE 模式下 ROI 平均 Lab 色与参考标准色之间的感知色差值（其余模式下固定输出 0.0）。 |
| `Coverage` | 覆盖率 | `Float` | Range 或 HsvInspection 模式下落入目标颜色区间内的像素占比（0~1；其余全区域统计模式固定输出 1.0）。 |
| `WhiteBalanceStatus` | 白平衡状态 | `String` | 基于灰度世界假设的 ROI 通道均衡状态评估结果（通道均值极差 <= 容差时为 Balanced，否则为 Suspect）。 |
| `MeanColor` | 平均颜色 | `Any` | ROI（或区间掩膜内）的平均颜色分量字典（依模式包含 Hue/Saturation/Value、L/a/b、Channel1~3，主色模式下为占比第一的主色字典）。 |
| `DominantColors` | 主颜色 | `Any` | Dominant 模式下按像素占比降序排列的主色字典列表（含 Rank、Percentage、B、G、R、Hex；其余模式下为空数组）。 |
| `Diagnostics` | 诊断信息 | `Any` | 颜色分析诊断元数据字典（包含裁剪后 ROI 坐标尺寸、灰世界通道极差、BGR 三通道均值及 LabDeltaE 参考色详情）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `ColorSpace` | metadata; - | visible: -; hidden: ALL(AnalysisMode != Average && AnalysisMode != Range) | enabled: -; disabled: ALL(AnalysisMode != Average && AnalysisMode != Range) | ALL(AnalysisMode != Average && AnalysisMode != Range) | - | - | `COLOR_DET_COLOR_SPACE_ONLY_IN_AVERAGE_OR_RANGE` |
| `DeltaEMethod` | metadata; - | visible: -; hidden: ALL(AnalysisMode != LabDeltaE) | enabled: -; disabled: ALL(AnalysisMode != LabDeltaE) | ALL(AnalysisMode != LabDeltaE) | - | - | `COLOR_DET_LAB_PARAMS_ONLY_IN_LAB_DELTA_E_MODE` |
| `DominantK` | metadata; - | visible: -; hidden: ALL(AnalysisMode != Dominant) | enabled: -; disabled: ALL(AnalysisMode != Dominant) | ALL(AnalysisMode != Dominant) | - | - | `COLOR_DET_DOMINANT_K_ONLY_IN_DOMINANT_MODE` |
| `HueHigh` | metadata; - | visible: -; hidden: ALL(AnalysisMode != Range && AnalysisMode != HsvInspection) | enabled: -; disabled: ALL(AnalysisMode != Range && AnalysisMode != HsvInspection) | ALL(AnalysisMode != Range && AnalysisMode != HsvInspection) | - | - | `COLOR_DET_RANGE_THRESHOLDS_ONLY_IN_RANGE_OR_HSV` |
| `HueLow` | metadata; - | visible: -; hidden: ALL(AnalysisMode != Range && AnalysisMode != HsvInspection) | enabled: -; disabled: ALL(AnalysisMode != Range && AnalysisMode != HsvInspection) | ALL(AnalysisMode != Range && AnalysisMode != HsvInspection) | - | - | `COLOR_DET_RANGE_THRESHOLDS_ONLY_IN_RANGE_OR_HSV` |
| `RefA` | metadata; - | visible: -; hidden: ALL(AnalysisMode != LabDeltaE) | enabled: -; disabled: ALL(AnalysisMode != LabDeltaE) | ALL(AnalysisMode != LabDeltaE) | - | ReferenceColor | `COLOR_DET_LAB_PARAMS_ONLY_IN_LAB_DELTA_E_MODE` |
| `RefB` | metadata; - | visible: -; hidden: ALL(AnalysisMode != LabDeltaE) | enabled: -; disabled: ALL(AnalysisMode != LabDeltaE) | ALL(AnalysisMode != LabDeltaE) | - | ReferenceColor | `COLOR_DET_LAB_PARAMS_ONLY_IN_LAB_DELTA_E_MODE` |
| `RefL` | metadata; - | visible: -; hidden: ALL(AnalysisMode != LabDeltaE) | enabled: -; disabled: ALL(AnalysisMode != LabDeltaE) | ALL(AnalysisMode != LabDeltaE) | - | ReferenceColor | `COLOR_DET_LAB_PARAMS_ONLY_IN_LAB_DELTA_E_MODE` |
| `SatHigh` | metadata; - | visible: -; hidden: ALL(AnalysisMode != Range && AnalysisMode != HsvInspection) | enabled: -; disabled: ALL(AnalysisMode != Range && AnalysisMode != HsvInspection) | ALL(AnalysisMode != Range && AnalysisMode != HsvInspection) | - | - | `COLOR_DET_RANGE_THRESHOLDS_ONLY_IN_RANGE_OR_HSV` |
| `SatLow` | metadata; - | visible: -; hidden: ALL(AnalysisMode != Range && AnalysisMode != HsvInspection) | enabled: -; disabled: ALL(AnalysisMode != Range && AnalysisMode != HsvInspection) | ALL(AnalysisMode != Range && AnalysisMode != HsvInspection) | - | - | `COLOR_DET_RANGE_THRESHOLDS_ONLY_IN_RANGE_OR_HSV` |
| `ValHigh` | metadata; - | visible: -; hidden: ALL(AnalysisMode != Range && AnalysisMode != HsvInspection) | enabled: -; disabled: ALL(AnalysisMode != Range && AnalysisMode != HsvInspection) | ALL(AnalysisMode != Range && AnalysisMode != HsvInspection) | - | - | `COLOR_DET_RANGE_THRESHOLDS_ONLY_IN_RANGE_OR_HSV` |
| `ValLow` | metadata; - | visible: -; hidden: ALL(AnalysisMode != Range && AnalysisMode != HsvInspection) | enabled: -; disabled: ALL(AnalysisMode != Range && AnalysisMode != HsvInspection) | ALL(AnalysisMode != Range && AnalysisMode != HsvInspection) | - | - | `COLOR_DET_RANGE_THRESHOLDS_ONLY_IN_RANGE_OR_HSV` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3, 4 | Exact support is declared for CV_8U, CV_16U, and CV_32F grayscale, BGR, and BGRA inputs. | C1/C4 convert to 3-channel BGR with fixed physical sRGB domain scaling (/255 for 8U, /65535 for 16U, [0.0,1.0]*255 clamped for 32F) to CV_8UC3 without dynamic range stretching. | Image output is always CV_8UC3; coverage, DeltaE, and color metrics are double precision. | CV_8U uses [0,255], CV_16U uses [0,65535], and CV_32F uses [0.0,1.0] physical sRGB domain; HSV/Lab thresholds operate on the scaled 8-bit BGR working image. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Signed integer and 64-bit float depths do not have a verified sRGB color-detection input contract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Two-channel images have no defined BGR/grayscale colorimetric interpretation. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3 | Verified 8-bit, 16-bit unsigned, and 32-bit float grayscale, BGR, and BGRA color-analysis inputs. | `Allowed` | `VerifiedSupport` | C1/C4 convert to 3-channel BGR; physical sRGB domain scaling (/255 for 8U, /65535 for 16U, [0.0,1.0]*255 clamped for 32F) to CV_8UC3. | Image output is always CV_8UC3; scalar color metrics are double precision. | CV_8U uses [0,255], CV_16U uses [0,65535], and CV_32F uses [0.0,1.0] physical sRGB domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | Verified 8-bit, 16-bit unsigned, and 32-bit float grayscale, BGR, and BGRA color-analysis inputs. | `Allowed` | `VerifiedConversion` | C1/C4 convert to 3-channel BGR; physical sRGB domain scaling (/255 for 8U, /65535 for 16U, [0.0,1.0]*255 clamped for 32F) to CV_8UC3. | Image output is always CV_8UC3; scalar color metrics are double precision. | CV_8U uses [0,255], CV_16U uses [0,65535], and CV_32F uses [0.0,1.0] physical sRGB domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | Verified 8-bit, 16-bit unsigned, and 32-bit float grayscale, BGR, and BGRA color-analysis inputs. | `Allowed` | `VerifiedConversion` | C1/C4 convert to 3-channel BGR; physical sRGB domain scaling (/255 for 8U, /65535 for 16U, [0.0,1.0]*255 clamped for 32F) to CV_8UC3. | Image output is always CV_8UC3; scalar color metrics are double precision. | CV_8U uses [0,255], CV_16U uses [0,65535], and CV_32F uses [0.0,1.0] physical sRGB domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`F0A68EA3EFC67BA9BC7ACB2BCDAE83C14FDBD9C47908A24A05DFBD31C512B974`
- `type:ClearVision.Product.Infrastructure.ImageProcessing.CieLabConverter`
- `type:ClearVision.Product.Infrastructure.ImageProcessing.ColorDifference`
- `type:ClearVision.Product.Infrastructure.Operators.ColorDetectionCore`
- `type:ClearVision.Product.Infrastructure.Operators.ColorDetectionImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | Average/Range/HsvInspection/LabDeltaE 为 O(W_roi*H_roi)；Dominant 降采样后为 O(min(W_roi*H_roi, 4096) + U*K*Iter) |
| 典型耗时 (Typical Latency) | 1080p ROI 常规均值/区间/色差模式约 1~5 ms；Dominant 确定性主色聚类约 0.5~3 ms |
| 内存特征 (Memory Profile) | O(W*H) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：注塑件、印刷品、药片、线序或指示灯的颜色混料防错（HSV 覆盖率）与涂装批次色差量化检验（Lab CIEDE2000）。
- 适合 (Suitable)：包装或组件表面的确定性主色调占比提取与现场光源偏色（白平衡状态）快速自检。
- 不适合 (Not Suitable)：未经标定光源与固定白平衡锁定的相机环境下的跨机台高精度绝对色度计量。
- 不适合 (Not Suitable)：纯色测试目标（灰世界白平衡假设会将高饱和纯色目标的正常通道极差误判为 Suspect）。

## 已知限制 / Known Limitations
1. 16U 与 32F 输入按固定物理 sRGB 满量程（/65535 与 [0,1]*255 钳位）归一化至 8 位 BGR 工作域进行阈值分割、聚类与可视化渲染。
2. Average 与 Range 模式的 Lab 转换调用 8 位量化 BGR2Lab（L/a/b 缩放至 0~255），而 LabDeltaE 模式使用标准 CIE Lab 浮点量纲（L*∈[0,100]），二者数值不可直接混用。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 2.1.0 | 2026-12-16 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
