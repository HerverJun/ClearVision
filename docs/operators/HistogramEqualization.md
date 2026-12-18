# 直方图均衡化 / HistogramEqualization

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `HistogramEqualizationOperator` |
| 枚举值 (Enum) | `OperatorType.HistogramEqualization` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `ImagePreprocessing` |
| 分类 (Category) | 图像预处理 |
| 分类顺序 (CategoryOrder) | 2 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:ImagePreprocessing`, `分类显示:图像预处理`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于支持全局直方图均衡与 CLAHE，用于增强图像对比度。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `全局直方图均衡化与自适应局部直方图均衡化` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：按源图像原生位深精准路由：CV_8U 采用 256 级精确 CDF 或局部网格 CLAHE（多通道亮度模式 Global 走 YUV-Y、CLAHE 走 Lab-L）；CV_16U 全程保持 65536 级全量程 CDF 或 OpenCV 原生 16 位 CLAHE（多通道亮度模式走无损支持 16U 的 YCrCb-Y），彻底消除 8 位往返量化阶梯；CV_32F 前置拒绝非有限值并在保留源值域/常规浮点域下执行高分辨率连续插值 CDF 或双线性网格浮点 CLAHE（多通道亮度模式走双精度 BT.601 YCrCb-Y）；零动态范围平坦常值通道自动退化为恒等映射不坍缩为全黑 0；4 通道输入始终无损剥离并原样恢复原始位深 Alpha 通道。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `HistogramEqualizationCore / Cv2.CreateCLAHE / CLAHE.Apply / Cv2.CvtColor`
- `Cv2.CreateCLAHE`
- `Cv2.CvtColor`
- `Cv2.Split`
- `Cv2.ExtractChannel`
- `Cv2.MinMaxLoc`
- `Cv2.Merge`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Method` | 方法 | `enum` | Global | Global/全局均衡化；CLAHE/CLAHE自适应 | Yes | 直方图均衡化算法：Global 执行整图累积分布直方图均衡，CLAHE 执行限幅局部网格自适应直方图均衡。 |
| `ClipLimit` | 裁剪限制 | `double` | 2 | [0, 100] | Yes | 仅 CLAHE 模式生效的局部直方图对比度裁剪上限（范围 0.0~100.0），用于抑制局部平坦背景的噪声放大。 |
| `TileGridSize` | 网格大小 | `int` | 8 | [1, 64] | Yes | 仅 CLAHE 模式生效的正方形局部网格行列划分数量（范围 1~64，兼容旧流程 TileSize 参数）。 |
| `ApplyToEachChannel` | 逐通道处理 | `bool` | false | - | Yes | 彩色图像处理策略：false 时仅增强亮度分量（8U Global 在 YUV-Y、8U CLAHE 在 Lab-L、16U/32F 在 YCrCb-Y）以保色，true 时对各色彩通道独立均衡（4 通道始终保留原 Alpha）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待增强对比度的源图像，原生支持 CV_8U、CV_16U（65536 级）与有限值 CV_32F 的单通道灰度或 3/4 通道彩色图像。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 输出图像 | `Image` | 直方图均衡化后的输出图像，原位保持输入图像的分辨率、通道数、位深与第 4 通道 Alpha（平坦常值图像保持原值不变）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3, 4 | Admits CV_8U, CV_16U, and CV_32F images with 1, 3, or 4 channels at native precision without 8-bit quantization loss. | No cross-depth byte down-quantization; 3/4-channel luminance equalization uses YUV/Lab (CV_8U) or YCrCb (CV_16U/CV_32F) while keeping Alpha untouched. | Preserve admitted source depth and channel count. | Native 8-bit [0..255], full 16-bit [0..65535], and domain-preserving floating-point histogram equalization; flat constant images remain unchanged. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_16UC1 | CV_8U (256-bin), CV_16U (65536-bin native full-scale), and CV_32F (continuous interpolated CDF / CLAHE) execute without 8-bit round-trip truncation; flat constant channels remain identity; 4-channel inputs preserve Alpha untouched. | `Allowed` | `VerifiedSupport` | Single-channel and per-channel modes equalize directly in native bit depth; 3/4-channel luminance mode converts BGR via YUV/Lab (CV_8U) or YCrCb (CV_16U/CV_32F) and preserves 4th-channel Alpha untouched. | Preserve admitted source depth (CV_8U, CV_16U, or CV_32F) and channel count (1, 3, or 4). | Native 8-bit [0..255], full 16-bit [0..65535], and domain-preserving floating-point CDF domain; zero-dynamic-range constant channels preserve original constant intensity. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1 | CV_8U (256-bin), CV_16U (65536-bin native full-scale), and CV_32F (continuous interpolated CDF / CLAHE) execute without 8-bit round-trip truncation; flat constant channels remain identity; 4-channel inputs preserve Alpha untouched. | `Allowed` | `VerifiedSupport` | Single-channel and per-channel modes equalize directly in native bit depth; 3/4-channel luminance mode converts BGR via YUV/Lab (CV_8U) or YCrCb (CV_16U/CV_32F) and preserves 4th-channel Alpha untouched. | Preserve admitted source depth (CV_8U, CV_16U, or CV_32F) and channel count (1, 3, or 4). | Native 8-bit [0..255], full 16-bit [0..65535], and domain-preserving floating-point CDF domain; zero-dynamic-range constant channels preserve original constant intensity. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | CV_8U (256-bin), CV_16U (65536-bin native full-scale), and CV_32F (continuous interpolated CDF / CLAHE) execute without 8-bit round-trip truncation; flat constant channels remain identity; 4-channel inputs preserve Alpha untouched. | `Allowed` | `VerifiedConversion` | Single-channel and per-channel modes equalize directly in native bit depth; 3/4-channel luminance mode converts BGR via YUV/Lab (CV_8U) or YCrCb (CV_16U/CV_32F) and preserves 4th-channel Alpha untouched. | Preserve admitted source depth (CV_8U, CV_16U, or CV_32F) and channel count (1, 3, or 4). | Native 8-bit [0..255], full 16-bit [0..65535], and domain-preserving floating-point CDF domain; zero-dynamic-range constant channels preserve original constant intensity. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC3, CV_32FC4 | CV_8U (256-bin), CV_16U (65536-bin native full-scale), and CV_32F (continuous interpolated CDF / CLAHE) execute without 8-bit round-trip truncation; flat constant channels remain identity; 4-channel inputs preserve Alpha untouched. | `Allowed` | `VerifiedConversion` | Single-channel and per-channel modes equalize directly in native bit depth; 3/4-channel luminance mode converts BGR via YUV/Lab (CV_8U) or YCrCb (CV_16U/CV_32F) and preserves 4th-channel Alpha untouched. | Preserve admitted source depth (CV_8U, CV_16U, or CV_32F) and channel count (1, 3, or 4). | Native 8-bit [0..255], full 16-bit [0..65535], and domain-preserving floating-point CDF domain; zero-dynamic-range constant channels preserve original constant intensity. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout; HistogramEqualization requires 1, 3, or 4 channels. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Unsupported signed integer or 64-bit floating-point image depth; admitted depths are CV_8U, CV_16U, and CV_32F. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`C317F017896F313F45F0B25109E89D6FB57DFCDF5EE753F8352715E0796B72FD`
- `type:ClearVision.Product.Infrastructure.Operators.HistogramEqualizationCore`
- `type:ClearVision.Product.Infrastructure.Operators.HistogramEqualizationImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Channels` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W×H×C) |
| 典型耗时 (Typical Latency) | 百万像素单通道或亮度通道均衡耗时约数毫秒；16U/32F 全程在原生位深直方图域直接完成无字节降级往返 |
| 内存特征 (Memory Profile) | O(W×H×C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：整体偏暗、偏亮或动态范围狭窄图像的全局对比度拉伸（Global 模式，支持 8U/16U 65536 级/32F 高精度）
- 适合 (Suitable)：光照梯度不均场景下兼顾亮部与暗部局部纹理细节增强（CLAHE 模式）
- 不适合 (Not Suitable)：需要严格保持原始色彩平衡却开启了 ApplyToEachChannel=true 的彩色检测场景（逐通道均衡会引起明显色相偏移）
- 不适合 (Not Suitable)：依赖像素绝对线性灰度比例的定量光度或密度测量任务

## 已知限制 / Known Limitations
1. 仅支持 CV_8U、CV_16U 与有限值 CV_32F 的 1/3/4 通道图像（有符号整型、CV_64F、2 通道及含 NaN/Infinity 浮点图严格失败关闭）
2. CLAHE 模式下的网格固定为 TileGridSize×TileGridSize 正方形划分（如需非对称宽高网格可使用 CLAHE增强 算子）
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-18 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
