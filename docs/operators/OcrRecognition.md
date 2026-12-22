# OCR 识别 / OcrRecognition

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `OcrRecognitionOperator` |
| 枚举值 (Enum) | `OperatorType.OcrRecognition` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `AiInference` |
| 分类 (Category) | AI推理 |
| 分类顺序 (CategoryOrder) | 9 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:AiInference`, `分类显示:AI推理`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于识别图像中的文本内容。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于 PaddleOCR 引擎的光学字符检测与文本识别` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：校验输入端口、图像契约与尺寸边界后，对 CV_8UC1/CV_8UC3 零拷贝直通编码；对 4 通道输入通过 Cv2.Split+Cv2.Merge 丢弃 Alpha 通道；对 CV_16U/CV_16S/CV_32F/CV_64F 执行防溢出 8 位量化（含极端 CV_64F 半幅防上溢保护），随后编码为内存 JPEG 字节流并委托全局单例 OcrEngineProvider 提取并规范化文本内容。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 当前元数据未声明参数，执行逻辑主要由输入数据和源码默认策略决定。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `PrepareEncodeReady8Bit -> Cv2.ImEncode('.jpg') -> OcrEngineProvider.DetectText (PaddleOCRSharp)`
- `Cv2.ImEncode`
- `Cv2.Split`
- `Cv2.Merge`
- `Cv2.CvtColor`
- `Cv2.MinMaxLoc`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| - | - | - | - | - | - | - |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 图像 | `Image` | Yes | 待识别文字的输入图像（支持 1/3/4 通道及 CV_8U/CV_16U/CV_16S/CV_32F/CV_64F 位深，建议字符高度不低于 16 像素；非 8 位或 4 通道输入将在 JPEG 编码前自动安全转换）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Text` | 识别文本 | `String` | OCR 引擎识别并合并规范化后的文本字符串；画面中未检出任何文字时输出空字符串。 |
| `IsSuccess` | 成功 | `Boolean` | OCR 推理流程是否无异常执行完成（正常执行完成时输出 true）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | 1, 3, 4 | Admits CV_8U, CV_16U, CV_16S, CV_32F, and CV_64F for 1, 3, and 4 channels via safe 8-bit JPEG pre-encoding conversion. | PrepareEncodeReady8Bit | Emit recognized OCR Text string and IsSuccess boolean. | Preserve CV_8UC1/CV_8UC3 zero-copy; drop alpha channel via Cv2.Split+Cv2.Merge; quantize non-8U inputs safely with half-range overflow protection for extreme CV_64F. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | CV_8UC1/CV_8UC3 pass directly into Cv2.ImEncode('.jpg'); 4-channel inputs drop alpha via Cv2.Split+Cv2.Merge; 16U/16S/32F/64F inputs are overflow-safely quantized to 8-bit before JPEG encoding. | `Allowed` | `VerifiedSupport` | PrepareEncodeReady8Bit | Emit recognized OCR Text string and IsSuccess boolean. | Preserve CV_8UC1/CV_8UC3 zero-copy; map floating [0,1] inputs to [0,255] and general dynamic ranges with half-range overflow protection for extreme CV_64F. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | CV_8UC1/CV_8UC3 pass directly into Cv2.ImEncode('.jpg'); 4-channel inputs drop alpha via Cv2.Split+Cv2.Merge; 16U/16S/32F/64F inputs are overflow-safely quantized to 8-bit before JPEG encoding. | `Allowed` | `VerifiedSupport` | PrepareEncodeReady8Bit | Emit recognized OCR Text string and IsSuccess boolean. | Preserve CV_8UC1/CV_8UC3 zero-copy; map floating [0,1] inputs to [0,255] and general dynamic ranges with half-range overflow protection for extreme CV_64F. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | OCR recognition does not admit CV_8S or CV_32S image depths. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout for OCR JPEG encoding. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`AA7E08F6CF1958A6B7A0DBF677CC1ED33B32F4A51C7BCC07A6F0B407D1829194`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OcrRecognitionCore`
- `type:ClearVision.Product.Infrastructure.Operators.OcrRecognitionImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Services.OcrEngineProvider`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H + L * C)（图像预处理/编码与文本区域检测 O(W*H)，L 为检出文本行数，C 为行字符序列解码长度） |
| 典型耗时 (Typical Latency) | 约 30~180 ms（取决于图像分辨率、画面中文本行数及 CPU 线程配置） |
| 内存特征 (Memory Profile) | O(W*H)（JPEG 内存编码缓冲区、必要时的临时 8 位转换缓冲与 OCR 引擎特征图开销） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 7 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：工业铭牌、包装喷码、电子元器件丝印、物流标签等印刷体中英文及数字字符串的自动读取。
- 适合 (Suitable)：无需训练自定义模型即可快速提取画面全局文本内容的通用 OCR 场景。
- 不适合 (Not Suitable)：严重环形弯曲排布且未做极坐标展开的字符（需先经 PolarUnwrap 展开后再识别）。
- 不适合 (Not Suitable)：极低对比度点阵激光刻印或存在严重金属镜面反光截断笔画但未做形态学/滤波增强的原始图像。

## 已知限制 / Known Limitations
1. 输入图像在送入引擎前会经过内存 JPEG 编码转换，极微小字号（单字高 < 12px）建议先裁剪放大后再识别。
2. 输出端口仅返回合并后的全文字符串 Text，不单独输出每个文本框的多边形顶点坐标。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-22 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
