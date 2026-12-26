# 区域补集 / RegionComplement

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `RegionComplementOperator` |
| 枚举值 (Enum) | `OperatorType.RegionComplement` |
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
该算子用于相对于图像尺寸计算区域补集。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `纯托管有界游程编码区域补集计算` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：将输入区域的水平游程按目标宽高域裁剪至 [0, width-1] × [0, height-1]，按行排序并先执行线性区间归并消除重叠/相邻游程，再基于归并后的无重叠前景游程精确累加 ClippedInputArea 并发射未被覆盖的间隙游程与空白整行；可选参考图经 28 变体契约准入转为有界 CV_8UC3 画布并直接按 RLE 游程着色渲染，避免 ToMat() OOM。
- 先校验必填输入：`Region`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`ImageWidth`、`ImageHeight`、`Image`。
- 参数解析覆盖 2 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `RegionComplementCore（TryNormalizeInputPorts / TryValidateParameters / TryResolveDomainPlan / TryComputeComplement / CreatePreviewCanvasPlan / TryClipRunToViewport）+ OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `Cv2.CheckRange`
- `Cv2.Resize`
- `Cv2.PutText`
- `Cv2.Split`
- `Cv2.Add`
- `Cv2.MinMaxLoc`
- `Cv2.Compare`
- `OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `OperatorImageDepthHelper.EnsureBgrColor`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ImageWidth` | 图像宽度 | `int` | 0 | [0, 32768] | Yes | 可选的全集域水平像素宽度（px，0 表示自动：优先采用输入端口或参考图宽度，否则按区域外接框加边距回退）。 |
| `ImageHeight` | 图像高度 | `int` | 0 | [0, 32768] | Yes | 可选的全集域垂直像素高度（px，0 表示自动：优先采用输入端口或参考图高度，否则按区域外接框加边距回退）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Region` | 输入区域 | `Region` | Yes | 待求补集的源像素区域（RLE Region）。 |
| `ImageWidth` | 图像宽度 | `Integer` | No | 可选的全集域水平像素宽度（px）；若同时连接了参考图像，显式传入的正整数宽度会覆盖参考图宽度。 |
| `ImageHeight` | 图像高度 | `Integer` | No | 可选的全集域垂直像素高度（px）；若未提供且无参考图像，默认取输入区域边界框底边加 10 px。 |
| `Image` | 参考图像（可选） | `Image` | No | 可选参考图像，用于在未显式指定 ImageWidth/ImageHeight 时自动提取全集图像宽高尺寸。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Region` | 补集区域 | `Region` | 有界图像矩形域内不属于输入区域的所有背景像素构成的补集 Region。 |
| `Image` | 可视化图像 | `Image` | 黑底或参考图可视化预览图（蓝色半透明填充表示原输入区域，绿色着色与文字表示补集区域及面积）。 |
| `Area` | 补集面积 | `Integer` | 补集 Region 包含的像素总面积（像素²，等于有界总面积减去边界内原区域面积）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U | 1, 3, 4 | Exact support for CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown). | Optional reference image supplies fallback width/height and visualization background; never alters explicit domain bounds. | Output Image is a bounded CV_8UC3 canvas with viewport-clipped RLE overlay; output Region is computed purely in managed RLE space. | Non-finite values in CV_32F/CV_64F optional reference images are rejected fail-closed. | RejectNonFiniteFor32FAnd64F | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8SC1, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC3, CV_32SC4 | CV_8S and CV_32S depths are not supported for the RegionComplement optional reference image. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are accepted as an optional reference image to derive domain width/height and build a CV_8UC3 visualization canvas. | `Allowed` | `VerifiedSupport` | Optional reference image supplies fallback domain dimensions when ImageWidth/ImageHeight are omitted and provides the BGR8 visualization background. | Output Image is a bounded CV_8UC3 visualization canvas with original and complement RLE regions overlaid. | Native depth domain admitted; floating-point 32F/64F reference images reject NaN and Infinity fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are accepted as an optional reference image to derive domain width/height and build a CV_8UC3 visualization canvas. | `Allowed` | `VerifiedSupport` | Optional reference image supplies fallback domain dimensions when ImageWidth/ImageHeight are omitted and provides the BGR8 visualization background. | Output Image is a bounded CV_8UC3 visualization canvas with original and complement RLE regions overlaid. | Native depth domain admitted; floating-point 32F/64F reference images reject NaN and Infinity fail-closed. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_8SC2, CV_16UC2, CV_16SC2, CV_32SC2, CV_32FC2, CV_64FC2 | Two-channel images are outside the supported RegionComplement optional reference image contract (supported: 1, 3, 4 channels). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`B3BA3CE69C247C525DC78D96CE6E34A1976AFDA49542F890FE1311BF9E0CF667`
- `source:ClearVision.Product/src/ClearVision.Product.Core/ValueObjects/Region.cs`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`
- `type:ClearVision.Product.Infrastructure.Operators.RegionComplementCore`
- `type:ClearVision.Product.Infrastructure.Operators.RegionComplementImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `ClippedInputArea` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `FillRatio` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `InputArea` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `ProcessingTimeMs` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `TotalArea` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(R log R + H + K)（R 为输入游程数，H 为图像高度，K 为输出补集游程数） |
| 典型耗时 (Typical Latency) | 100 组合成黄金基准样本实测平均 0.186 ms，最大 4.522 ms |
| 内存特征 (Memory Profile) | O(R + H + K) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 7 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：在已知图像宽高域内构建背景区域掩膜，或将目标前景反转为屏蔽区后的剩余待检 ROI。
- 不适合 (Not Suitable)：缺少明确有限图像尺寸边界的无界几何补集计算。

## 已知限制 / Known Limitations
1. 显式传入的 ImageWidth/ImageHeight 必须为 [1, 32768] 范围内的严格正整数，非法值直接 Fail-Closed 报错。
2. 未提供宽高且无参考图时，非空区域按外接框右下角加 10 px 回退（使用 long 防溢出，结果 <= 0 时回退默认 100），空区域回退默认 100×100。
3. 超出目标宽高边界（负坐标或越界）的输入游程会在求补前被裁剪或忽略。
4. 可视化预览画布最大尺寸钳位为 4096×4096 px，超出部分仅缩放预览显示，不影响输出 Region 与面积精度。
5. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
6. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
7. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
