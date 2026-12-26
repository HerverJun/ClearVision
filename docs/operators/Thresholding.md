# 全局阈值处理 / Threshold

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ThresholdOperator` |
| 枚举值 (Enum) | `OperatorType.Thresholding` |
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
该算子用于执行全局阈值处理，支持二值、反二值、截断、ToZero 以及 Otsu/Triangle 自动阈值。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `契约驱动多模式全局阈值分割` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：先通过纯托管 ThresholdCore 按 InvariantCulture 严格校验阈值模式组合（支持 UseOtsu 兼容标志叠加、枚举名及带标签选项解析）与源 Mat 位深动态值域（含 CV_32F 单精度有限值溢出门禁），前后置校验浮点像素有限性，将多通道图像转为灰度并保持源位深，调用 Cv2.Threshold 执行全局固定阈值或 Otsu/Triangle 直方图自动阈值分割。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `ThresholdCore.TryResolveParameters -> ImageInputRuntimeContractEvaluator.TryValidateResolvedMode -> Cv2.CheckRange -> Cv2.CvtColor(可选) -> Cv2.Threshold`
- `Cv2.CheckRange`
- `Cv2.CvtColor`
- `Cv2.Threshold`
- `Cv2.MinMaxLoc`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Threshold` | 阈值 | `double` | 127 | - | Yes | 输入像素数值域中的阈值；合法范围在运行时按 Mat 位深校验。 |
| `MaxValue` | Max Value | `double` | 255 | - | Yes | 输出像素数值域中的最大值；合法范围在运行时按 Mat 位深校验。 |
| `Type` | Type | `enum` | 0 | 0/Binary (正向二值化)；1/Binary Inv (反向二值化)；2/Trunc (截断至阈值)；3/To Zero (低于阈值归零)；4/To Zero Inv (高于阈值归零)；8/Otsu (大津最大类间方差)；16/Triangle (三角法自动阈值) | Yes | OpenCV 全局阈值模式编码：支持固定阈值二值化/截断/归零，以及适用于双峰直方图的 Otsu 或单峰偏态直方图的 Triangle 自动阈值。 |
| `UseOtsu` | Use Otsu | `bool` | false | - | Yes | 兼容旧工程的 Otsu 标志；true 时向 Type 添加 Otsu，不覆盖基础 Binary/BinaryInv 模式。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待阈值处理的单通道灰度图或 3/4 通道彩色图（按图像契约支持 8U/16U/16S/32F/64F，自动阈值 Otsu/Triangle 受契约位深约束）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 阈值图像 | `Image` | 全局阈值分割或截断后的单通道输出图像，位深严格保持与准入灰度图一致。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `UseOtsu` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `THRESHOLD_USE_OTSU_COMPATIBILITY_ALIAS` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:20, Rejected:25, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | 1, 3, 4 | Runtime admission is selected from the exact Type/UseOtsu + Depth + Channels variant. | Color conversion only for explicitly listed variants; no implicit depth conversion. | C1 output preserving the admitted gray depth. | Native numeric domain; no implicit MinMax conversion. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Fixed | CV_16SC3, CV_16SC4, CV_64FC3, CV_64FC4 | The installed gray-conversion path does not admit these depth/channel combinations. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_MODE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | Fixed | CV_8UC1, CV_16UC1, CV_16SC1 | Type is Binary/BinaryInv/Trunc/ToZero/ToZeroInv and UseOtsu=false. | `Allowed` | `VerifiedSupport` | None | Preserve admitted input depth; output C1. | Threshold, MaxValue, and ActualThreshold use the native input numeric domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Fixed | CV_32FC1, CV_64FC1 | Type is Binary/BinaryInv/Trunc/ToZero/ToZeroInv and UseOtsu=false. | `Allowed` | `VerifiedSupport` | None | Preserve admitted input depth; output C1. | Threshold, MaxValue, and ActualThreshold use the native input numeric domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Fixed | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Type is a fixed mode; BGR/BGRA conversion is available only for 8U/16U/32F. | `Allowed` | `VerifiedConversion` | BGR/BGRA -> Gray without depth scaling. | Preserve admitted input depth; output C1. | Threshold, MaxValue, and ActualThreshold use the native input numeric domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Fixed | CV_32FC3, CV_32FC4 | Type is a fixed mode; BGR/BGRA conversion is available only for 8U/16U/32F. | `Allowed` | `VerifiedConversion` | BGR/BGRA -> Gray without depth scaling. | Preserve admitted input depth; output C1. | Threshold, MaxValue, and ActualThreshold use the native input numeric domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Otsu | CV_16SC1, CV_16SC3, CV_16SC4, CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | Otsu is verified only for CV_8U and CV_16U. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_MODE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | Otsu | CV_8UC1, CV_16UC1 | Otsu or UseOtsu with Binary/BinaryInv base mode. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray without depth scaling; C1 is native. | Preserve admitted input depth; output C1. | ActualThreshold uses the native 8U or 16U domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Otsu | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | Otsu or UseOtsu with Binary/BinaryInv base mode. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray without depth scaling; C1 is native. | Preserve admitted input depth; output C1. | ActualThreshold uses the native 8U or 16U domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Triangle | CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4, CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | Triangle is verified only for CV_8U. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_MODE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | Triangle | CV_8UC1 | Triangle with Binary/BinaryInv base mode. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray; C1 is native. | CV_8UC1. | 8-bit input domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Triangle | CV_8UC3, CV_8UC4 | Triangle with Binary/BinaryInv base mode. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray; C1 is native. | CV_8UC1. | 8-bit input domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`85FDCAFA1961916BC6F8DCFA4EF5F18212F0B41CE5A60F447D2840BB52FF4F27`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.ThresholdCore`
- `type:ClearVision.Product.Infrastructure.Operators.ThresholdImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H)（Otsu 与 Triangle 额外包含直方图遍历开销） |
| 典型耗时 (Typical Latency) | 1080p 8 位图像通常 < 1.5 ms |
| 内存特征 (Memory Profile) | O(W*H) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 9 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：光照均匀、前景与背景对比鲜明的快速全局二值化（Binary/BinaryInv）或高光限幅截断（Trunc/ToZero）。
- 适合 (Suitable)：具有典型双峰灰度直方图（Otsu）或大面积背景配窄单峰弱前景（Triangle）的无参数自动全局分割。
- 不适合 (Not Suitable)：存在强烈局部阴影、弧面反光或渐变背景照明的场景（应改用 AdaptiveThreshold 或 BlobAnalysis 局部动态阈值）。

## 已知限制 / Known Limitations
1. Otsu 仅验证准入 CV_8U/CV_16U，Triangle 仅准入 CV_8U，高深位有符号与浮点图像仅支持固定阈值模式。
2. 当传入的 Threshold 或 MaxValue 超出输入图像位深允许的值域（如 8U 下超出 0~255 或 32F 下超出单精度有限范围）时，运行时契约会直接返回失败而非静默截断。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
