# 光照校正 / ShadingCorrection

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ShadingCorrectionOperator` |
| 枚举值 (Enum) | `OperatorType.ShadingCorrection` |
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
该算子用于通过白板平场、鲁棒 2D 多项式照度曲面、降采样形态学背景包络或高斯/顶帽模型校正光照不均与镜头暗角。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多模型平场照度补偿与阴影暗角校正` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：单通道直接处理，三通道按 ColorMode 在 YUV 亮度通道（LumaOnly）或逐通道（PerChannel）估计背景照度场（支持外部白板背景、大核高斯、最高 64 维网格 6 轮迭代鲁棒 2/3 阶多项式曲面、降采样形态学开/闭包络及形态学顶帽），除顶帽外统一在 32F/64F 浮点域执行扣除暗偏置与最大增益限幅的安全平场除法并还原位深。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Background`。
- 参数解析覆盖 10 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `ShadingCorrectionEngine.FitRobustPolynomialBackground / ShadingCorrectionEngine.ApplySafeFlatFieldDivision / Cv2.GaussianBlur / Cv2.MorphologyEx`
- `Cv2.GaussianBlur`
- `Cv2.MorphologyEx`
- `Cv2.Split`
- `Cv2.Merge`
- `Cv2.CvtColor`
- `Cv2.MinMaxLoc`
- `Cv2.Resize`
- `Cv2.GetStructuringElement`
- `Cv2.Subtract`
- `Cv2.Min`
- `Cv2.Max`
- `ShadingCorrectionEngine.FitRobustPolynomialBackground`
- `ShadingCorrectionEngine.ApplySafeFlatFieldDivision`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Method` | 方法 | `enum` | GaussianModel | DivideByBackground/背景平场除法；GaussianModel/高斯背景模型；MorphologicalTopHat/形态学顶帽；PolynomialSurface/鲁棒多项式曲面；MorphologicalBackground/降采样形态学背景 | Yes | 背景照度建模与校正方法：支持外部白板平场除法、大核高斯背景、形态学顶帽差值、鲁棒二维多项式曲面拟合及降采样形态学背景包络。 |
| `KernelSize` | 核大小 | `int` | 51 | [3, 501] | Yes | 高斯模型、形态学顶帽或形态学背景在原图尺度下的背景窗口尺寸（单位 px，范围 3~501，偶数自动加 1 转为奇数），应大于待保留前景目标宽度。 |
| `ColorMode` | Color Mode | `enum` | LumaOnly | LumaOnly/仅亮度通道；PerChannel/逐通道独立处理 | Yes | 三通道彩色图像校正策略：LumaOnly 仅转换至 YUV 对亮度通道校正以保持色调，PerChannel 对 BGR 三通道分别独立校正（可同时校正光源色温梯度）。 |
| `PolynomialOrder` | Polynomial Order | `enum` | 2 | 2/2阶曲面；3/3阶曲面 | Yes | 仅鲁棒多项式曲面模式生效的二维照度曲面阶数：2 阶适合对称镜头暗角与线性渐变，3 阶适合含拐点的非对称复杂照明分布。 |
| `ForegroundPolarity` | Foreground Polarity | `enum` | DarkForeground | DarkForeground/暗目标(亮背景)；BrightForeground/亮目标(暗背景)；Auto/自动双侧 | Yes | 仅鲁棒多项式曲面与形态学背景生效的前景目标极性先验，用于在拟合时抑制暗目标（闭运算/非对称权重）、亮目标（开运算）或自动判断。 |
| `MaxGain` | Max Gain | `double` | 4 | [1, 20] | Yes | 非顶帽模式平场除法允许的最大像素放大增益上限（单位 倍，范围 1.0~20.0），防止极暗阴影区补偿过度导致噪声失控。 |
| `DarkOffset` | Dark Offset | `double` | 0 | [0, 65535] | Yes | 非顶帽模式平场除法中从源像素和背景像素同步扣除的暗场基底偏置值（范围 0~65535.0，对应无光暗电流电平）。 |
| `TargetLevelMode` | Target Level Mode | `enum` | BackgroundMedian | BackgroundMedian/背景中位数；BackgroundMean/背景均值；Fixed/固定电平 | Yes | 非顶帽模式平场校正后的目标基准背景电平确定方式：可自动对齐估计背景的中位数、均值，或映射至用户指定的固定电平。 |
| `TargetLevel` | Target Level | `double` | 180 | [1E-06, 65535] | Yes | 当 TargetLevelMode 为 Fixed 时平场校正映射的目标背景亮度值（范围 0.000001~65535.0，必须严格大于 DarkOffset）。 |
| `DownsampleFactor` | Downsample Factor | `int` | 4 | [1, 16] | Yes | 仅降采样形态学背景模式生效的空间降采样倍率（范围 1~16，1 表示原尺寸），在缩小图上执行大核开闭包络提取以大幅降低耗时。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待补偿光照不均与暗角的输入图像，支持 CV_8U、CV_16U、CV_32F 或 CV_64F 位深的 1 通道或 3 通道图像（拒绝 NaN/Infinity；CV_64FC3 仅支持 PerChannel）。 |
| `Background` | 背景图像 | `Image` | No | 仅在 Method 为 DivideByBackground 时必填的参考白板/平场背景图（尺寸与位深须与输入图像一致，3 通道输入可配 1 或 3 通道背景）；其他模式下严禁传入。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 校正图像 | `Image` | 完成照度均匀化或顶帽背景扣除后的输出图像，保留输入图像的分辨率、通道数与数值位深。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `DarkOffset` | metadata; - | visible: -; hidden: ALL(Method == MorphologicalTopHat) | enabled: -; disabled: ALL(Method == MorphologicalTopHat) | ALL(Method == MorphologicalTopHat) | - | - | `SHADING_FLATFIELD_PARAMS_IGNORED_IN_TOPHAT` |
| `DownsampleFactor` | metadata; - | visible: -; hidden: ALL(Method != MorphologicalBackground) | enabled: -; disabled: ALL(Method != MorphologicalBackground) | ALL(Method != MorphologicalBackground) | - | - | `SHADING_DOWNSAMPLE_ONLY_FOR_MORPH_BG` |
| `ForegroundPolarity` | metadata; - | visible: -; hidden: ALL(Method != PolynomialSurface && Method != MorphologicalBackground) | enabled: -; disabled: ALL(Method != PolynomialSurface && Method != MorphologicalBackground) | ALL(Method != PolynomialSurface && Method != MorphologicalBackground) | - | - | `SHADING_POLARITY_ONLY_FOR_ROBUST_BG` |
| `KernelSize` | metadata; - | visible: -; hidden: ANY(Method == DivideByBackground \|\| Method == PolynomialSurface) | enabled: -; disabled: ANY(Method == DivideByBackground \|\| Method == PolynomialSurface) | ANY(Method == DivideByBackground \|\| Method == PolynomialSurface) | - | - | `SHADING_KERNEL_ONLY_FOR_LOCAL_METHODS` |
| `MaxGain` | metadata; - | visible: -; hidden: ALL(Method == MorphologicalTopHat) | enabled: -; disabled: ALL(Method == MorphologicalTopHat) | ALL(Method == MorphologicalTopHat) | - | - | `SHADING_FLATFIELD_PARAMS_IGNORED_IN_TOPHAT` |
| `PolynomialOrder` | metadata; - | visible: -; hidden: ALL(Method != PolynomialSurface) | enabled: -; disabled: ALL(Method != PolynomialSurface) | ALL(Method != PolynomialSurface) | - | - | `SHADING_POLY_ORDER_ONLY_FOR_POLYNOMIAL` |
| `TargetLevel` | metadata; - | visible: -; hidden: ANY(Method == MorphologicalTopHat \|\| TargetLevelMode != Fixed) | enabled: -; disabled: ANY(Method == MorphologicalTopHat \|\| TargetLevelMode != Fixed) | ANY(Method == MorphologicalTopHat \|\| TargetLevelMode != Fixed) | - | - | `SHADING_TARGET_LEVEL_ONLY_FOR_FIXED_MODE` |
| `TargetLevelMode` | metadata; - | visible: -; hidden: ALL(Method == MorphologicalTopHat) | enabled: -; disabled: ALL(Method == MorphologicalTopHat) | ALL(Method == MorphologicalTopHat) | - | - | `SHADING_FLATFIELD_PARAMS_IGNORED_IN_TOPHAT` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Background` | Allowed:16, Rejected:64, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F, CV_64F | CV_8U, CV_16U, CV_32F, CV_64F | 1, 3 | Background is admitted only when Method=DivideByBackground; all self-estimated methods reject Background. | Background converts BGR -> gray only for LumaOnly C3; PerChannel splits matching C3 or shares C1. | Matches primary Image output depth and channel count. | Background must match primary Image size and depth. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_BACKGROUND_DEPTH_UNSUPPORTED` | `2.1` |
| `Image` | Allowed:75, Rejected:5, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F, CV_64F | CV_8U, CV_16U, CV_32F, CV_64F | 1, 3 | Admission is resolved by Method + ColorMode + exact depth/channel pair. | Only the exact LumaOnly color variants perform BGR/YUV conversion; CV_64FC3 LumaOnly is rejected. | Preserve admitted input depth and channel count. | No generic normalization; each admitted depth keeps its native numeric domain. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Background` | DivideByBackground:LumaOnly | CV_8UC1, CV_16UC1 | Background is admitted only for DivideByBackground and must match the primary image size/depth; C1 primary images require C1 background, while C3 accepts C1 or C3. | `Allowed` | `VerifiedSupport` | C3 background -> gray luma; C1 is used directly. | Output follows the primary Image depth/channel contract. | Background and primary Image must use the same admitted depth and size. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Background` | DivideByBackground:LumaOnly | CV_32FC1, CV_64FC1 | Background is admitted only for DivideByBackground and must match the primary image size/depth; C1 primary images require C1 background, while C3 accepts C1 or C3. | `Allowed` | `VerifiedSupport` | C3 background -> gray luma; C1 is used directly. | Output follows the primary Image depth/channel contract. | Background and primary Image must use the same admitted depth and size. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Background` | DivideByBackground:LumaOnly | CV_8UC3, CV_16UC3 | Background is admitted only for DivideByBackground and must match the primary image size/depth; C1 primary images require C1 background, while C3 accepts C1 or C3. | `Allowed` | `VerifiedConversion` | C3 background -> gray luma; C1 is used directly. | Output follows the primary Image depth/channel contract. | Background and primary Image must use the same admitted depth and size. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Background` | DivideByBackground:LumaOnly | CV_32FC3, CV_64FC3 | Background is admitted only for DivideByBackground and must match the primary image size/depth; C1 primary images require C1 background, while C3 accepts C1 or C3. | `Allowed` | `VerifiedConversion` | C3 background -> gray luma; C1 is used directly. | Output follows the primary Image depth/channel contract. | Background and primary Image must use the same admitted depth and size. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Background` | DivideByBackground:PerChannel | CV_8UC1, CV_8UC3, CV_16UC1, CV_16UC3 | Background is admitted only for DivideByBackground and must match the primary image size/depth; C1 primary images require C1 background, while C3 accepts C1 or C3. | `Allowed` | `VerifiedSupport` | C3 background is split per channel; C1 is shared across channels. | Output follows the primary Image depth/channel contract. | Background and primary Image must use the same admitted depth and size. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Background` | DivideByBackground:PerChannel | CV_32FC1, CV_32FC3, CV_64FC1, CV_64FC3 | Background is admitted only for DivideByBackground and must match the primary image size/depth; C1 primary images require C1 background, while C3 accepts C1 or C3. | `Allowed` | `VerifiedSupport` | C3 background is split per channel; C1 is shared across channels. | Output follows the primary Image depth/channel contract. | Background and primary Image must use the same admitted depth and size. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Background` | GaussianModel:LumaOnly | CV_8UC1, CV_8UC3, CV_16UC1, CV_16UC3, CV_32FC1, CV_32FC3, CV_64FC1, CV_64FC3 | Background is not consumed when Method=GaussianModel. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_BACKGROUND_MODE_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Background` | GaussianModel:PerChannel | CV_8UC1, CV_8UC3, CV_16UC1, CV_16UC3, CV_32FC1, CV_32FC3, CV_64FC1, CV_64FC3 | Background is not consumed when Method=GaussianModel. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_BACKGROUND_MODE_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Background` | MorphologicalBackground:LumaOnly | CV_8UC1, CV_8UC3, CV_16UC1, CV_16UC3, CV_32FC1, CV_32FC3, CV_64FC1, CV_64FC3 | Background is not consumed when Method=MorphologicalBackground. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_BACKGROUND_MODE_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Background` | MorphologicalBackground:PerChannel | CV_8UC1, CV_8UC3, CV_16UC1, CV_16UC3, CV_32FC1, CV_32FC3, CV_64FC1, CV_64FC3 | Background is not consumed when Method=MorphologicalBackground. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_BACKGROUND_MODE_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Background` | MorphologicalTopHat:LumaOnly | CV_8UC1, CV_8UC3, CV_16UC1, CV_16UC3, CV_32FC1, CV_32FC3, CV_64FC1, CV_64FC3 | Background is not consumed when Method=MorphologicalTopHat. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_BACKGROUND_MODE_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Background` | MorphologicalTopHat:PerChannel | CV_8UC1, CV_8UC3, CV_16UC1, CV_16UC3, CV_32FC1, CV_32FC3, CV_64FC1, CV_64FC3 | Background is not consumed when Method=MorphologicalTopHat. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_BACKGROUND_MODE_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Background` | PolynomialSurface:LumaOnly | CV_8UC1, CV_8UC3, CV_16UC1, CV_16UC3, CV_32FC1, CV_32FC3, CV_64FC1, CV_64FC3 | Background is not consumed when Method=PolynomialSurface. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_BACKGROUND_MODE_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Background` | PolynomialSurface:PerChannel | CV_8UC1, CV_8UC3, CV_16UC1, CV_16UC3, CV_32FC1, CV_32FC3, CV_64FC1, CV_64FC3 | Background is not consumed when Method=PolynomialSurface. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_BACKGROUND_MODE_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | DivideByBackground:LumaOnly | CV_8UC1, CV_16UC1 | Method=DivideByBackground; ColorMode=LumaOnly; single-channel input bypasses color conversion. | `Allowed` | `VerifiedSupport` | None | Preserve input depth; output C1. | Preserve the admitted source numeric domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | DivideByBackground:LumaOnly | CV_32FC1, CV_64FC1 | Method=DivideByBackground; ColorMode=LumaOnly; single-channel input bypasses color conversion. | `Allowed` | `VerifiedSupport` | None | Preserve input depth; output C1. | Preserve the admitted source numeric domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | DivideByBackground:LumaOnly | CV_8UC3, CV_16UC3 | Method=DivideByBackground; ColorMode=LumaOnly; the installed BGR/YUV path admits 8U, 16U and 32F color images. | `Allowed` | `VerifiedConversion` | BGR -> YUV, correct Y, then YUV -> BGR without depth scaling. | Preserve admitted input depth; output C3. | Preserve the admitted source numeric domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | DivideByBackground:LumaOnly | CV_32FC3 | Method=DivideByBackground; ColorMode=LumaOnly; the installed BGR/YUV path admits 8U, 16U and 32F color images. | `Allowed` | `VerifiedConversion` | BGR -> YUV, correct Y, then YUV -> BGR without depth scaling. | Preserve admitted input depth; output C3. | Preserve the admitted source numeric domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | DivideByBackground:LumaOnly | CV_64FC3 | The installed OpenCV color-conversion path does not admit CV_64FC3; reject before the first native color call. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_MODE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | DivideByBackground:PerChannel | CV_8UC1, CV_8UC3, CV_16UC1, CV_16UC3 | Method=DivideByBackground; ColorMode=PerChannel; C3 is split, corrected per channel and merged. | `Allowed` | `VerifiedSupport` | C3 split/merge only; no depth scaling. C1 is corrected directly. | Preserve input depth and channel count, including CV_64F. | Preserve the admitted source numeric domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | DivideByBackground:PerChannel | CV_32FC1, CV_32FC3, CV_64FC1, CV_64FC3 | Method=DivideByBackground; ColorMode=PerChannel; C3 is split, corrected per channel and merged. | `Allowed` | `VerifiedSupport` | C3 split/merge only; no depth scaling. C1 is corrected directly. | Preserve input depth and channel count, including CV_64F. | Preserve the admitted source numeric domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | GaussianModel:LumaOnly | CV_8UC1, CV_16UC1 | Method=GaussianModel; ColorMode=LumaOnly; single-channel input bypasses color conversion. | `Allowed` | `VerifiedSupport` | None | Preserve input depth; output C1. | Preserve the admitted source numeric domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | GaussianModel:LumaOnly | CV_32FC1, CV_64FC1 | Method=GaussianModel; ColorMode=LumaOnly; single-channel input bypasses color conversion. | `Allowed` | `VerifiedSupport` | None | Preserve input depth; output C1. | Preserve the admitted source numeric domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | GaussianModel:LumaOnly | CV_8UC3, CV_16UC3 | Method=GaussianModel; ColorMode=LumaOnly; the installed BGR/YUV path admits 8U, 16U and 32F color images. | `Allowed` | `VerifiedConversion` | BGR -> YUV, correct Y, then YUV -> BGR without depth scaling. | Preserve admitted input depth; output C3. | Preserve the admitted source numeric domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | GaussianModel:LumaOnly | CV_32FC3 | Method=GaussianModel; ColorMode=LumaOnly; the installed BGR/YUV path admits 8U, 16U and 32F color images. | `Allowed` | `VerifiedConversion` | BGR -> YUV, correct Y, then YUV -> BGR without depth scaling. | Preserve admitted input depth; output C3. | Preserve the admitted source numeric domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | GaussianModel:LumaOnly | CV_64FC3 | The installed OpenCV color-conversion path does not admit CV_64FC3; reject before the first native color call. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_MODE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | GaussianModel:PerChannel | CV_8UC1, CV_8UC3, CV_16UC1, CV_16UC3 | Method=GaussianModel; ColorMode=PerChannel; C3 is split, corrected per channel and merged. | `Allowed` | `VerifiedSupport` | C3 split/merge only; no depth scaling. C1 is corrected directly. | Preserve input depth and channel count, including CV_64F. | Preserve the admitted source numeric domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | GaussianModel:PerChannel | CV_32FC1, CV_32FC3, CV_64FC1, CV_64FC3 | Method=GaussianModel; ColorMode=PerChannel; C3 is split, corrected per channel and merged. | `Allowed` | `VerifiedSupport` | C3 split/merge only; no depth scaling. C1 is corrected directly. | Preserve input depth and channel count, including CV_64F. | Preserve the admitted source numeric domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | MorphologicalBackground:LumaOnly | CV_8UC1, CV_16UC1 | Method=MorphologicalBackground; ColorMode=LumaOnly; single-channel input bypasses color conversion. | `Allowed` | `VerifiedSupport` | None | Preserve input depth; output C1. | Preserve the admitted source numeric domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | MorphologicalBackground:LumaOnly | CV_32FC1, CV_64FC1 | Method=MorphologicalBackground; ColorMode=LumaOnly; single-channel input bypasses color conversion. | `Allowed` | `VerifiedSupport` | None | Preserve input depth; output C1. | Preserve the admitted source numeric domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | MorphologicalBackground:LumaOnly | CV_8UC3, CV_16UC3 | Method=MorphologicalBackground; ColorMode=LumaOnly; the installed BGR/YUV path admits 8U, 16U and 32F color images. | `Allowed` | `VerifiedConversion` | BGR -> YUV, correct Y, then YUV -> BGR without depth scaling. | Preserve admitted input depth; output C3. | Preserve the admitted source numeric domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | MorphologicalBackground:LumaOnly | CV_32FC3 | Method=MorphologicalBackground; ColorMode=LumaOnly; the installed BGR/YUV path admits 8U, 16U and 32F color images. | `Allowed` | `VerifiedConversion` | BGR -> YUV, correct Y, then YUV -> BGR without depth scaling. | Preserve admitted input depth; output C3. | Preserve the admitted source numeric domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | MorphologicalBackground:LumaOnly | CV_64FC3 | The installed OpenCV color-conversion path does not admit CV_64FC3; reject before the first native color call. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_MODE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | MorphologicalBackground:PerChannel | CV_8UC1, CV_8UC3, CV_16UC1, CV_16UC3 | Method=MorphologicalBackground; ColorMode=PerChannel; C3 is split, corrected per channel and merged. | `Allowed` | `VerifiedSupport` | C3 split/merge only; no depth scaling. C1 is corrected directly. | Preserve input depth and channel count, including CV_64F. | Preserve the admitted source numeric domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | MorphologicalBackground:PerChannel | CV_32FC1, CV_32FC3, CV_64FC1, CV_64FC3 | Method=MorphologicalBackground; ColorMode=PerChannel; C3 is split, corrected per channel and merged. | `Allowed` | `VerifiedSupport` | C3 split/merge only; no depth scaling. C1 is corrected directly. | Preserve input depth and channel count, including CV_64F. | Preserve the admitted source numeric domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | MorphologicalTopHat:LumaOnly | CV_8UC1, CV_16UC1 | Method=MorphologicalTopHat; ColorMode=LumaOnly; single-channel input bypasses color conversion. | `Allowed` | `VerifiedSupport` | None | Preserve input depth; output C1. | Preserve the admitted source numeric domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | MorphologicalTopHat:LumaOnly | CV_32FC1, CV_64FC1 | Method=MorphologicalTopHat; ColorMode=LumaOnly; single-channel input bypasses color conversion. | `Allowed` | `VerifiedSupport` | None | Preserve input depth; output C1. | Preserve the admitted source numeric domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | MorphologicalTopHat:LumaOnly | CV_8UC3, CV_16UC3 | Method=MorphologicalTopHat; ColorMode=LumaOnly; the installed BGR/YUV path admits 8U, 16U and 32F color images. | `Allowed` | `VerifiedConversion` | BGR -> YUV, correct Y, then YUV -> BGR without depth scaling. | Preserve admitted input depth; output C3. | Preserve the admitted source numeric domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | MorphologicalTopHat:LumaOnly | CV_32FC3 | Method=MorphologicalTopHat; ColorMode=LumaOnly; the installed BGR/YUV path admits 8U, 16U and 32F color images. | `Allowed` | `VerifiedConversion` | BGR -> YUV, correct Y, then YUV -> BGR without depth scaling. | Preserve admitted input depth; output C3. | Preserve the admitted source numeric domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | MorphologicalTopHat:LumaOnly | CV_64FC3 | The installed OpenCV color-conversion path does not admit CV_64FC3; reject before the first native color call. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_MODE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | MorphologicalTopHat:PerChannel | CV_8UC1, CV_8UC3, CV_16UC1, CV_16UC3 | Method=MorphologicalTopHat; ColorMode=PerChannel; C3 is split, corrected per channel and merged. | `Allowed` | `VerifiedSupport` | C3 split/merge only; no depth scaling. C1 is corrected directly. | Preserve input depth and channel count, including CV_64F. | Preserve the admitted source numeric domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | MorphologicalTopHat:PerChannel | CV_32FC1, CV_32FC3, CV_64FC1, CV_64FC3 | Method=MorphologicalTopHat; ColorMode=PerChannel; C3 is split, corrected per channel and merged. | `Allowed` | `VerifiedSupport` | C3 split/merge only; no depth scaling. C1 is corrected directly. | Preserve input depth and channel count, including CV_64F. | Preserve the admitted source numeric domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | PolynomialSurface:LumaOnly | CV_8UC1, CV_16UC1 | Method=PolynomialSurface; ColorMode=LumaOnly; single-channel input bypasses color conversion. | `Allowed` | `VerifiedSupport` | None | Preserve input depth; output C1. | Preserve the admitted source numeric domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | PolynomialSurface:LumaOnly | CV_32FC1, CV_64FC1 | Method=PolynomialSurface; ColorMode=LumaOnly; single-channel input bypasses color conversion. | `Allowed` | `VerifiedSupport` | None | Preserve input depth; output C1. | Preserve the admitted source numeric domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | PolynomialSurface:LumaOnly | CV_8UC3, CV_16UC3 | Method=PolynomialSurface; ColorMode=LumaOnly; the installed BGR/YUV path admits 8U, 16U and 32F color images. | `Allowed` | `VerifiedConversion` | BGR -> YUV, correct Y, then YUV -> BGR without depth scaling. | Preserve admitted input depth; output C3. | Preserve the admitted source numeric domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | PolynomialSurface:LumaOnly | CV_32FC3 | Method=PolynomialSurface; ColorMode=LumaOnly; the installed BGR/YUV path admits 8U, 16U and 32F color images. | `Allowed` | `VerifiedConversion` | BGR -> YUV, correct Y, then YUV -> BGR without depth scaling. | Preserve admitted input depth; output C3. | Preserve the admitted source numeric domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | PolynomialSurface:LumaOnly | CV_64FC3 | The installed OpenCV color-conversion path does not admit CV_64FC3; reject before the first native color call. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_MODE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | PolynomialSurface:PerChannel | CV_8UC1, CV_8UC3, CV_16UC1, CV_16UC3 | Method=PolynomialSurface; ColorMode=PerChannel; C3 is split, corrected per channel and merged. | `Allowed` | `VerifiedSupport` | C3 split/merge only; no depth scaling. C1 is corrected directly. | Preserve input depth and channel count, including CV_64F. | Preserve the admitted source numeric domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | PolynomialSurface:PerChannel | CV_32FC1, CV_32FC3, CV_64FC1, CV_64FC3 | Method=PolynomialSurface; ColorMode=PerChannel; C3 is split, corrected per channel and merged. | `Allowed` | `VerifiedSupport` | C3 split/merge only; no depth scaling. C1 is corrected directly. | Preserve input depth and channel count, including CV_64F. | Preserve the admitted source numeric domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`9A430A362C74C333E4AA42528BF29867A49106F039F4221FC122C03C99E2C285`
- `type:ClearVision.Product.Infrastructure.Operators.ShadingCorrectionEngine`
- `type:ClearVision.Product.Infrastructure.Operators.ShadingCorrectionExactImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `AppliedTargetLevel` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `BackgroundMax` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `BackgroundMean` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `BackgroundMin` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Channels` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `ClampedPixelRatio` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 平场/多项式曲面展开约 O(W×H×C)，降采样形态学约 O((W/D)×(H/D)×(K/D)² + W×H)，大核高斯约 O(W×H×K) |
| 典型耗时 (Typical Latency) | PolynomialSurface（64 维网格拟合）与带 DownsampleFactor 的 MorphologicalBackground 在百万像素图像上通常仅需数毫秒至十余毫秒；大核原分辨率高斯/顶帽随 KernelSize 增大而升高 |
| 内存特征 (Memory Profile) | O(W×H×C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 15 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：广角镜头四周暗角（Vignetting）、单侧斜射光源渐变阴影或线阵相机横向照度衰减的平场均匀化补偿
- 适合 (Suitable)：无参考白板图时在含局部缺陷或字符的工作图上直接通过鲁棒多项式曲面或降采样形态学包络拟合并消除低频背景起伏
- 不适合 (Not Suitable)：前景目标占据画面绝大部分面积且无足够真实背景区域可供采样时的无参考单图背景估计（应改用预先采集的标准白板走 DivideByBackground 模式）
- 不适合 (Not Suitable)：镜面金属局部强烈过曝饱和区域（像素已截断到满量程，平场除法无法恢复丢失的高光纹理细节）

## 已知限制 / Known Limitations
1. 仅支持 1 通道或 3 通道图像（CV_8U/CV_16U/CV_32F/CV_64F 且拒绝 NaN/Infinity），其中双精度三通道 CV_64FC3 不支持 LumaOnly 模式（需改用 PerChannel）
2. Background 输入端口仅在 Method=DivideByBackground 时必填且要求分辨率与位深严格一致；在其他 4 种自估计模式下若连接传入了 Background 图像会直接报错拒绝
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
