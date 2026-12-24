# 图像融合 / ImageBlend

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ImageBlendOperator` |
| 枚举值 (Enum) | `OperatorType.ImageBlend` |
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
该算子用于加权混合/透明叠加。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `前景背景线性透明加权融合（Alpha Blending）` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：严格校验 Alpha/Beta/Gamma 参数与双端口输入契约（CV_8U/CV_16U/CV_32F × C1/C3/C4，背景与前景类型必须完全一致），对 CV_32F 输入执行有限值门禁；当背景与前景分辨率不一致时调用 Cv2.Resize 将前景缩放至背景尺寸，再显式指定目标位深调用 Cv2.AddWeighted 按 dst = saturate(Background×Alpha + Foreground×Beta + Gamma) 执行全局线性混合，并对 CV_32F 输出执行溢出有限值门禁。
- 先校验必填输入：`Background`、`Foreground`；缺失时通常返回失败结果。
- 参数解析覆盖 3 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `ImageBlendCore.TryResolveParameters / ImageBlendCore.ComputeAlignmentPlan / Cv2.CheckRange / Cv2.Resize / Cv2.AddWeighted`
- `Cv2.CheckRange`
- `Cv2.Resize`
- `Cv2.AddWeighted`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Alpha` | 背景权重 | `double` | 0.5 | [0, 1] | Yes | 背景图像的混合不透明度权重系数（范围 0~1.0，常与前景权重互补使 Alpha+Beta=1.0）。 |
| `Beta` | 前景权重 | `double` | 0.5 | [0, 1] | Yes | 前景图像的混合不透明度权重系数（范围 0~1.0，值越大前景在融合结果中越显著）。 |
| `Gamma` | 亮度偏移 | `double` | 0 | [-255, 255] | Yes | 加权混合后附加到每个像素通道上的标量亮度补偿偏移值（范围 -255~255）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Background` | 背景 | `Image` | Yes | 作为输出分辨率基准的背景底图，其通道数与位深须与前景图像完全一致。 |
| `Foreground` | 前景 | `Image` | Yes | 待透明混合叠加的前景图像；尺寸与背景不一致时会自动双线性缩放至背景尺寸，但通道数与位深须与背景一致。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 融合图像 | `Image` | 背景与前景按指定权重和亮度偏移线性混合后的输出图像，尺寸、通道数及位深与背景图像相同。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Background` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3, 4 | Verified precision-preserving blending support for CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels on Background. | None; Background defines the output resolution, channel count, and bit depth. | Output Image preserves Background exact resolution, channel count, and bit depth. | Unsigned integer saturation on CV_8U/CV_16U and IEEE-754 finite linear weighted blending with pre/post finite range gates on CV_32F. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `Foreground` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3, 4 | Verified precision-preserving blending support for CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels on Foreground (must match Background MatType). | None; Foreground is resized with linear interpolation when spatial size differs, and must share the exact same depth and channel count as Background. | Output Image preserves Background exact resolution, channel count, and bit depth. | Unsigned integer saturation on CV_8U/CV_16U and IEEE-754 finite linear weighted blending with pre/post finite range gates on CV_32F. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Background` | Default | CV_16UC1 | Background input CV_16UC1 defines output resolution, channel count, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_16UC1 exact MatType. | 16-bit unsigned [0, 65535] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_16UC3 | Background input CV_16UC3 defines output resolution, channel count, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_16UC3 exact MatType. | 16-bit unsigned [0, 65535] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_16UC4 | Background input CV_16UC4 defines output resolution, channel count, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_16UC4 exact MatType. | 16-bit unsigned [0, 65535] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_32FC1 | Background input CV_32FC1 defines output resolution, channel count, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_32FC1 exact MatType. | 32-bit IEEE-754 finite floating-point linear domain with pre- and post-blend finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_32FC3 | Background input CV_32FC3 defines output resolution, channel count, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_32FC3 exact MatType. | 32-bit IEEE-754 finite floating-point linear domain with pre- and post-blend finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_32FC4 | Background input CV_32FC4 defines output resolution, channel count, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_32FC4 exact MatType. | 32-bit IEEE-754 finite floating-point linear domain with pre- and post-blend finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_8UC1 | Background input CV_8UC1 defines output resolution, channel count, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_8UC1 exact MatType. | 8-bit unsigned [0, 255] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_8UC3 | Background input CV_8UC3 defines output resolution, channel count, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_8UC3 exact MatType. | 8-bit unsigned [0, 255] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_8UC4 | Background input CV_8UC4 defines output resolution, channel count, and target bit depth. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_8UC4 exact MatType. | 8-bit unsigned [0, 255] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_16SC1 | Bit depth CV_16SC1 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_16SC3 | Bit depth CV_16SC3 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_16SC4 | Bit depth CV_16SC4 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_32SC1 | Bit depth CV_32SC1 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_32SC3 | Bit depth CV_32SC3 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_32SC4 | Bit depth CV_32SC4 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_64FC1 | Bit depth CV_64FC1 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_64FC3 | Bit depth CV_64FC3 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_64FC4 | Bit depth CV_64FC4 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_8SC1 | Bit depth CV_8SC1 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_8SC3 | Bit depth CV_8SC3 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_8SC4 | Bit depth CV_8SC4 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_16SC2 | Two-channel (CV_16SC2) layout is unsupported for ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_16UC2 | Two-channel (CV_16UC2) layout is unsupported for ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_32FC2 | Two-channel (CV_32FC2) layout is unsupported for ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_32SC2 | Two-channel (CV_32SC2) layout is unsupported for ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_64FC2 | Two-channel (CV_64FC2) layout is unsupported for ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_8SC2 | Two-channel (CV_8SC2) layout is unsupported for ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Background` | Default | CV_8UC2 | Two-channel (CV_8UC2) layout is unsupported for ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_16SC1 | Bit depth CV_16SC1 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_16SC3 | Bit depth CV_16SC3 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_16SC4 | Bit depth CV_16SC4 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_32SC1 | Bit depth CV_32SC1 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_32SC3 | Bit depth CV_32SC3 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_32SC4 | Bit depth CV_32SC4 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_64FC1 | Bit depth CV_64FC1 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_64FC3 | Bit depth CV_64FC3 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_64FC4 | Bit depth CV_64FC4 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_8SC1 | Bit depth CV_8SC1 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_8SC3 | Bit depth CV_8SC3 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_8SC4 | Bit depth CV_8SC4 is not supported by ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_16UC1 | Foreground input CV_16UC1 must match Background depth and channel count; resized to Background resolution when dimensions differ. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_16UC1 exact MatType. | 16-bit unsigned [0, 65535] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_16UC3 | Foreground input CV_16UC3 must match Background depth and channel count; resized to Background resolution when dimensions differ. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_16UC3 exact MatType. | 16-bit unsigned [0, 65535] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_16UC4 | Foreground input CV_16UC4 must match Background depth and channel count; resized to Background resolution when dimensions differ. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_16UC4 exact MatType. | 16-bit unsigned [0, 65535] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_32FC1 | Foreground input CV_32FC1 must match Background depth and channel count; resized to Background resolution when dimensions differ. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_32FC1 exact MatType. | 32-bit IEEE-754 finite floating-point linear domain with pre- and post-blend finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_32FC3 | Foreground input CV_32FC3 must match Background depth and channel count; resized to Background resolution when dimensions differ. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_32FC3 exact MatType. | 32-bit IEEE-754 finite floating-point linear domain with pre- and post-blend finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_32FC4 | Foreground input CV_32FC4 must match Background depth and channel count; resized to Background resolution when dimensions differ. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_32FC4 exact MatType. | 32-bit IEEE-754 finite floating-point linear domain with pre- and post-blend finite range gates. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_8UC1 | Foreground input CV_8UC1 must match Background depth and channel count; resized to Background resolution when dimensions differ. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_8UC1 exact MatType. | 8-bit unsigned [0, 255] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_8UC3 | Foreground input CV_8UC3 must match Background depth and channel count; resized to Background resolution when dimensions differ. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_8UC3 exact MatType. | 8-bit unsigned [0, 255] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_8UC4 | Foreground input CV_8UC4 must match Background depth and channel count; resized to Background resolution when dimensions differ. | `Allowed` | `VerifiedSupport` | None | Output Image preserves CV_8UC4 exact MatType. | 8-bit unsigned [0, 255] linear domain with saturation arithmetic. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_16SC2 | Two-channel (CV_16SC2) layout is unsupported for ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_16UC2 | Two-channel (CV_16UC2) layout is unsupported for ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_32FC2 | Two-channel (CV_32FC2) layout is unsupported for ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_32SC2 | Two-channel (CV_32SC2) layout is unsupported for ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_64FC2 | Two-channel (CV_64FC2) layout is unsupported for ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_8SC2 | Two-channel (CV_8SC2) layout is unsupported for ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Foreground` | Default | CV_8UC2 | Two-channel (CV_8UC2) layout is unsupported for ImageBlend. | `Rejected` | `VerifiedRejection` | None | No output; rejected before native weighted blending. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`434D5FCE22F083211159902D74CFBB835252C3FCFF1E9E0FAEBBF4BFC35CA705`
- `type:ClearVision.Product.Infrastructure.Operators.ImageBlendCore`
- `type:ClearVision.Product.Infrastructure.Operators.ImageBlendImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W_bg×H_bg×C) |
| 典型耗时 (Typical Latency) | 纯 SIMD 向量化线性乘加运算，百万像素图像融合耗时通常在 1~3 毫秒内 |
| 内存特征 (Memory Profile) | O(W_bg×H_bg×C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 13 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：将伪彩色热力图、分割掩膜渲染图或标准模板半透明叠加到原始采集图像上进行可视化比对
- 适合 (Suitable)：双曝光或双视角已配准同规格图像的固定比例平滑过渡混合
- 不适合 (Not Suitable)：基于第四通道（BGRA 逐像素 Alpha 掩膜）的非矩形抠图透明合成（本算子使用全局标量权重而非逐像素 Alpha 通道）
- 不适合 (Not Suitable)：通道数或数值位深不一致的前景与背景直接混合（需先统一色彩空间与位深，或改用图像加法算子）

## 已知限制 / Known Limitations
1. 背景与前景图像的通道数和数值位深（MatType）必须完全一致，否则算子会在执行前失败关闭（IMAGE_TYPE_MISMATCH）
2. 仅支持 CV_8U/CV_16U/CV_32F 与 1/3/4 通道；Alpha 与 Beta 独立配置在 [0, 1] 区间，不会自动强制约束 Alpha + Beta = 1
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-24 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
