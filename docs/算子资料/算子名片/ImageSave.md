# 图像保存 / ImageSave

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ImageSaveOperator` |
| 枚举值 (Enum) | `OperatorType.ImageSave` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `OutputAndAuxiliary` |
| 分类 (Category) | 输出与辅助 |
| 分类顺序 (CategoryOrder) | 14 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:OutputAndAuxiliary`, `分类显示:输出与辅助`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于保存检测图像到本地硬盘。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `带路径防穿越校验、位深安全编码与重名序号防覆盖保护的原子图像落盘` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：展开文件名中的时间戳与 GUID 占位符，严格拦截含目录分隔符、盘符或 .. 的非法路径穿越文件名并校验目标路径 Containment，按目标格式原生编码能力决定直接编码或安全拆通道/防溢出线性归一化转 CV_8U，先在内存完成 OpenCV 图像编码再通过同目录临时文件原子落盘。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 3 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `OpenCvSharp.Cv2.ImEncode + 临时文件原子替换 (File.Move) + 时间戳/GUID 模板渲染`
- `Cv2.ImEncode`
- `Cv2.Split`
- `Cv2.Merge`
- `Cv2.CvtColor`
- `Cv2.MinMaxLoc`
- `File.Move`
- `Directory.Exists`
- `Directory.CreateDirectory`
- `Path.GetDirectoryName`
- `Path.Combine`
- `File.WriteAllBytesAsync`
- `File.Exists`
- `File.Delete`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Directory` | 目录 | `string` | C:\ClearVision\NG_Images | - | Yes | 图像落盘保存的目标文件夹路径（必填，目录不存在时默认自动递归创建）。 |
| `FileNameTemplate` | 命名规则 | `string` | NG_{yyyyMMdd_HHmmss}_{Guid}.jpg | - | Yes | 纯文件名模板（严禁含目录分隔符），支持 {yyyyMMdd_HHmmss}、{date}、{time}、{Guid} 占位符及 .jpg/.png/.bmp/.tiff 扩展名。 |
| `Quality` | 质量 | `int` | 90 | [1, 100] | Yes | JPEG 有损压缩编码质量（范围 1~100，数值越高画质越清晰且文件越大；仅对 jpg/jpeg 扩展名生效）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 图像 | `Image` | Yes | 待编码保存到本地磁盘的输入图像（支持原图或叠加检测框后的结果图）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `FilePath` | 保存路径 | `String` | 图像写入成功后的本地磁盘完整绝对文件路径（含重名防冲突自动递增序号后的实际文件名）。 |
| `IsSuccess` | 是否成功 | `Boolean` | 图像完成编码并成功写入目标文件时输出 true。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `Directory` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | output_file | - | `IMAGE_SAVE_DIRECTORY_REQUIRED` |
| `FileName` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `IMAGE_SAVE_FILE_NAME_LEGACY_ALIAS` |
| `FileNameTemplate` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `IMAGE_SAVE_FILE_NAME_REQUIRED` |
| `FolderPath` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | output_file | - | `IMAGE_SAVE_DIRECTORY_LEGACY_ALIAS` |
| `JpegQuality` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `IMAGE_SAVE_QUALITY_LEGACY_ALIAS` |
| `Quality` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `IMAGE_SAVE_QUALITY` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | 1, 3, 4 | Admits CV_8U, CV_16U, CV_16S, CV_32F, and CV_64F for 1, 3, and 4 channels with format-aware bit-depth-safe encoding. | FormatAwareSafeEncode | Writes encoded image file to disk (PNG/TIFF preserve native supported depths; other combinations convert safely to CV_8U/BGR). | Reject NaN/Infinity for floating-point variants and reject dimensions above 32768px. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | CV_8S and CV_32S depths are not admitted by ImageSave. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | ImageSave encodes 1/3/4-channel images across CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with format-aware depth/channel safety (preserving native PNG 16U and TIFF 16U/32F, and safely converting unsupported layouts to CV_8U/BGR). | `Allowed` | `VerifiedSupport` | FormatAwareSafeEncode | Writes encoded image file in the selected format (PNG/TIFF preserve supported high depths; JPG/BMP and unsupported signed/float depths convert safely to CV_8U). | Reject non-finite values for CV_32F/CV_64F; overflow-safe linear normalization with half-range scaling for extreme CV_64F values when converting to CV_8U. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | ImageSave encodes 1/3/4-channel images across CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with format-aware depth/channel safety (preserving native PNG 16U and TIFF 16U/32F, and safely converting unsupported layouts to CV_8U/BGR). | `Allowed` | `VerifiedSupport` | FormatAwareSafeEncode | Writes encoded image file in the selected format (PNG/TIFF preserve supported high depths; JPG/BMP and unsupported signed/float depths convert safely to CV_8U). | Reject non-finite values for CV_32F/CV_64F; overflow-safe linear normalization with half-range scaling for extreme CV_64F values when converting to CV_8U. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout for ImageSave. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`7D5DDD85A27C03911C6AA77180F9F1318E565003EF7D4B2278BC21261815775D`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.ImageSaveCore`
- `type:ClearVision.Product.Infrastructure.Operators.ImageSaveImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `FileName` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `FileSize` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Format` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `Success` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W * H * C)，与图像像素总数和通道数呈线性关系，受编解码压缩与磁盘写入吞吐约束 |
| 典型耗时 (Typical Latency) | 1080p JPEG 编码落盘通常 5~25 ms；无损 PNG 通常 15~60 ms |
| 内存特征 (Memory Profile) | O(W * H * C) 编码字节缓冲区与可选临时位深转换缓冲 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 11 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：条件分支判定为 NG 后自动归档现场缺陷原图或带标注框的复判证据图。
- 适合 (Suitable)：调试采图或算法验证阶段按时间戳与唯一 GUID 批量留存测试样本集。
- 不适合 (Not Suitable)：无节流全帧率连续同步保存高分辨率无损大图（易打满磁盘 IOPS 并拖慢主检测节拍）。
- 不适合 (Not Suitable)：需要保留 16 位/32 位浮点原始科学图像深度但模板后缀设为 .jpg 或 .bmp 的场景（会自动安全归一化为 8 位）。

## 已知限制 / Known Limitations
1. FileNameTemplate 严格只允许纯文件名（不得包含子目录分隔符 /、\、盘符或 ..），目录层级必须配置在 Directory 参数中。
2. Quality 质量参数仅在最终保存格式为 .jpg / .jpeg 时生效，对 .png、.bmp 与 .tiff 格式无影响。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
6. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-24 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
