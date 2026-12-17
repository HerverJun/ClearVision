# 图像组合 / ImageCompose

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ImageComposeOperator` |
| 枚举值 (Enum) | `OperatorType.ImageCompose` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `ImagePreprocessing` |
| 分类 (Category) | 图像预处理 |
| 分类顺序 (CategoryOrder) | 2 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:ImagePreprocessing`, `分类显示:图像预处理`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于通过拼接、网格或通道合并方式组合多张图像。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多图画布排版拼接与多通道合并` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：收集 2~4 幅输入图像：在水平、垂直或 2 列网格模式下分配填充背景色的 CV_8UC3 目标画布，将 1/3/4 通道输入统一转为三通道 BGR 后按间距 ROI 拷贝；在通道合并模式下取前 3 幅同尺寸图像转为单通道灰度（同位深输入无损保留原位深并按同位深补黑通道，仅在输入位深不一致时统一归一化至 CV_8UC1）执行 Cv2.Merge。
- 先校验必填输入：`Image1`、`Image2`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Image3`、`Image4`。
- 参数解析覆盖 3 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `Cv2.CvtColor / Mat.CopyTo / Cv2.Merge`
- `OperatorBase.Get*Param(...)`
- `Cv2.CvtColor`
- `Cv2.Merge`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `OperatorImageDepthHelper.ConvertSingleChannelToByte`
- `OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Mode` | 模式 | `enum` | Horizontal | Horizontal/水平拼接；Vertical/垂直拼接；Grid/双列网格；ChannelMerge/多通道合并 | Yes | 组合布局方式：Horizontal 水平并排，Vertical 垂直堆叠，Grid 固定 2 列网格排列，ChannelMerge 取前 3 幅灰度合并为 BGR。 |
| `Padding` | 填充 | `int` | 0 | [0, 1000] | Yes | 水平、垂直或网格排版模式下相邻子图像之间的间隔像素宽度（单位 px，范围 0~1000；ChannelMerge 模式下忽略）。 |
| `BackgroundColor` | 背景颜色 | `string` | #000000 | - | Yes | 空间排版模式下间隔区域与尺寸留白处的填充颜色，采用 #RRGGBB 六位十六进制格式（默认 #000000 黑色）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image1` | 输入图像1 | `Image` | Yes | 参与排版或作为合并第 1 通道（B 通道）的首幅必填输入图像（支持 8U/16U/32F 1/3/4 通道）。 |
| `Image2` | 输入图像2 | `Image` | Yes | 参与排版或作为合并第 2 通道（G 通道）的第二幅必填输入图像（通道合并时尺寸须与图像1一致）。 |
| `Image3` | 输入图像3 | `Image` | No | 可选的第三幅输入图像；在通道合并模式下作为第 3 通道（R 通道），未提供时自动补全黑通道。 |
| `Image4` | 输入图像4 | `Image` | No | 可选的第四幅输入图像，参与水平、垂直或 2×2 网格排版；在 ChannelMerge 模式下被忽略。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 组合图像 | `Image` | 按所选布局模式排版拼接（CV_8UC3）或多通道合并（同位深输入无损保留原始位深的 3 通道图像，混用位深时输出 CV_8UC3）生成的输出图像。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image1` | Allowed:9, Rejected:0, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3, 4 | Supports 8U/16U/32F 1/3/4-channel inputs across spatial composition and ChannelMerge. | Homogeneous ChannelMerge preserves depth; mixed-depth ChannelMerge and spatial layouts convert to CV_8U. | 3-channel output matching native depth (homogeneous ChannelMerge) or CV_8UC3. | Homogeneous ChannelMerge preserves native intensity scale; visualization layouts map to 8-bit. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `Image2` | Allowed:9, Rejected:0, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3, 4 | Supports 8U/16U/32F 1/3/4-channel inputs across spatial composition and ChannelMerge. | Homogeneous ChannelMerge preserves depth; mixed-depth ChannelMerge and spatial layouts convert to CV_8U. | 3-channel output matching native depth (homogeneous ChannelMerge) or CV_8UC3. | Homogeneous ChannelMerge preserves native intensity scale; visualization layouts map to 8-bit. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `Image3` | Allowed:9, Rejected:0, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3, 4 | Supports 8U/16U/32F 1/3/4-channel inputs across spatial composition and ChannelMerge. | Homogeneous ChannelMerge preserves depth; mixed-depth ChannelMerge and spatial layouts convert to CV_8U. | 3-channel output matching native depth (homogeneous ChannelMerge) or CV_8UC3. | Homogeneous ChannelMerge preserves native intensity scale; visualization layouts map to 8-bit. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `Image4` | Allowed:9, Rejected:0, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3, 4 | Supports 8U/16U/32F 1/3/4-channel inputs across spatial composition and ChannelMerge. | Homogeneous ChannelMerge preserves depth; mixed-depth ChannelMerge and spatial layouts convert to CV_8U. | 3-channel output matching native depth (homogeneous ChannelMerge) or CV_8UC3. | Homogeneous ChannelMerge preserves native intensity scale; visualization layouts map to 8-bit. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image1` | Default | CV_8UC1, CV_8UC3 | ChannelMerge preserves native depth for homogeneous 8U/16U/32F inputs (and normalizes only mixed-depth inputs to 8U); spatial layout modes render onto a CV_8UC3 canvas. | `Allowed` | `VerifiedSupport` | Same-depth ChannelMerge keeps native depth after single-channel gray conversion; spatial layout modes or mixed-depth ChannelMerge normalize to CV_8U. | 3-channel output preserving native depth for homogeneous ChannelMerge, or CV_8UC3 for spatial layouts / mixed-depth merge. | Homogeneous ChannelMerge retains exact source numeric domain; spatial layouts use 8-bit visualization range. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image1` | Default | CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | ChannelMerge preserves native depth for homogeneous 8U/16U/32F inputs (and normalizes only mixed-depth inputs to 8U); spatial layout modes render onto a CV_8UC3 canvas. | `Allowed` | `VerifiedConversion` | Same-depth ChannelMerge keeps native depth after single-channel gray conversion; spatial layout modes or mixed-depth ChannelMerge normalize to CV_8U. | 3-channel output preserving native depth for homogeneous ChannelMerge, or CV_8UC3 for spatial layouts / mixed-depth merge. | Homogeneous ChannelMerge retains exact source numeric domain; spatial layouts use 8-bit visualization range. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image1` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | ChannelMerge preserves native depth for homogeneous 8U/16U/32F inputs (and normalizes only mixed-depth inputs to 8U); spatial layout modes render onto a CV_8UC3 canvas. | `Allowed` | `VerifiedConversion` | Same-depth ChannelMerge keeps native depth after single-channel gray conversion; spatial layout modes or mixed-depth ChannelMerge normalize to CV_8U. | 3-channel output preserving native depth for homogeneous ChannelMerge, or CV_8UC3 for spatial layouts / mixed-depth merge. | Homogeneous ChannelMerge retains exact source numeric domain; spatial layouts use 8-bit visualization range. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image2` | Default | CV_8UC1, CV_8UC3 | ChannelMerge preserves native depth for homogeneous 8U/16U/32F inputs (and normalizes only mixed-depth inputs to 8U); spatial layout modes render onto a CV_8UC3 canvas. | `Allowed` | `VerifiedSupport` | Same-depth ChannelMerge keeps native depth after single-channel gray conversion; spatial layout modes or mixed-depth ChannelMerge normalize to CV_8U. | 3-channel output preserving native depth for homogeneous ChannelMerge, or CV_8UC3 for spatial layouts / mixed-depth merge. | Homogeneous ChannelMerge retains exact source numeric domain; spatial layouts use 8-bit visualization range. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image2` | Default | CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | ChannelMerge preserves native depth for homogeneous 8U/16U/32F inputs (and normalizes only mixed-depth inputs to 8U); spatial layout modes render onto a CV_8UC3 canvas. | `Allowed` | `VerifiedConversion` | Same-depth ChannelMerge keeps native depth after single-channel gray conversion; spatial layout modes or mixed-depth ChannelMerge normalize to CV_8U. | 3-channel output preserving native depth for homogeneous ChannelMerge, or CV_8UC3 for spatial layouts / mixed-depth merge. | Homogeneous ChannelMerge retains exact source numeric domain; spatial layouts use 8-bit visualization range. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image2` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | ChannelMerge preserves native depth for homogeneous 8U/16U/32F inputs (and normalizes only mixed-depth inputs to 8U); spatial layout modes render onto a CV_8UC3 canvas. | `Allowed` | `VerifiedConversion` | Same-depth ChannelMerge keeps native depth after single-channel gray conversion; spatial layout modes or mixed-depth ChannelMerge normalize to CV_8U. | 3-channel output preserving native depth for homogeneous ChannelMerge, or CV_8UC3 for spatial layouts / mixed-depth merge. | Homogeneous ChannelMerge retains exact source numeric domain; spatial layouts use 8-bit visualization range. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image3` | Default | CV_8UC1, CV_8UC3 | ChannelMerge preserves native depth for homogeneous 8U/16U/32F inputs (and normalizes only mixed-depth inputs to 8U); spatial layout modes render onto a CV_8UC3 canvas. | `Allowed` | `VerifiedSupport` | Same-depth ChannelMerge keeps native depth after single-channel gray conversion; spatial layout modes or mixed-depth ChannelMerge normalize to CV_8U. | 3-channel output preserving native depth for homogeneous ChannelMerge, or CV_8UC3 for spatial layouts / mixed-depth merge. | Homogeneous ChannelMerge retains exact source numeric domain; spatial layouts use 8-bit visualization range. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image3` | Default | CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | ChannelMerge preserves native depth for homogeneous 8U/16U/32F inputs (and normalizes only mixed-depth inputs to 8U); spatial layout modes render onto a CV_8UC3 canvas. | `Allowed` | `VerifiedConversion` | Same-depth ChannelMerge keeps native depth after single-channel gray conversion; spatial layout modes or mixed-depth ChannelMerge normalize to CV_8U. | 3-channel output preserving native depth for homogeneous ChannelMerge, or CV_8UC3 for spatial layouts / mixed-depth merge. | Homogeneous ChannelMerge retains exact source numeric domain; spatial layouts use 8-bit visualization range. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image3` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | ChannelMerge preserves native depth for homogeneous 8U/16U/32F inputs (and normalizes only mixed-depth inputs to 8U); spatial layout modes render onto a CV_8UC3 canvas. | `Allowed` | `VerifiedConversion` | Same-depth ChannelMerge keeps native depth after single-channel gray conversion; spatial layout modes or mixed-depth ChannelMerge normalize to CV_8U. | 3-channel output preserving native depth for homogeneous ChannelMerge, or CV_8UC3 for spatial layouts / mixed-depth merge. | Homogeneous ChannelMerge retains exact source numeric domain; spatial layouts use 8-bit visualization range. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image4` | Default | CV_8UC1, CV_8UC3 | ChannelMerge preserves native depth for homogeneous 8U/16U/32F inputs (and normalizes only mixed-depth inputs to 8U); spatial layout modes render onto a CV_8UC3 canvas. | `Allowed` | `VerifiedSupport` | Same-depth ChannelMerge keeps native depth after single-channel gray conversion; spatial layout modes or mixed-depth ChannelMerge normalize to CV_8U. | 3-channel output preserving native depth for homogeneous ChannelMerge, or CV_8UC3 for spatial layouts / mixed-depth merge. | Homogeneous ChannelMerge retains exact source numeric domain; spatial layouts use 8-bit visualization range. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image4` | Default | CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4 | ChannelMerge preserves native depth for homogeneous 8U/16U/32F inputs (and normalizes only mixed-depth inputs to 8U); spatial layout modes render onto a CV_8UC3 canvas. | `Allowed` | `VerifiedConversion` | Same-depth ChannelMerge keeps native depth after single-channel gray conversion; spatial layout modes or mixed-depth ChannelMerge normalize to CV_8U. | 3-channel output preserving native depth for homogeneous ChannelMerge, or CV_8UC3 for spatial layouts / mixed-depth merge. | Homogeneous ChannelMerge retains exact source numeric domain; spatial layouts use 8-bit visualization range. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image4` | Default | CV_32FC1, CV_32FC3, CV_32FC4 | ChannelMerge preserves native depth for homogeneous 8U/16U/32F inputs (and normalizes only mixed-depth inputs to 8U); spatial layout modes render onto a CV_8UC3 canvas. | `Allowed` | `VerifiedConversion` | Same-depth ChannelMerge keeps native depth after single-channel gray conversion; spatial layout modes or mixed-depth ChannelMerge normalize to CV_8U. | 3-channel output preserving native depth for homogeneous ChannelMerge, or CV_8UC3 for spatial layouts / mixed-depth merge. | Homogeneous ChannelMerge retains exact source numeric domain; spatial layouts use 8-bit visualization range. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`302DE1015E29DE1920FDDF747006B743600826AF1E99D35127D6CDBE233CCD6F`
- `type:ClearVision.Product.Infrastructure.Operators.ImageComposeImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W_out×H_out×3) |
| 典型耗时 (Typical Latency) | 主要由画布初始化、单/三通道转换及 ROI 内存块拷贝决定，常规多图排版耗时约 1~4 毫秒 |
| 内存特征 (Memory Profile) | O(W_out×H_out×3) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 2 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：多工位相机画面、原图与处理结果图的并排（Horizontal/Vertical）或 2×2 四宫格（Grid）检测看板合成
- 适合 (Suitable)：将不同角度光源或不同波段采集的 2~3 幅同尺寸单通道图像合并为伪彩色三通道图像（ChannelMerge）
- 不适合 (Not Suitable)：存在重叠视场且需要特征点配准与接缝羽化融合的全景拼接（应使用图像拼接算子）
- 不适合 (Not Suitable)：16 位或 32 位浮点高精度图像的无损排版或 4 通道输出合并（空间排版画布固定为 CV_8UC3，通道合并固定输出 3 通道）

## 已知限制 / Known Limitations
1. Horizontal/Vertical/Grid 模式固定创建 CV_8UC3 画布，1 通道或 4 通道输入会自动转换为 3 通道 BGR（丢弃 Alpha 通道）
2. ChannelMerge 模式要求参与合并的图像尺寸严格一致，最多只取前 3 幅输入（忽略 Image4）；同位深输入无损保留原始位深（如 CV_16UC3），仅当多幅输入位深混用不一致时统一按 min-max 归一化至 8 位（CV_8UC3），不足 3 幅时按合并位深填充全零黑通道
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-17 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
