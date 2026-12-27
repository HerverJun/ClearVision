# 图像减法 / ImageSubtract

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ImageSubtractOperator` |
| 枚举值 (Enum) | `OperatorType.ImageSubtract` |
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
该算子用于计算两张图像的相减结果或绝对差值。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `双图像逐像素差分与差异统计` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：前置严格校验参数与双图位深/通道一致性（支持 CV_8U/CV_16U/CV_32F × 1/3/4 通道，CV_32F 前置有限值门禁）；当 Image2 与 Image1 分辨率不同时先将 Image2 双线性缩放至 Image1 尺寸，按 AbsoluteDiff 执行绝对差值 Cv2.Absdiff 或单向饱和减法 Cv2.Subtract，对 CV_32F 执行后置有限值门禁，随后按位深无损精度（8U 保持标准灰度转换，16U/32F 多通道采用双精度线性亮度组合 0.114*B+0.587*G+0.299*R）统计全局最小、最大及平均差值。
- 先校验必填输入：`Image1`、`Image2`；缺失时通常返回失败结果。
- 参数解析覆盖 1 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `ImageSubtractCore.TryResolveParameters / ImageSubtractCore.EvaluatePairLayout / Cv2.CheckRange / Cv2.Resize / Cv2.Absdiff / Cv2.Subtract / Cv2.Split / Cv2.MinMaxLoc / Cv2.Mean`
- `Cv2.CheckRange`
- `Cv2.Resize`
- `Cv2.Absdiff`
- `Cv2.Subtract`
- `Cv2.Split`
- `Cv2.MinMaxLoc`
- `Cv2.Mean`
- `Cv2.AddWeighted`
- `Cv2.ScaleAdd`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `AbsoluteDiff` | 绝对差值 | `bool` | true | - | Yes | 差值计算模式：true 计算对称绝对差值 \|Image1 - Image2\|，false 计算单向饱和差值 max(0, Image1 - Image2)（整数位深下）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image1` | 输入图像1 | `Image` | Yes | 作为输出尺寸基准与被减数的第一幅输入图像（如当前待检图），通道数与位深须与输入图像2一致。 |
| `Image2` | 输入图像2 | `Image` | Yes | 作为减数或参考基准的第二幅输入图像（如背景图或标准模板）；尺寸不同时自动缩放至输入图像1尺寸。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 差分图像 | `Image` | 逐像素计算得到的绝对差值图像或单向饱和相减结果图像，尺寸、通道数及位深与输入图像1相同。 |
| `MinDifference` | 最小差值 | `Float` | 差分图像（多通道转为单通道灰度后）的全局最小像素差值。 |
| `MaxDifference` | 最大差值 | `Float` | 差分图像（多通道转为单通道灰度后）的全局最大像素差值，常用于判断是否存在显著异常差异。 |
| `MeanDifference` | 平均差值 | `Float` | 差分图像（多通道转为单通道灰度后）的全局平均像素差值，反映两幅图像的整体变化强度。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image1` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3, 4 | Verified reference-canvas support for CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels on Image1. | None; Image1 defines the output spatial resolution, channel count, and bit depth. | Output Image preserves Image1 exact resolution, channel count, and bit depth; scalar difference statistics are computed in double precision for 16U/32F multi-channel inputs. | Unsigned integer saturation on CV_8U/CV_16U and IEEE-754 finite floating-point subtraction with pre- and post-subtraction finite range gates on CV_32F. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `Image2` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3, 4 | Verified matching-layout support for CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels on Image2 (bilinear resize when spatial size differs from Image1). | No implicit depth or channel conversion; Image2 must match Image1 depth and channel count. Only spatial dimensions resize toward Image1. | Output Image preserves Image1 exact resolution, channel count, and bit depth; scalar difference statistics are computed in double precision for 16U/32F multi-channel inputs. | Unsigned integer saturation on CV_8U/CV_16U and IEEE-754 finite floating-point subtraction with pre- and post-subtraction finite range gates on CV_32F. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image1` | Default | CV_16SC1 | Bit depth CV_16SC1 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16SC3 | Bit depth CV_16SC3 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16SC4 | Bit depth CV_16SC4 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32SC1 | Bit depth CV_32SC1 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32SC3 | Bit depth CV_32SC3 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32SC4 | Bit depth CV_32SC4 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_64FC1 | Bit depth CV_64FC1 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_64FC3 | Bit depth CV_64FC3 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_64FC4 | Bit depth CV_64FC4 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8SC1 | Bit depth CV_8SC1 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8SC3 | Bit depth CV_8SC3 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8SC4 | Bit depth CV_8SC4 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16UC1 | Reference input CV_16UC1 defines output resolution, channel layout, and bit depth for subtraction. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_16UC1 exact MatType. | 16-bit unsigned [0, 65535] linear domain with saturation subtraction when AbsoluteDiff=false and double-precision scalar statistics. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16UC3 | Reference input CV_16UC3 defines output resolution, channel layout, and bit depth for subtraction. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_16UC3 exact MatType. | 16-bit unsigned [0, 65535] linear domain with saturation subtraction when AbsoluteDiff=false and double-precision scalar statistics. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16UC4 | Reference input CV_16UC4 defines output resolution, channel layout, and bit depth for subtraction. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_16UC4 exact MatType. | 16-bit unsigned [0, 65535] linear domain with saturation subtraction when AbsoluteDiff=false and double-precision scalar statistics. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32FC1 | Reference input CV_32FC1 defines output resolution, channel layout, and bit depth for subtraction. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_32FC1 exact MatType. | 32-bit IEEE-754 finite floating-point linear domain with pre- and post-subtraction finite range gates and double-precision scalar statistics. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32FC3 | Reference input CV_32FC3 defines output resolution, channel layout, and bit depth for subtraction. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_32FC3 exact MatType. | 32-bit IEEE-754 finite floating-point linear domain with pre- and post-subtraction finite range gates and double-precision scalar statistics. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32FC4 | Reference input CV_32FC4 defines output resolution, channel layout, and bit depth for subtraction. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_32FC4 exact MatType. | 32-bit IEEE-754 finite floating-point linear domain with pre- and post-subtraction finite range gates and double-precision scalar statistics. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8UC1 | Reference input CV_8UC1 defines output resolution, channel layout, and bit depth for subtraction. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_8UC1 exact MatType. | 8-bit unsigned [0, 255] linear domain with saturation subtraction when AbsoluteDiff=false and symmetric absolute difference when AbsoluteDiff=true. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8UC3 | Reference input CV_8UC3 defines output resolution, channel layout, and bit depth for subtraction. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_8UC3 exact MatType. | 8-bit unsigned [0, 255] linear domain with saturation subtraction when AbsoluteDiff=false and symmetric absolute difference when AbsoluteDiff=true. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8UC4 | Reference input CV_8UC4 defines output resolution, channel layout, and bit depth for subtraction. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_8UC4 exact MatType. | 8-bit unsigned [0, 255] linear domain with saturation subtraction when AbsoluteDiff=false and symmetric absolute difference when AbsoluteDiff=true. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16SC2 | Two-channel (CV_16SC2) layout is unsupported for ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_16UC2 | Two-channel (CV_16UC2) layout is unsupported for ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32FC2 | Two-channel (CV_32FC2) layout is unsupported for ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_32SC2 | Two-channel (CV_32SC2) layout is unsupported for ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_64FC2 | Two-channel (CV_64FC2) layout is unsupported for ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8SC2 | Two-channel (CV_8SC2) layout is unsupported for ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image1` | Default | CV_8UC2 | Two-channel (CV_8UC2) layout is unsupported for ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16SC1 | Bit depth CV_16SC1 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16SC3 | Bit depth CV_16SC3 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16SC4 | Bit depth CV_16SC4 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32SC1 | Bit depth CV_32SC1 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32SC3 | Bit depth CV_32SC3 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32SC4 | Bit depth CV_32SC4 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_64FC1 | Bit depth CV_64FC1 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_64FC3 | Bit depth CV_64FC3 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_64FC4 | Bit depth CV_64FC4 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8SC1 | Bit depth CV_8SC1 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8SC3 | Bit depth CV_8SC3 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8SC4 | Bit depth CV_8SC4 is not supported by ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16UC1 | Secondary input CV_16UC1 must match Image1 depth and channel count and is resized bilinearly to Image1 size when needed. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_16UC1 exact MatType. | 16-bit unsigned [0, 65535] linear domain with saturation subtraction when AbsoluteDiff=false and double-precision scalar statistics. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16UC3 | Secondary input CV_16UC3 must match Image1 depth and channel count and is resized bilinearly to Image1 size when needed. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_16UC3 exact MatType. | 16-bit unsigned [0, 65535] linear domain with saturation subtraction when AbsoluteDiff=false and double-precision scalar statistics. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16UC4 | Secondary input CV_16UC4 must match Image1 depth and channel count and is resized bilinearly to Image1 size when needed. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_16UC4 exact MatType. | 16-bit unsigned [0, 65535] linear domain with saturation subtraction when AbsoluteDiff=false and double-precision scalar statistics. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32FC1 | Secondary input CV_32FC1 must match Image1 depth and channel count and is resized bilinearly to Image1 size when needed. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_32FC1 exact MatType. | 32-bit IEEE-754 finite floating-point linear domain with pre- and post-subtraction finite range gates and double-precision scalar statistics. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32FC3 | Secondary input CV_32FC3 must match Image1 depth and channel count and is resized bilinearly to Image1 size when needed. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_32FC3 exact MatType. | 32-bit IEEE-754 finite floating-point linear domain with pre- and post-subtraction finite range gates and double-precision scalar statistics. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32FC4 | Secondary input CV_32FC4 must match Image1 depth and channel count and is resized bilinearly to Image1 size when needed. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_32FC4 exact MatType. | 32-bit IEEE-754 finite floating-point linear domain with pre- and post-subtraction finite range gates and double-precision scalar statistics. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8UC1 | Secondary input CV_8UC1 must match Image1 depth and channel count and is resized bilinearly to Image1 size when needed. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_8UC1 exact MatType. | 8-bit unsigned [0, 255] linear domain with saturation subtraction when AbsoluteDiff=false and symmetric absolute difference when AbsoluteDiff=true. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8UC3 | Secondary input CV_8UC3 must match Image1 depth and channel count and is resized bilinearly to Image1 size when needed. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_8UC3 exact MatType. | 8-bit unsigned [0, 255] linear domain with saturation subtraction when AbsoluteDiff=false and symmetric absolute difference when AbsoluteDiff=true. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8UC4 | Secondary input CV_8UC4 must match Image1 depth and channel count and is resized bilinearly to Image1 size when needed. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_8UC4 exact MatType. | 8-bit unsigned [0, 255] linear domain with saturation subtraction when AbsoluteDiff=false and symmetric absolute difference when AbsoluteDiff=true. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16SC2 | Two-channel (CV_16SC2) layout is unsupported for ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_16UC2 | Two-channel (CV_16UC2) layout is unsupported for ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32FC2 | Two-channel (CV_32FC2) layout is unsupported for ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_32SC2 | Two-channel (CV_32SC2) layout is unsupported for ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_64FC2 | Two-channel (CV_64FC2) layout is unsupported for ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8SC2 | Two-channel (CV_8SC2) layout is unsupported for ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image2` | Default | CV_8UC2 | Two-channel (CV_8UC2) layout is unsupported for ImageSubtract. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native subtraction. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`7DF096175320C5ADA5FBFC958B3258470869316A2AD7D24FD460D42321ABA179`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.ImageSubtractCore`
- `type:ClearVision.Product.Infrastructure.Operators.ImageSubtractImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W_1×H_1×C) |
| 典型耗时 (Typical Latency) | 纯向量化逐像素减法与极值均值归约，百万像素图像耗时通常在 1~3 毫秒以内 |
| 内存特征 (Memory Profile) | O(W_1×H_1×C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 13 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：固定机位下待检图像与无缺陷标准黄金模板（Golden Template）或背景底图的差分异物、漏装与划痕初筛
- 适合 (Suitable)：连续前后两帧图像的帧间差分运动目标变化区域提取
- 不适合 (Not Suitable)：存在亚像素级定位偏移、旋转抖动或环境整体光照剧烈波动而未经配准/光照校正的双图直接相减（边缘处会产生高幅值伪差值）
- 不适合 (Not Suitable)：两幅输入图像通道数或位深不一致的场景（算子仅自动对齐宽高尺寸，不自动对齐通道与位深）

## 已知限制 / Known Limitations
1. 在无符号整数图像（如 CV_8U/CV_16U）且 AbsoluteDiff=false 时，Image1 < Image2 的负差值会被饱和截断为 0，仅保留 Image1 比 Image2 更亮的差异
2. Image1 与 Image2 的通道数及位深必须相同；对于多通道（BGR/BGRA）图像，Min/Max/MeanDifference 按亮度权重 0.114*B+0.587*G+0.299*R 计算全局差异标量
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
