# 二值图转区域 / BinaryImageToRegion

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `BinaryImageToRegionOperator` |
| 枚举值 (Enum) | `OperatorType.BinaryImageToRegion` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `SegmentationAndRegion` |
| 分类 (Category) | 分割与区域 |
| 分类顺序 (CategoryOrder) | 3 |
| 版本 (Version) | `1.2.0` |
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
该算子用于将二值图、掩膜或灰度阈值结果转换为像素区域 Region，供区域形态学和区域布尔算子使用。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `二值掩膜转游程编码区域` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：通过纯托管 BinaryImageToRegionCore 严格解析 ForegroundMode/Invert 并在 NonZero 模式下物理隔离忽略 Threshold；运行时校验 28 变体精确图像契约并对 CV_32F/CV_64F 执行 Cv2.CheckRange 拦截非有限值；使用 Cv2.Compare 在 8U/16U/32F/64F 全位深上直接生成标准 CV_8UC1 二值掩膜，经 ArrayPool 租借缓冲单遍线性扫描编码为 RLE Region，并基于 8 位 BGR 可视化画布叠加半透明绿色预览图。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 3 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `EnsureSingleChannelGray -> Cv2.CheckRange(32F/64F) -> Cv2.Compare(CV_8UC1) -> Cv2.BitwiseNot(可选) -> BinaryImageToRegionCore.BuildRegionFromBinaryMask8U -> EnsureBgr8VisualizationCanvas`
- `Cv2.CheckRange`
- `Cv2.Compare`
- `Cv2.BitwiseNot`
- `Cv2.MinMaxLoc`
- `Cv2.AddWeighted`
- `Cv2.PutText`
- `Cv2.Split`
- `Cv2.Add`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `OperatorImageDepthHelper.EnsureBgrColor`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ForegroundMode` | Foreground Mode | `enum` | NonZero | NonZero/非零像素；Threshold/大于等于阈值 | Yes | 前景判定模式：NonZero 将所有灰度 > 0 的像素视为前景，Threshold 将灰度 >= Threshold 的像素视为前景。 |
| `Threshold` | 阈值 | `int` | 1 | [0, 255] | Yes | 在 Threshold 模式下生效的前景最小灰度阈值（0~255，灰度 >= 该值的像素归入区域；设为 0 时全图像素均归入前景）。 |
| `Invert` | Invert Foreground | `bool` | false | - | Yes | 是否在生成游程编码 Region 前反转前景与背景极性（开启后提取原背景像素构成区域）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 二值图/掩膜 | `Image` | Yes | 待转换的二值图、掩膜或灰度阈值图像。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Region` | 像素区域 | `Region` | 由前景像素生成的 Region/像素区域，可直接连接区域形态学算子。 |
| `Image` | 可视化图像 | `Image` | Region 叠加显示结果，仅用于预览与参考。 |
| `Area` | 区域面积 | `Integer` | Region 包含的前景像素数量。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `Threshold` | metadata; - | visible: -; hidden: ALL(ForegroundMode != Threshold) | enabled: -; disabled: ALL(ForegroundMode != Threshold) | ALL(ForegroundMode != Threshold) | - | - | `BINARY_IMAGE_TO_REGION_THRESHOLD_ONLY_WHEN_THRESHOLD_MODE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:12, Rejected:16, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F, CV_64F | CV_8U, CV_16U, CV_32F, CV_64F | 1, 3, 4 | Exact support for CV_8U/CV_16U/CV_32F/CV_64F with 1, 3, or 4 channels (12 allowed, 16 rejected, 0 unknown). | Multi-channel inputs convert to single-channel gray and compare via Cv2.Compare directly into a CV_8UC1 binary mask; Threshold maps linearly into the native source range for non-8U inputs. | Output Region is pure managed RLE; visualization output Image is CV_8UC3. | Native source pixel domain; non-finite values in CV_32F/CV_64F inputs are rejected fail-closed. | RejectNonFiniteFor32FAnd64F | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | CV_8U/CV_16U/CV_32F/CV_64F with 1, 3, or 4 channels are converted to single-channel gray and compared via Cv2.Compare directly into a CV_8UC1 binary mask for RLE region encoding. | `Allowed` | `VerifiedSupport` | Multi-channel inputs convert via BGR2GRAY/BGRA2GRAY without losing source depth prior to Cv2.Compare; CV_8UC1 binary mask is generated directly in native range without bit-depth truncation. | Output Region is a pure managed RLE Region; visualization preview Image is always CV_8UC3. | Native source pixel domain preserved for comparison; floating-point CV_32F/CV_64F inputs reject NaN and Infinity fail-closed. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | CV_8U/CV_16U/CV_32F/CV_64F with 1, 3, or 4 channels are converted to single-channel gray and compared via Cv2.Compare directly into a CV_8UC1 binary mask for RLE region encoding. | `Allowed` | `VerifiedSupport` | Multi-channel inputs convert via BGR2GRAY/BGRA2GRAY without losing source depth prior to Cv2.Compare; CV_8UC1 binary mask is generated directly in native range without bit-depth truncation. | Output Region is a pure managed RLE Region; visualization preview Image is always CV_8UC3. | Native source pixel domain preserved for comparison; floating-point CV_32F/CV_64F inputs reject NaN and Infinity fail-closed. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC3, CV_32SC4 | Signed integer depths CV_8S, CV_16S, and CV_32S are not supported by BinaryImageToRegion. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_8SC2, CV_16UC2, CV_16SC2, CV_32SC2, CV_32FC2, CV_64FC2 | Two-channel images are outside the supported BinaryImageToRegion contract (supported: 1, 3, 4 channels). | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`29414A5FAFCCC4413C4DF1FF491637110FA0DB87492A2640DBB87B748F404B31`
- `source:ClearVision.Product/src/ClearVision.Product.Core/ValueObjects/Region.cs`
- `type:ClearVision.Product.Infrastructure.Operators.BinaryImageToRegionCore`
- `type:ClearVision.Product.Infrastructure.Operators.BinaryImageToRegionImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `RunCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H) |
| 典型耗时 (Typical Latency) | 1080p 图像通常 2~5 ms（含彩色可视化叠加） |
| 内存特征 (Memory Profile) | O(W*H + R)（R 为水平游程数量） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 7 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：将上游阈值分割、边缘或掩膜图像转换为紧凑的 RLE Region，供区域形态学与区域布尔运算使用。
- 适合 (Suitable)：需要精确统计前景像素面积并获取可视化区域覆盖预览的桥接节点。
- 不适合 (Not Suitable)：未经平滑的强椒盐噪声图像（会产生大量零散单像素游程，增加下游区域运算开销）。
- 不适合 (Not Suitable)：需要直接输出多连通域独立特征列表的场景（应改用 BlobAnalysis 算子）。

## 已知限制 / Known Limitations
1. Threshold 参数仅在 ForegroundMode=Threshold 时生效；高深位图像按源值域比例映射阈值并直接输出 CV_8UC1 掩膜。
2. 每次执行均会绘制 CV_8UC3 彩色叠加可视化图，纯后台无界面链路仍有可视化分配开销。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.2.0 | 2026-12-24 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
