# 图像加法 / ImageAdd

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ImageAddOperator` |
| 枚举值 (Enum) | `OperatorType.ImageAdd` |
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
该算子用于两幅图像叠加/合并。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `双图像对齐与线性加权叠加` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：以 Image1 为基准分辨率、通道数（1/3/4）与位深（CV_8U/CV_16U/CV_32F/CV_64F），前置严格校验参数、条件参数物理隔离与浮点输入有限性，将 Image2 确定性对齐至 Image1 通道与位深（CV_64F 采用双精度 Split/Merge 与 0.114*B+0.587*G+0.299*R 线性亮度组合，避免 cvtColor 64F 异常），按 SizeMismatchPolicy 执行缩放、报错、左上角重叠区裁剪或支持正负偏移与完全出界零交集降级的锚点粘贴后，显式指定 Image1 位深调用 Cv2.AddWeighted 并经输出有限性门禁返回合成图像。
- 先校验必填输入：`Image1`、`Image2`；缺失时通常返回失败结果。
- 参数解析覆盖 6 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `ImageAddCore.TryResolveParameters / ImageAddCore.ComputeAlignmentPlan / Cv2.CheckRange / Cv2.CvtColor / Cv2.Split / Cv2.Merge / Mat.ConvertTo / Cv2.Resize / Cv2.AddWeighted`
- `Cv2.CheckRange`
- `Cv2.CvtColor`
- `Cv2.Split`
- `Cv2.Merge`
- `Cv2.Resize`
- `Cv2.AddWeighted`
- `Cv2.Min`
- `Cv2.Max`
- `Cv2.ScaleAdd`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Scale1` | 图像1权重 | `double` | 1 | [0, 10] | Yes | 第一幅图像（Image1）的线性乘性权重系数（范围 0~10.0，1.0 表示原强度叠加）。 |
| `Scale2` | 图像2权重 | `double` | 1 | [0, 10] | Yes | 第二幅图像（Image2）对齐后的线性乘性权重系数（范围 0~10.0，1.0 表示原强度叠加）。 |
| `Offset` | 亮度偏移 | `double` | 0 | [-255, 255] | Yes | 两幅图像加权求和后附加的全局标量亮度偏置值（范围 -255~255）。 |
| `SizeMismatchPolicy` | 尺寸不一致策略 | `enum` | Resize | Resize/缩放对齐；Fail/严格报错；Crop/重叠区裁剪；AnchorPaste/锚点偏移粘贴 | Yes | 两图空间对齐策略：Resize 缩放图像2至图像1尺寸，Fail 尺寸不同时报错，Crop 取左上重叠区，AnchorPaste 按正负偏移安全裁剪粘贴。 |
| `OffsetX` | 图像2偏移X | `int` | 0 | [-100000, 100000] | Yes | 策略为 AnchorPaste 时，图像2相对于图像1左上角原点的水平 X 偏移量（单位 px，正值向右，负值向左）。 |
| `OffsetY` | 图像2偏移Y | `int` | 0 | [-100000, 100000] | Yes | 策略为 AnchorPaste 时，图像2相对于图像1左上角原点的垂直 Y 偏移量（单位 px，正值向下，负值向上）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image1` | 图像1 | `Image` | Yes | 作为输出画布尺寸、通道数（1/3/4）与数值位深（8U/16U/32F/64F）基准的第一幅输入图像。 |
| `Image2` | 图像2 | `Image` | Yes | 待与图像1叠加的第二幅输入图像，通道数（1/3/4）或位深（8U/16U/32F/64F）不一致时会自动向图像1确定性对齐。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 合成图像 | `Image` | 按 dst = saturate(Image1×Scale1 + Image2×Scale2 + Offset) 计算得到的合成图像，尺寸与类型同图像1。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `OffsetX` | metadata; - | visible: -; hidden: ALL(SizeMismatchPolicy != AnchorPaste) | enabled: -; disabled: ALL(SizeMismatchPolicy != AnchorPaste) | ALL(SizeMismatchPolicy != AnchorPaste) | - | - | `IMAGE_ADD_OFFSET_ONLY_IN_ANCHOR_PASTE` |
| `OffsetY` | metadata; - | visible: -; hidden: ALL(SizeMismatchPolicy != AnchorPaste) | enabled: -; disabled: ALL(SizeMismatchPolicy != AnchorPaste) | ALL(SizeMismatchPolicy != AnchorPaste) | - | - | `IMAGE_ADD_OFFSET_ONLY_IN_ANCHOR_PASTE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image1` | Allowed:12, Rejected:16, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F, CV_64F | CV_8U, CV_16U, CV_32F, CV_64F | 1, 3, 4 | Verified reference-canvas support for CV_8U, CV_16U, CV_32F, and CV_64F with 1, 3, or 4 channels on Image1. | None; Image1 defines the reference resolution, channel count, and output bit depth. | Output Image preserves Image1 exact resolution, channel count, and bit depth. | Unsigned integer saturation on CV_8U/CV_16U and IEEE-754 finite linear weighted addition with pre/post finite range gates on CV_32F/CV_64F. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `Image2` | Allowed:12, Rejected:16, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F, CV_64F | CV_8U, CV_16U, CV_32F, CV_64F | 1, 3, 4 | Verified deterministic alignment support for CV_8U, CV_16U, CV_32F, and CV_64F with 1, 3, or 4 channels on Image2. | Explicit 1/3/4 channel alignment (using double-precision split/merge and 0.114*B+0.587*G+0.299*R luminance on CV_64F without cvtColor) and direct value cast alignment toward Image1 depth. | Output Image preserves Image1 exact resolution, channel count, and bit depth. | Unsigned integer saturation on CV_8U/CV_16U and IEEE-754 finite linear weighted addition with pre/post finite range gates on CV_32F/CV_64F. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image1` | Default | CV_16UC1 | Reference canvas input CV_16UC1 directly defines output spatial resolution, channel layout, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_16UC1 exact MatType. | 16-bit unsigned [0, 65535] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16UC3 | Reference canvas input CV_16UC3 directly defines output spatial resolution, channel layout, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_16UC3 exact MatType. | 16-bit unsigned [0, 65535] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16UC4 | Reference canvas input CV_16UC4 directly defines output spatial resolution, channel layout, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_16UC4 exact MatType. | 16-bit unsigned [0, 65535] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32FC1 | Reference canvas input CV_32FC1 directly defines output spatial resolution, channel layout, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_32FC1 exact MatType. | 32-bit IEEE-754 finite floating-point linear domain with pre- and post-addition finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32FC3 | Reference canvas input CV_32FC3 directly defines output spatial resolution, channel layout, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_32FC3 exact MatType. | 32-bit IEEE-754 finite floating-point linear domain with pre- and post-addition finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32FC4 | Reference canvas input CV_32FC4 directly defines output spatial resolution, channel layout, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_32FC4 exact MatType. | 32-bit IEEE-754 finite floating-point linear domain with pre- and post-addition finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_64FC1 | Reference canvas input CV_64FC1 directly defines output spatial resolution, channel layout, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_64FC1 exact MatType. | 64-bit IEEE-754 finite floating-point linear domain with pre- and post-addition finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_64FC3 | Reference canvas input CV_64FC3 directly defines output spatial resolution, channel layout, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_64FC3 exact MatType. | 64-bit IEEE-754 finite floating-point linear domain with pre- and post-addition finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_64FC4 | Reference canvas input CV_64FC4 directly defines output spatial resolution, channel layout, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_64FC4 exact MatType. | 64-bit IEEE-754 finite floating-point linear domain with pre- and post-addition finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8UC1 | Reference canvas input CV_8UC1 directly defines output spatial resolution, channel layout, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_8UC1 exact MatType. | 8-bit unsigned [0, 255] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8UC3 | Reference canvas input CV_8UC3 directly defines output spatial resolution, channel layout, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_8UC3 exact MatType. | 8-bit unsigned [0, 255] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8UC4 | Reference canvas input CV_8UC4 directly defines output spatial resolution, channel layout, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_8UC4 exact MatType. | 8-bit unsigned [0, 255] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16SC1 | Signed integer depth CV_16SC1 is not supported by ImageAdd. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16SC3 | Signed integer depth CV_16SC3 is not supported by ImageAdd. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16SC4 | Signed integer depth CV_16SC4 is not supported by ImageAdd. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32SC1 | Signed integer depth CV_32SC1 is not supported by ImageAdd. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32SC3 | Signed integer depth CV_32SC3 is not supported by ImageAdd. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32SC4 | Signed integer depth CV_32SC4 is not supported by ImageAdd. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8SC1 | Signed integer depth CV_8SC1 is not supported by ImageAdd. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8SC3 | Signed integer depth CV_8SC3 is not supported by ImageAdd. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8SC4 | Signed integer depth CV_8SC4 is not supported by ImageAdd. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16SC2 | Two-channel (CV_16SC2) layout is unsupported for ImageAdd 1/3/4-channel alignment. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16UC2 | Two-channel (CV_16UC2) layout is unsupported for ImageAdd 1/3/4-channel alignment. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32FC2 | Two-channel (CV_32FC2) layout is unsupported for ImageAdd 1/3/4-channel alignment. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32SC2 | Two-channel (CV_32SC2) layout is unsupported for ImageAdd 1/3/4-channel alignment. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_64FC2 | Two-channel (CV_64FC2) layout is unsupported for ImageAdd 1/3/4-channel alignment. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8SC2 | Two-channel (CV_8SC2) layout is unsupported for ImageAdd 1/3/4-channel alignment. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8UC2 | Two-channel (CV_8UC2) layout is unsupported for ImageAdd 1/3/4-channel alignment. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16UC1 | Secondary input CV_16UC1 is deterministically aligned in channels (1/3/4), bit depth, and spatial policy toward Image1 before weighted addition. | `Allowed` | `VerifiedConversion` | Deterministic 1/3/4 channel alignment (CV_64F handled via Split/Merge and 0.114*B+0.587*G+0.299*R without cvtColor) and value-domain depth conversion toward Image1. | Aligned to Image1 bit depth and channel count; final weighted sum outputs Image1 exact MatType. | 16-bit unsigned [0, 65535] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16UC3 | Secondary input CV_16UC3 is deterministically aligned in channels (1/3/4), bit depth, and spatial policy toward Image1 before weighted addition. | `Allowed` | `VerifiedConversion` | Deterministic 1/3/4 channel alignment (CV_64F handled via Split/Merge and 0.114*B+0.587*G+0.299*R without cvtColor) and value-domain depth conversion toward Image1. | Aligned to Image1 bit depth and channel count; final weighted sum outputs Image1 exact MatType. | 16-bit unsigned [0, 65535] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16UC4 | Secondary input CV_16UC4 is deterministically aligned in channels (1/3/4), bit depth, and spatial policy toward Image1 before weighted addition. | `Allowed` | `VerifiedConversion` | Deterministic 1/3/4 channel alignment (CV_64F handled via Split/Merge and 0.114*B+0.587*G+0.299*R without cvtColor) and value-domain depth conversion toward Image1. | Aligned to Image1 bit depth and channel count; final weighted sum outputs Image1 exact MatType. | 16-bit unsigned [0, 65535] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32FC1 | Secondary input CV_32FC1 is deterministically aligned in channels (1/3/4), bit depth, and spatial policy toward Image1 before weighted addition. | `Allowed` | `VerifiedConversion` | Deterministic 1/3/4 channel alignment (CV_64F handled via Split/Merge and 0.114*B+0.587*G+0.299*R without cvtColor) and value-domain depth conversion toward Image1. | Aligned to Image1 bit depth and channel count; final weighted sum outputs Image1 exact MatType. | 32-bit IEEE-754 finite floating-point linear domain with pre- and post-addition finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32FC3 | Secondary input CV_32FC3 is deterministically aligned in channels (1/3/4), bit depth, and spatial policy toward Image1 before weighted addition. | `Allowed` | `VerifiedConversion` | Deterministic 1/3/4 channel alignment (CV_64F handled via Split/Merge and 0.114*B+0.587*G+0.299*R without cvtColor) and value-domain depth conversion toward Image1. | Aligned to Image1 bit depth and channel count; final weighted sum outputs Image1 exact MatType. | 32-bit IEEE-754 finite floating-point linear domain with pre- and post-addition finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32FC4 | Secondary input CV_32FC4 is deterministically aligned in channels (1/3/4), bit depth, and spatial policy toward Image1 before weighted addition. | `Allowed` | `VerifiedConversion` | Deterministic 1/3/4 channel alignment (CV_64F handled via Split/Merge and 0.114*B+0.587*G+0.299*R without cvtColor) and value-domain depth conversion toward Image1. | Aligned to Image1 bit depth and channel count; final weighted sum outputs Image1 exact MatType. | 32-bit IEEE-754 finite floating-point linear domain with pre- and post-addition finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_64FC1 | Secondary input CV_64FC1 is deterministically aligned in channels (1/3/4), bit depth, and spatial policy toward Image1 before weighted addition. | `Allowed` | `VerifiedConversion` | Deterministic 1/3/4 channel alignment (CV_64F handled via Split/Merge and 0.114*B+0.587*G+0.299*R without cvtColor) and value-domain depth conversion toward Image1. | Aligned to Image1 bit depth and channel count; final weighted sum outputs Image1 exact MatType. | 64-bit IEEE-754 finite floating-point linear domain with pre- and post-addition finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_64FC3 | Secondary input CV_64FC3 is deterministically aligned in channels (1/3/4), bit depth, and spatial policy toward Image1 before weighted addition. | `Allowed` | `VerifiedConversion` | Deterministic 1/3/4 channel alignment (CV_64F handled via Split/Merge and 0.114*B+0.587*G+0.299*R without cvtColor) and value-domain depth conversion toward Image1. | Aligned to Image1 bit depth and channel count; final weighted sum outputs Image1 exact MatType. | 64-bit IEEE-754 finite floating-point linear domain with pre- and post-addition finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_64FC4 | Secondary input CV_64FC4 is deterministically aligned in channels (1/3/4), bit depth, and spatial policy toward Image1 before weighted addition. | `Allowed` | `VerifiedConversion` | Deterministic 1/3/4 channel alignment (CV_64F handled via Split/Merge and 0.114*B+0.587*G+0.299*R without cvtColor) and value-domain depth conversion toward Image1. | Aligned to Image1 bit depth and channel count; final weighted sum outputs Image1 exact MatType. | 64-bit IEEE-754 finite floating-point linear domain with pre- and post-addition finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8UC1 | Secondary input CV_8UC1 is deterministically aligned in channels (1/3/4), bit depth, and spatial policy toward Image1 before weighted addition. | `Allowed` | `VerifiedConversion` | Deterministic 1/3/4 channel alignment (CV_64F handled via Split/Merge and 0.114*B+0.587*G+0.299*R without cvtColor) and value-domain depth conversion toward Image1. | Aligned to Image1 bit depth and channel count; final weighted sum outputs Image1 exact MatType. | 8-bit unsigned [0, 255] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8UC3 | Secondary input CV_8UC3 is deterministically aligned in channels (1/3/4), bit depth, and spatial policy toward Image1 before weighted addition. | `Allowed` | `VerifiedConversion` | Deterministic 1/3/4 channel alignment (CV_64F handled via Split/Merge and 0.114*B+0.587*G+0.299*R without cvtColor) and value-domain depth conversion toward Image1. | Aligned to Image1 bit depth and channel count; final weighted sum outputs Image1 exact MatType. | 8-bit unsigned [0, 255] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8UC4 | Secondary input CV_8UC4 is deterministically aligned in channels (1/3/4), bit depth, and spatial policy toward Image1 before weighted addition. | `Allowed` | `VerifiedConversion` | Deterministic 1/3/4 channel alignment (CV_64F handled via Split/Merge and 0.114*B+0.587*G+0.299*R without cvtColor) and value-domain depth conversion toward Image1. | Aligned to Image1 bit depth and channel count; final weighted sum outputs Image1 exact MatType. | 8-bit unsigned [0, 255] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16SC1 | Signed integer depth CV_16SC1 is not supported by ImageAdd. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16SC3 | Signed integer depth CV_16SC3 is not supported by ImageAdd. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16SC4 | Signed integer depth CV_16SC4 is not supported by ImageAdd. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32SC1 | Signed integer depth CV_32SC1 is not supported by ImageAdd. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32SC3 | Signed integer depth CV_32SC3 is not supported by ImageAdd. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32SC4 | Signed integer depth CV_32SC4 is not supported by ImageAdd. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8SC1 | Signed integer depth CV_8SC1 is not supported by ImageAdd. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8SC3 | Signed integer depth CV_8SC3 is not supported by ImageAdd. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8SC4 | Signed integer depth CV_8SC4 is not supported by ImageAdd. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16SC2 | Two-channel (CV_16SC2) layout is unsupported for ImageAdd 1/3/4-channel alignment. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16UC2 | Two-channel (CV_16UC2) layout is unsupported for ImageAdd 1/3/4-channel alignment. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32FC2 | Two-channel (CV_32FC2) layout is unsupported for ImageAdd 1/3/4-channel alignment. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32SC2 | Two-channel (CV_32SC2) layout is unsupported for ImageAdd 1/3/4-channel alignment. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_64FC2 | Two-channel (CV_64FC2) layout is unsupported for ImageAdd 1/3/4-channel alignment. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8SC2 | Two-channel (CV_8SC2) layout is unsupported for ImageAdd 1/3/4-channel alignment. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8UC2 | Two-channel (CV_8UC2) layout is unsupported for ImageAdd 1/3/4-channel alignment. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted addition. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`949E02B2ED36C9A379D9967C6F6CDEFC19F5D5EBB22F9E4C2DDEF0355D05D370`
- `type:ClearVision.Product.Infrastructure.Operators.ImageAddCore`
- `type:ClearVision.Product.Infrastructure.Operators.ImageAddImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `PolicyMessage` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W_1×H_1×C_1) |
| 典型耗时 (Typical Latency) | 常规百万像素图像叠加耗时约 1~4 毫秒（若触发跨尺寸 Resize 或位深/通道转换则略增） |
| 内存特征 (Memory Profile) | O(W_1×H_1×C_1) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 15 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：多光源或多曝光采集图像的线性亮度补偿叠加与特征增强合并
- 适合 (Suitable)：将局部掩膜、标记图层或辅助纹理按指定正负偏移坐标（AnchorPaste，支持同尺寸与不同尺寸及边界安全裁剪）叠加至基准画布
- 不适合 (Not Suitable)：需要保留超出无符号整型位深上限溢出的累积（8U/16U 位深下 AddWeighted 会做饱和截断，需无截断浮点累积请以 CV_32F/CV_64F 作为 Image1）
- 不适合 (Not Suitable)：存在未配准几何旋转或视差的双相机图像直接叠加（会产生重影，需先做几何变换或拼接配准）

## 已知限制 / Known Limitations
1. 输出图像的分辨率、通道数与位深始终以 Image1 为基准；AnchorPaste 模式下图像2完全移出画布边界时平滑退化为与全零对齐矩阵叠加（保留 saturate(Image1×Scale1 + Offset)）
2. 通道自动对齐仅支持 1、3、4 通道且位深为 CV_8U、CV_16U、CV_32F、CV_64F 的输入图像，双通道与有符号整型位深将被准入契约直接拒绝
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-24 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
