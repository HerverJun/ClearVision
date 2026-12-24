# 结果输出 / ResultOutput

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ResultOutputOperator` |
| 枚举值 (Enum) | `OperatorType.ResultOutput` |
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
该算子用于汇总检测结果并输出，支持 JSON/CSV/Text 格式，可选保存到文件。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `工位多路结果汇聚、有界集合归一化渲染与安全防注入文本导出` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：合并并引用安全地透传 Image、Result、Text、Data 及其他动态输入键（仅对 4 个声明端口做大小写归一化与重复冲突拦截，保留全部上游动态键）；将检测列表、坐标点及图像尺寸元数据归一化为可序列化快照（对超长集合按上限截断并标记 OmittedCount，带深度限制与循环引用保护），渲染为缩进 JSON、防公式注入的 CSV 或键值对纯文本，开启 SaveToFile 时委托存储服务落盘（磁盘异常降级记录 SaveError 而不阻塞主流程输出）。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Image`、`Result`、`Text`、`Data`。
- 参数解析覆盖 3 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `ResultOutputCore.NormalizeForExport 有界集合截断 + JsonSerializer / CsvSanitizer.FormatField + IResultOutputStorage.Save`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Format` | 输出格式 | `enum` | JSON | JSON/JSON结构化；CSV/CSV表格；Text/纯文本 | Yes | 汇总结果文本的序列化格式：缩进 JSON、Key/Value 双列防注入 CSV 或按行拼接的键值对纯文本。 |
| `SaveToFile` | 保存到文件 | `bool` | false | - | Yes | 是否同时通过内部结果输出存储服务将本次格式化后的汇总文本持久化落盘。 |
| `MaxFormattedCollectionItems` | 最大格式化集合项数 | `int` | 256 | [1, 10000] | Yes | 格式化导出列表或检测框集合时保留的最大元素条数（1~10000），超出部分自动截断并附带 TotalCount 与 OmittedCount。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 图像 | `Image` | No | 可选的结果可视化图像（如带检测框的标注图），自动增加引用计数供 UI 画布呈现。 |
| `Result` | 结果 | `Any` | No | 可选的核心业务判定结果（如 OK/NG 结论、布尔状态或检测列表）。 |
| `Text` | 文本 | `String` | No | 可选的自定义摘要文本；在 Text 格式模式下非空时直接作为主格式化输出文本。 |
| `Data` | 数据 | `Any` | No | 可选的附加结构化测量数据字典、坐标或统计负载。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Output` | 输出 | `Any` | 按 Format 渲染生成的汇总文本字符串；当无任何可格式化字段时按 Result/Data/Text/Image 优先级回退透传。 |
| `Image` | 图像 | `Image` | 原样引用透传的输入结果图像（未连接 Image 输入时不包含此输出键）。 |
| `Result` | 结果 | `Any` | 原样透传的 Result 输入值（未连接 Result 输入时不包含此输出键）。 |
| `Text` | 文本 | `String` | 上游传入的 Text 文本；若上游未传入 Text 则自动填充本次渲染生成的格式化汇总字符串。 |
| `Data` | 数据 | `Any` | 原样透传的 Data 附加数据（未连接 Data 输入时不包含此输出键）。 |
| `FilePath` | 文件路径 | `String` | 启用 SaveToFile 后由内部结果存储服务落盘生成的实际文件路径（未启用或写入降级失败时为空或缺失）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `SaveToFile` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | output_file | - | `RESULT_OUTPUT_OPTIONAL_INTERNAL_FILE_WRITE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | 1, 3, 4 | Admits native industrial image depths (CV_8U, CV_16U, CV_16S, CV_32F, CV_64F) for 1, 3 and 4 channels on optional Image passthrough port. | None | Preserve admitted input depth and channel count. | Lossless reference-counted passthrough; reject NaN/Infinity for floating-point variants. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | CV_8S and CV_32S depths are not admitted by ResultOutput image passthrough. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | ResultOutput passes through 1/3/4-channel images natively via ImageWrapper.AddRef() while preserving depth and channel count. | `Allowed` | `VerifiedSupport` | None | Preserve admitted input depth and channel count. | Lossless reference-counted passthrough without implicit depth scaling; non-finite values rejected for CV_32F/CV_64F. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | ResultOutput passes through 1/3/4-channel images natively via ImageWrapper.AddRef() while preserving depth and channel count. | `Allowed` | `VerifiedSupport` | None | Preserve admitted input depth and channel count. | Lossless reference-counted passthrough without implicit depth scaling; non-finite values rejected for CV_32F/CV_64F. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout for ResultOutput image passthrough. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`F1C8C4FD501AF663B7B817CA04BF79305B5028C98A877AE884E6A667D274813E`
- `source:ClearVision.Product/src/ClearVision.Product.Application/Exports/CsvSanitizer.cs`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.ResultOutputCore`
- `type:ClearVision.Product.Infrastructure.Operators.ResultOutputImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `SaveError` | `String` | 源码通过顶层输出字典索引赋值写入。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(M)，M 为参与格式化导出的字段与受限集合元素总数（单集合上限 MaxFormattedCollectionItems） |
| 典型耗时 (Typical Latency) | 纯内存汇总 < 0.5 ms；开启文件落盘通常 1~8 ms |
| 内存特征 (Memory Profile) | O(M) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 3 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：作为视觉检测工作流的汇聚终点节点，统一向上位机 UI 看板、运行日志与运行包导出工位最终结果及结果图。
- 适合 (Suitable)：生成防超大列表爆内存、防 CSV 表格公式注入的标准归档摘要快照。
- 不适合 (Not Suitable)：需要自定义指定落盘文件路径与文件名模板的定制化报表导出（应使用文本保存 TextSave 算子）。
- 不适合 (Not Suitable)：要求磁盘写入失败时立即令整个工位流程报错中断的强事务归档（本算子对本地落盘异常采用软降级告警策略）。

## 已知限制 / Known Limitations
1. 格式化文本导出会自动跳过顶层 Image 二进制像素数据（嵌套的 ImageWrapper 仅导出宽高与通道数元数据）。
2. 当 SaveToFile=true 但文件系统不可写时，算子仍返回成功并将 FilePath 置空、在输出字典附加 SaveError 错误说明。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-24 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
