# 条码识别 / CodeRecognition

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `CodeRecognitionOperator` |
| 枚举值 (Enum) | `OperatorType.CodeRecognition` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `FeatureExtraction` |
| 分类 (Category) | 特征提取 |
| 分类顺序 (CategoryOrder) | 4 |
| 版本 (Version) | `1.0.0` |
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
该算子用于一维码/二维码识别，支持 QR、Code128、DataMatrix 等多种码制。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于 ZXing 多码制灰度缓冲池条码识别` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：通过纯托管 CodeRecognitionCore 严格校验 CodeType 与 MaxResults 参数、图像尺寸预算及 28 变体输入契约；将 8U/16U/32F/64F 单/三/四通道输入统一转换为 8 位灰度（非连续 ROI 逐行安全拷贝），优先以 GlobalHistogramBinarizer 解码并自动回退 HybridBinarizer，启用 TRY_HARDER 与反色兼容（ALSO_INVERTED），在 8 位 BGR 可视化画布上按 Liang-Barsky 裁剪后的安全线段绘制绿色定位框。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 3 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `OperatorImageDepthHelper -> ArrayPool<byte>.Shared.Rent -> CodeRecognitionCore.DecodeGray8Buffer (GlobalHistogramBinarizer / HybridBinarizer fallback) -> CodeRecognitionCore.TryClipPolygonSegments`
- `Cv2.CheckRange`
- `Cv2.MinMaxLoc`
- `Cv2.Line`
- `Cv2.Split`
- `Cv2.Add`
- `Cv2.Compare`
- `OperatorImageDepthHelper.ConvertSingleChannelToByte`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `OperatorImageDepthHelper.EnsureBgrColor`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `CodeType` | 码制类型 | `enum` | All | All/全部支持码制；QR/QR二维码；Code128/Code128一维码；DataMatrix/DataMatrix二维码；EAN13/EAN-13商品条码；Code39/Code39一维码 | Yes | 限定解码器检索的目标码制：指定单一码制可显著缩短耗时并降低误识率，All 模式扫描全部 12 种常见一维/二维码。 |
| `MaxResults` | 最大结果数 | `int` | 10 | [1, 100] | Yes | 单帧图像最多返回与标注的条码结果数量上限（1~100 个，超出部分将被截断忽略）。 |
| `TimeoutMs` | 解码超时(ms) | `int` | 0 | [0, 60000] | No | 单帧条码解码超时上限（毫秒，0 表示不限超时，范围 0~60000）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待解码的单通道灰度或 3/4 通道条码/二维码图像（支持 CV_8U/CV_16U/CV_32F/CV_64F，内部统一转换为 8 位灰度缓冲解码）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 在检测到的条码定位角点之间绘制绿色连线框后的 8 位 BGR 可视化图像。 |
| `Text` | 识别内容 | `String` | 首个成功解码条码的文本字符串（未识别到任何条码时为空字符串；多码完整结果见附加输出 CodeResults）。 |
| `CodeCount` | 识别数量 | `Integer` | 当前图像中成功解码且不超过最大结果数上限的条码总数量（未识别到时为 0）。 |
| `CodeType` | 条码类型 | `String` | 首个成功解码条码的实际码制格式名称（如 QR_CODE、CODE_128、DATA_MATRIX；未识别到时为空字符串）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:12, Rejected:16, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F, CV_64F | CV_8U, CV_16U, CV_32F, CV_64F | 1, 3, 4 | Exact support for CV_8U/CV_16U/CV_32F/CV_64F with 1, 3, or 4 channels (12 allowed, 16 rejected, 0 unknown). | 3/4-channel inputs convert to grayscale luminance; CV_16U/CV_32F/CV_64F apply linear dynamic-range scaling to 8-bit luminance. | Output visualization image is CV_8UC3 BGR; decoded text, format, count, and locator points are returned in output metadata. | Non-finite values in CV_32F/CV_64F inputs are rejected fail-closed. | RejectNonFiniteFor32FAnd64F | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4 | CV_8U is decoded natively; CV_16U, CV_32F, and CV_64F are converted via linear dynamic-range scaling to 8-bit luminance for ZXing decoding. | `Allowed` | `VerifiedSupport` | Single-channel inputs are used directly; 3/4-channel inputs are converted to grayscale luminance. Non-8U depths use linear dynamic-range scaling to 8-bit luminance. | Visualization output is an 8-bit BGR image (CV_8UC3) with clipped green locator boxes; decoded payloads are returned in additional outputs. | Non-finite values (NaN/Infinity) in CV_32F and CV_64F inputs are rejected fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_16UC1, CV_16UC3, CV_16UC4 | CV_8U is decoded natively; CV_16U, CV_32F, and CV_64F are converted via linear dynamic-range scaling to 8-bit luminance for ZXing decoding. | `Allowed` | `VerifiedConversion` | Single-channel inputs are used directly; 3/4-channel inputs are converted to grayscale luminance. Non-8U depths use linear dynamic-range scaling to 8-bit luminance. | Visualization output is an 8-bit BGR image (CV_8UC3) with clipped green locator boxes; decoded payloads are returned in additional outputs. | Non-finite values (NaN/Infinity) in CV_32F and CV_64F inputs are rejected fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | CV_8U is decoded natively; CV_16U, CV_32F, and CV_64F are converted via linear dynamic-range scaling to 8-bit luminance for ZXing decoding. | `Allowed` | `VerifiedConversion` | Single-channel inputs are used directly; 3/4-channel inputs are converted to grayscale luminance. Non-8U depths use linear dynamic-range scaling to 8-bit luminance. | Visualization output is an 8-bit BGR image (CV_8UC3) with clipped green locator boxes; decoded payloads are returned in additional outputs. | Non-finite values (NaN/Infinity) in CV_32F and CV_64F inputs are rejected fail-closed. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC3, CV_32SC4 | Signed integer depths (CV_8S, CV_16S, CV_32S) are not supported by CodeRecognition. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_8SC2, CV_16UC2, CV_16SC2, CV_32SC2, CV_32FC2, CV_64FC2 | Two-channel images are outside the supported CodeRecognition contract (supported: 1, 3, 4 channels). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`752364727057381B6A694F0298374263C1824FE6E6BEA3EAD2C631577E4C94DD`
- `type:ClearVision.Product.Infrastructure.Operators.CodeRecognitionCore`
- `type:ClearVision.Product.Infrastructure.Operators.CodeRecognitionImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H + M*D)（W*H 为灰度转换与二值化开销，M 为候选码制数，D 为定位与纠错译码开销） |
| 典型耗时 (Typical Latency) | 限定单一码制 1080p 图像约 8~25 ms；All 全码制深度搜索模式约 20~80 ms |
| 内存特征 (Memory Profile) | O(W*H)（亮度缓冲由 ArrayPool 池化复用） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 7 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：工业标签、PCB 板、包装盒上的常规印刷 QR 码、Code128、Code39、EAN-13 及白底黑码/黑底白码批量读取。
- 不适合 (Not Suitable)：严重透视畸变、曲面打标、金属表面激光 DPM 点阵蚀刻或严重局部反光遮挡的疑难工业 DataMatrix 码。

## 已知限制 / Known Limitations
1. 输入图像受单边 32768 像素与总像素 100000000 预算门禁保护；不支持双通道（C2）及有符号整数位深（CV_8S/CV_16S/CV_32S）。
2. 顶层 Text 与 CodeType 端口仅输出首个条码信息，多码场景需读取附加字典中的 CodeResults 列表。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-24 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
