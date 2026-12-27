# 颜色空间转换 / ColorConversion

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ColorConversionOperator` |
| 枚举值 (Enum) | `OperatorType.ColorConversion` |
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
该算子用于BGR/BGRA/RGBA/GRAY/HSV/Lab/YUV等颜色空间转换。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `图像颜色空间映射转换` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：将配置的 ConversionCode 按大小写无关（含 UI 选项管道后缀）严格解析为 OpenCV ColorConversionCodes 规范，执行前显式校验输入图像实际通道数、每个转换方向允许的精确位深集合（线性/通道重排/灰度/YUV/XYZ 支持 CV_8U/CV_16U/CV_32F，非线性感知空间 HSV/Lab/HLS 严格限制为 CV_8U/CV_32F）以及 CV_32F 非有限值（NaN/±Infinity），再调用 Cv2.CvtColor 执行逐像素原生位深变换并附加输出元数据。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 2 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `ColorConversionCore.TryParseParameters -> ColorConversionCore.TryValidateImageInput -> Cv2.CheckRange(32F) -> Cv2.CvtColor`
- `Cv2.CheckRange`
- `Cv2.CvtColor`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ConversionCode` | 转换类型 | `enum` | BGR2GRAY | BGR2GRAY/BGR转灰度；BGRA2BGR/BGRA转BGR；RGBA2BGR/RGBA转BGR；BGRA2GRAY/BGRA转灰度；RGBA2GRAY/RGBA转灰度；BGR2BGRA/BGR转BGRA；BGR2RGBA/BGR转RGBA；BGR2HSV/BGR转HSV；HSV2BGR/HSV转BGR；BGR2Lab/BGR转Lab；Lab2BGR/Lab转BGR；BGR2YUV/BGR转YUV；YUV2BGR/YUV转BGR；GRAY2BGR/灰度转BGR；BGR2RGB/BGR转RGB；RGB2BGR/RGB转BGR；BGR2XYZ/BGR转XYZ；XYZ2BGR/XYZ转BGR；BGR2HLS/BGR转HLS；HLS2BGR/HLS转BGR | Yes | 指定源空间到目标空间的转换编码（如 BGR2GRAY、BGRA2BGR、BGRA2GRAY、BGR2HSV、BGR2Lab、GRAY2BGR 等），决定色彩映射公式与输出通道数。 |
| `SourceChannels` | 源通道数 | `int` | 3 | [1, 4] | Yes | 输入图像的通道数声明提示（合法值 1、3 或 4），运行期依据输入图像真实通道数严格校验转换兼容性。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待转换颜色空间的源图像，其真实通道数（1/3/4 通道）与位深（线性/通道/灰度/YUV/XYZ 支持 CV_8U/CV_16U/CV_32F，HSV/Lab/HLS 支持 CV_8U/CV_32F）需符合所选转换方向。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 输出图像 | `Image` | 转换到目标颜色空间后的输出图像，保持输入位深，通道数随目标空间变化（灰度为 1 通道，BGR/RGB/HSV/Lab/HLS/XYZ/YUV 为 3 通道，BGRA/RGBA 为 4 通道）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `ConversionCode` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `COLOR_CONV_CODE_REQUIRED` |
| `SourceChannels` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `COLOR_CONV_SOURCE_CHANNELS_DECLARATIVE_HINT` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3, 4 | Exact support is declared for CV_8U, CV_16U, and CV_32F 1/3/4-channel images matching the selected ConversionCode; HSV/Lab/HLS conversions enforce CV_8U or CV_32F at runtime. | None; ColorConversion maps pixels directly at native bit depth without implicit bit-depth quantization or dynamic-range normalization. | Preserves admitted input bit depth with output channel count determined by the target color space (1, 3, or 4 channels). | Native OpenCV CvtColor numeric domain per bit depth and color space without implicit intensity stretching. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_16UC1, CV_16UC3, CV_16UC4 | Admitted when actual source channel count matches ConversionCode (C1 for GRAY2BGR; C4 for BGRA2BGR/RGBA2BGR/BGRA2GRAY/RGBA2GRAY; C3 for remaining modes) and ConversionCode belongs to linear/channel/grayscale/YUV/XYZ spaces; nonlinear perceptual spaces (BGR2HSV/HSV2BGR/BGR2Lab/Lab2BGR/BGR2HLS/HLS2BGR) restrict runtime depth to CV_8U and CV_32F and fail closed with IMAGE_MODE_DEPTH_UNSUPPORTED on CV_16U. | `Allowed` | `VerifiedSupport` | None; direct native bit-depth color space mapping via OpenCV CvtColor without implicit depth downsampling or dynamic-range stretching. | Preserves admitted source bit depth (CV_8U, CV_16U for linear/channel/grayscale/YUV/XYZ conversions, or CV_32F) with target space channel count (C1, C3, or C4). | Native OpenCV CvtColor numeric domain (CV_8U: 0..255 with Hue 0..180 and CIE Lab byte offset; CV_16U: 0..65535 for linear/channel/grayscale/YUV/XYZ modes; CV_32F: nominal 0..1 RGB/BGR domain with Hue 0..360 deg and CIE L* 0..100). | `Any` | `IMAGE_MODE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4 | Admitted when actual source channel count matches ConversionCode (C1 for GRAY2BGR; C4 for BGRA2BGR/RGBA2BGR/BGRA2GRAY/RGBA2GRAY; C3 for remaining modes) with native bit-depth color space transformation. | `Allowed` | `VerifiedSupport` | None; direct native bit-depth color space mapping via OpenCV CvtColor without implicit depth downsampling or dynamic-range stretching. | Preserves admitted source bit depth (CV_8U, CV_16U for linear/channel/grayscale/YUV/XYZ conversions, or CV_32F) with target space channel count (C1, C3, or C4). | Native OpenCV CvtColor numeric domain (CV_8U: 0..255 with Hue 0..180 and CIE Lab byte offset; CV_16U: 0..65535 for linear/channel/grayscale/YUV/XYZ modes; CV_32F: nominal 0..1 RGB/BGR domain with Hue 0..360 deg and CIE L* 0..100). | `Any` | `IMAGE_CHANNEL_MISMATCH` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | Admitted when actual source channel count matches ConversionCode (C1 for GRAY2BGR; C4 for BGRA2BGR/RGBA2BGR/BGRA2GRAY/RGBA2GRAY; C3 for remaining modes) with native bit-depth color space transformation. | `Allowed` | `VerifiedSupport` | None; direct native bit-depth color space mapping via OpenCV CvtColor without implicit depth downsampling or dynamic-range stretching. | Preserves admitted source bit depth (CV_8U, CV_16U for linear/channel/grayscale/YUV/XYZ conversions, or CV_32F) with target space channel count (C1, C3, or C4). | Native OpenCV CvtColor numeric domain (CV_8U: 0..255 with Hue 0..180 and CIE Lab byte offset; CV_16U: 0..65535 for linear/channel/grayscale/YUV/XYZ modes; CV_32F: nominal 0..1 RGB/BGR domain with Hue 0..360 deg and CIE L* 0..100). | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Signed integer (CV_8S/CV_16S/CV_32S) and 64-bit floating-point (CV_64F) depths are unsupported by OpenCV CvtColor and fail closed. | `Rejected` | `VerifiedRejection` | None | No output; rejected before color space conversion. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout; ColorConversion requires 1-channel grayscale, 3-channel color, or 4-channel color-with-alpha matching ConversionCode. | `Rejected` | `VerifiedRejection` | None | No output; rejected before color space conversion. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`21D9BB1853C681C2B4991D48D4C4F47F1A04CF17D3BE5B545C0B7448F146C83C`
- `type:ClearVision.Product.Infrastructure.Operators.ColorConversionCore`
- `type:ClearVision.Product.Infrastructure.Operators.ColorConversionImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W×H×C) |
| 典型耗时 (Typical Latency) | 纯逐像素查表或矩阵乘加运算，百万像素图像在 CPU 上耗时通常小于 2 毫秒 |
| 内存特征 (Memory Profile) | O(W×H×C_out) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 7 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：边缘检测、阈值分割或模板匹配前将 3/4 通道彩色图像（BGR/BGRA/RGBA）转换为单通道灰度图像或 3 通道 BGR 图像
- 适合 (Suitable)：颜色分选、色差检测或色相分割前将 BGR 图像转换至 HSV、Lab、HLS、XYZ 或 YUV 空间解耦亮度与色度
- 不适合 (Not Suitable)：需要 ICC 设备特性文件校准的高精度印刷色彩管理转换
- 不适合 (Not Suitable)：输入图像实际通道数或位深与转换代码源格式不匹配（如对单通道灰度图执行 BGR2HSV，或对 CV_16U 图像执行 BGR2HSV/BGR2Lab/BGR2HLS）

## 已知限制 / Known Limitations
1. 未知转换代码、非有限浮点像素或源图像实际通道数/位深与所选转换方向不匹配时将直接失败关闭，不会静默回退默认转换
2. SourceChannels 参数仅作参数配置合法性校验（1/3/4），执行期依据输入图像真实通道数严格校验
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
