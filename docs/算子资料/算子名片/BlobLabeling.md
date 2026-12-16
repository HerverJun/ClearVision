# Blob分类标注 / BlobLabeling

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `BlobLabelingOperator` |
| 枚举值 (Enum) | `OperatorType.BlobLabeling` |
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
该算子用于按面积、圆度、宽高比或位置对 Blob/连通区域分类，输出标签列表并可绘制标签。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `连通域特征区间分级与标签着色` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：显式连入上游 Blobs 端口时严格隔离 ThresholdMode 参数并校验字典有限性与几何正值（非法输入立即失败关闭）；未连接 Blobs 时将 8U/16U/32F（1/3/4 通道）图像转为单通道并校验有限性，Otsu 模式归一化至 8 位工作域分割、InputBinary 模式直接提取非零前景掩膜，采用零矩/零周长安全回退提取连通域特征后按 JSON 闭区间或内置规则分级，并在标准 CV_8UC3 画布上按确定性 FNV-1a 颜色绘制标注。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Blobs`。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `BlobLabelingCore(TryResolveParameters / TryParseThresholds / TryParseBlobInput / EvaluateBlobs) + DetectBlobsFromImage(ConvertSingleChannelToByte -> ApplyOtsu / Cv2.Compare -> Cv2.FindContours) + EnsureBgr8VisualizationCanvas`
- `Cv2.Compare`
- `Cv2.FindContours`
- `Cv2.CheckRange`
- `Cv2.DrawContours`
- `Cv2.Rectangle`
- `Cv2.PutText`
- `Cv2.ContourArea`
- `Cv2.ArcLength`
- `Cv2.BoundingRect`
- `Cv2.Moments`
- `OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `OperatorImageDepthHelper.ConvertSingleChannelToByte`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `LabelBy` | 标注依据 | `enum` | Area | Area/面积；Circularity/圆度；AspectRatio/宽高比；Position/垂直位置 | Yes | 用于匹配阈值区间或内置规则的主分类特征（Position 模式按质心垂直坐标 CenterY 分区）。 |
| `Thresholds` | 阈值组 | `string` | [] | - | Yes | 自定义分类区间 JSON 数组（元素含 Name、Min、Max，闭区间匹配）；为空数组时回退内置默认分档（如 Small/Medium/Large）。 |
| `DrawLabels` | 绘制标签 | `bool` | true | - | Yes | 是否在输出图像上按类别确定性哈希颜色绘制目标轮廓（或外接矩形框）及类别名称文本。 |
| `ThresholdMode` | 图像输入模式 | `enum` | Otsu | Otsu/原图自动分割；InputBinary/前景掩码 | Yes | 仅在未连接 Blobs 时使用。原图按亮目标自动分割；掩码中非零像素为前景。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 用于绘制分类标注框/轮廓的底图（支持 CV_8U / CV_16U / CV_32F 的 1/3/4 通道输入）；当未连接 Blobs 端口时，亦作为自动提取外轮廓连通域的数据源。 |
| `Blobs` | Blob结果列表 | `BlobList` | No | BlobAnalysis.Blobs 输出的 Blob 结果列表；不是 Contour 或 Region。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 标注图像 | `Image` | 开启标签绘制时叠加类别颜色轮廓/外接框与类别文本的 8 位 BGR 结果图像（关闭时为 8 位 BGR 底图副本）。 |
| `Labels` | 分类标签列表 | `Any` | 每个有效 Blob 的分类结果字典列表（List<Dictionary<string, object>>，含 Index、Label、Area、Circularity、AspectRatio、CenterX、CenterY）。 |
| `Count` | 分类数量 | `Integer` | 参与分类并输出标签的连通区域总数量（面积 > 0 的有效条目数）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `ThresholdMode` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | Blobs | `BLOB_LABELING_THRESHOLD_MODE_BYPASSED_WHEN_BLOBS_CONNECTED` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U | 1, 3, 4 | Verified support for 8U/16U/32F grayscale, BGR, and BGRA inputs. | Explicit color-to-gray conversion and per-image affine range quantization to CV_8UC1 for Otsu segmentation and CV_8UC3 visualization. | Visualization Image output is always CV_8UC3. | 8-bit 0..255 working domain for Otsu; exact non-zero foreground comparison for InputBinary. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC3 | Input serves as visualization base and (when Blobs port is disconnected) is converted to single-channel grayscale for Otsu quantization or non-zero binary mask extraction. | `Allowed` | `VerifiedSupport` | C1/C4 -> CV_8UC3 visualization canvas; non-8U gray -> per-image affine range quantization to CV_8UC1 for Otsu (InputBinary compares exact non-zero foreground). | Visualization Image output is always CV_8UC3; Labels and Count are geometric classification summaries. | 8-bit 0..255 working domain for Otsu segmentation and visualization; InputBinary treats any non-zero pixel as foreground. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | Input serves as visualization base and (when Blobs port is disconnected) is converted to single-channel grayscale for Otsu quantization or non-zero binary mask extraction. | `Allowed` | `VerifiedConversion` | C1/C4 -> CV_8UC3 visualization canvas; non-8U gray -> per-image affine range quantization to CV_8UC1 for Otsu (InputBinary compares exact non-zero foreground). | Visualization Image output is always CV_8UC3; Labels and Count are geometric classification summaries. | 8-bit 0..255 working domain for Otsu segmentation and visualization; InputBinary treats any non-zero pixel as foreground. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | Input serves as visualization base and (when Blobs port is disconnected) is converted to single-channel grayscale for Otsu quantization or non-zero binary mask extraction. | `Allowed` | `VerifiedConversion` | C1/C4 -> CV_8UC3 visualization canvas; non-8U gray -> per-image affine range quantization to CV_8UC1 for Otsu (InputBinary compares exact non-zero foreground). | Visualization Image output is always CV_8UC3; Labels and Count are geometric classification summaries. | 8-bit 0..255 working domain for Otsu segmentation and visualization; InputBinary treats any non-zero pixel as foreground. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout for blob classification and BGR visualization. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native OpenCV processing. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Unsupported bit depth for blob segmentation and 8-bit BGR label rendering. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native OpenCV processing. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`3BDB41B831365DD50EB9FD51C7C328823796F4FF9411329B9C74CA7ECF90CFB4`
- `type:ClearVision.Product.Infrastructure.Operators.BlobLabelingCore`
- `type:ClearVision.Product.Infrastructure.Operators.BlobLabelingImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.BlobSegmentation`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 连接上游 Blobs 时为 O(N*T)；图像自提取时为 O(W*H + N*T)（N 为目标数，T 为自定义阈值档数） |
| 典型耗时 (Typical Latency) | 连接上游 Blobs 时 < 1 ms；1080p 图像自提取模式约 2~6 ms |
| 内存特征 (Memory Profile) | O(W*H + N) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 7 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：对 BlobAnalysis 输出的缺陷或零件按面积大小、圆度高低、长宽形态或上下工位分区进行自动分级打标。
- 适合 (Suitable)：需要直观生成不同等级颜色编码标注图与分类统计清单的质检分选环节。
- 不适合 (Not Suitable)：基于多维非线性特征组合的高维统计分类或复杂纹理缺陷分类（应改用机器学习或深度学习分类算子）。

## 已知限制 / Known Limitations
1. Position 分类模式仅依据质心垂直坐标 CenterY（默认按图像高度三等分为 Top/Middle/Bottom），不区分水平 X 坐标。
2. 连接上游 Blobs 字典时不包含原始轮廓点集，绘制标注将使用轴对齐外接矩形框代替精确轮廓线。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-16 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
