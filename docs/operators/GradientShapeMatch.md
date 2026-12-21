# 梯度形状匹配 / GradientShapeMatch

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `GradientShapeMatchOperator` |
| 枚举值 (Enum) | `OperatorType.GradientShapeMatch` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `MatchingAndLocalization` |
| 分类 (Category) | 匹配与定位 |
| 分类顺序 (CategoryOrder) | 5 |
| 版本 (Version) | `1.3.0` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:MatchingAndLocalization`, `分类显示:匹配与定位`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于基于梯度方向特征的形状匹配，支持可选 ROI 搜索。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `梯度方向量化形状匹配` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：将模板边缘梯度方向量化为 8 个方向区间，围绕 (W-1)*0.5 几何中心按包含 0° 基准的对称角度网格预训练旋转模板库，在全图或裁剪后的有效 ROI 子图内按方向一致率检索峰值并还原至原图坐标；支持 TopK 方向椭圆 NMS 以及基于 SHA256 指纹的引用计数 LRU 模板缓存。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Template`。
- 参数解析覆盖 12 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `GradientShapeMatchCore + OpenCvSharp.Cv2.Sobel（8 方向区间量化、零点锚定旋转模板库、由粗到精峰值搜索与方向椭圆 NMS）`
- `Cv2.Sobel`
- `Cv2.ImDecode`
- `Cv2.CheckRange`
- `Cv2.MinMaxLoc`
- `Cv2.Split`
- `Cv2.Add`
- `Cv2.Compare`
- `Cv2.Line`
- `Cv2.GetTextSize`
- `Cv2.PutText`
- `File.Exists`
- `File.ReadAllBytes`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `TemplatePath` | 模板路径 | `file` | "" | - | No | 离线模板图像文件路径；仅在未连接 Template 输入端口时加载，支持文件指纹缓存刷新。 |
| `MinScore` | 最小分数(%) | `double` | 80 | [0, 100] | Yes | 判定有效匹配的最低梯度方向一致率百分比阈值（0~100%）。 |
| `TopK` | 返回候选数 | `int` | 1 | [1, 10] | Yes | 经过方向椭圆非极大值抑制（NMS）后最多返回的高分匹配目标数量（1~10）。 |
| `AngleRange` | 角度范围(度) | `int` | 180 | [0, 180] | Yes | 对称旋转搜索半范围（单位：°，0~180），实际训练与搜索区间为 [-AngleRange, +AngleRange]。 |
| `AngleStep` | 角度步长 | `int` | 1 | [1, 10] | Yes | 构建旋转梯度模板库的角度采样间隔（单位：°，1~10），步长越小角度越准但模板数越多。 |
| `MagnitudeThreshold` | 梯度阈值 | `int` | 30 | [0, 255] | Yes | 提取有效边缘梯度特征点的最小梯度幅值阈值（0~255），用于滤除平坦区域噪声。 |
| `EnableCache` | 启用缓存 | `bool` | true | - | Yes | 是否启用基于模板内容哈希与角度参数索引的引用计数 LRU 匹配器缓存（最多 8 项）。 |
| `UseRoi` | 使用 ROI | `bool` | false | - | Yes | 是否仅在由 RoiX、RoiY、RoiWidth、RoiHeight 指定的矩形区域内执行匹配搜索。 |
| `RoiX` | ROIX | `int` | 0 | [0, 100000] | Yes | 启用 UseRoi 时，搜索区域左上角在场景图像中的 X 像素坐标（单位：px）。 |
| `RoiY` | ROIY | `int` | 0 | [0, 100000] | Yes | 启用 UseRoi 时，搜索区域左上角在场景图像中的 Y 像素坐标（单位：px）。 |
| `RoiWidth` | ROI宽度 | `int` | 0 | [0, 100000] | Yes | 启用 UseRoi 时搜索区域的像素宽度（单位：px，启用 ROI 时必须大于 0）。 |
| `RoiHeight` | ROI高度 | `int` | 0 | [0, 100000] | Yes | 启用 UseRoi 时搜索区域的像素高度（单位：px，启用 ROI 时必须大于 0）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 搜索图像 | `Image` | Yes | 待检索的场景图像，支持灰度图或彩色图，可通过 UseRoi 限定局部搜索窗口。 |
| `Template` | 模板图像 | `Image` | No | 可选在线模板图像；连接后优先于 TemplatePath 参数训练旋转梯度模板库。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 标注了各匹配目标中心十字、旋转包围框、匹配分数百分比与旋转角的可视化图像。 |
| `Position` | 匹配位置 | `Point` | 最优匹配目标在场景图像中的中心像素坐标 Position(X, Y)；未匹配时输出 (0, 0)。 |
| `Angle` | 旋转角度 | `Float` | 最优匹配目标相对于模板的估计旋转角度（单位：°）。 |
| `IsMatch` | 是否匹配 | `Boolean` | 场景中是否至少检出 1 个达到 MinScore 分数阈值的有效目标。 |
| `Score` | 匹配分数 | `Float` | 最优匹配目标的梯度方向一致率得分（单位：%，范围 0~100）。 |
| `Matches` | 匹配列表 | `Any` | 按分数排序的有效匹配字典列表，每项包含 Position、X、Y、Angle、Score、BoundingBox 与 Corners 字段。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `RoiHeight` | metadata; ALL(UseRoi == true) | visible: -; hidden: ALL(UseRoi == false) | enabled: -; disabled: ALL(UseRoi == false) | ALL(UseRoi == false) | - | - | `TEMPLATE_MATCHING_ROI_ONLY_WHEN_ENABLED` |
| `RoiWidth` | metadata; ALL(UseRoi == true) | visible: -; hidden: ALL(UseRoi == false) | enabled: -; disabled: ALL(UseRoi == false) | ALL(UseRoi == false) | - | - | `TEMPLATE_MATCHING_ROI_ONLY_WHEN_ENABLED` |
| `RoiX` | metadata; - | visible: -; hidden: ALL(UseRoi == false) | enabled: -; disabled: ALL(UseRoi == false) | ALL(UseRoi == false) | - | - | `TEMPLATE_MATCHING_ROI_ONLY_WHEN_ENABLED` |
| `RoiY` | metadata; - | visible: -; hidden: ALL(UseRoi == false) | enabled: -; disabled: ALL(UseRoi == false) | ALL(UseRoi == false) | - | - | `TEMPLATE_MATCHING_ROI_ONLY_WHEN_ENABLED` |
| `TemplatePath` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | template_resource | Template | `GRADIENT_SHAPE_MATCH_TEMPLATE_FROM_PORT_OR_FILE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U | 1, 3, 4 | Verified support for CV_8U, CV_16U, CV_16S, and finite CV_32F/CV_64F grayscale, BGR, and BGRA inputs. | Explicit color-to-gray conversion (BT.601 weighted Split+Add for CV_16S/CV_64F) and joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 prior to Sobel gradient extraction. | Visualization Image output is CV_8UC3. | 8-bit 0..255 working intensity domain. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `Template` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U | 1, 3, 4 | Verified support for CV_8U, CV_16U, CV_16S, and finite CV_32F/CV_64F grayscale, BGR, and BGRA inputs. | Explicit color-to-gray conversion (BT.601 weighted Split+Add for CV_16S/CV_64F) and joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 prior to Sobel gradient extraction. | Visualization Image output is CV_8UC3. | 8-bit 0..255 working intensity domain. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_16SC1 | CV_16S 1-channel input is supported via explicit grayscale conversion and affine range quantization to CV_8UC1. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_16SC3 | CV_16S 3-channel input is supported via explicit grayscale conversion and affine range quantization to CV_8UC1. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_16SC4 | CV_16S 4-channel input is supported via explicit grayscale conversion and affine range quantization to CV_8UC1. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_16UC1 | CV_16U 1-channel input is supported via explicit grayscale conversion and affine range quantization to CV_8UC1. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_16UC3 | CV_16U 3-channel input is supported via explicit grayscale conversion and affine range quantization to CV_8UC1. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_16UC4 | CV_16U 4-channel input is supported via explicit grayscale conversion and affine range quantization to CV_8UC1. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_8UC1 | CV_8U 1-channel input is supported via explicit grayscale conversion and affine range quantization to CV_8UC1. | `Allowed` | `VerifiedSupport` | Direct CV_8UC1 Sobel gradient extraction without depth conversion. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_8UC3 | CV_8U 3-channel input is supported via explicit grayscale conversion and affine range quantization to CV_8UC1. | `Allowed` | `VerifiedConversion` | BGR/BGRA converted to CV_8UC1 grayscale via explicit color conversion before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_8UC4 | CV_8U 4-channel input is supported via explicit grayscale conversion and affine range quantization to CV_8UC1. | `Allowed` | `VerifiedConversion` | BGR/BGRA converted to CV_8UC1 grayscale via explicit color conversion before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_32FC1 | Finite CV_32F 1-channel input is converted to CV_8UC1 working grayscale before Sobel gradient shape matching. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_32FC3 | Finite CV_32F 3-channel input is converted to CV_8UC1 working grayscale before Sobel gradient shape matching. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_32FC4 | Finite CV_32F 4-channel input is converted to CV_8UC1 working grayscale before Sobel gradient shape matching. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_64FC1 | Finite CV_64F 1-channel input is converted to CV_8UC1 working grayscale before Sobel gradient shape matching. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_64FC3 | Finite CV_64F 3-channel input is converted to CV_8UC1 working grayscale before Sobel gradient shape matching. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_64FC4 | Finite CV_64F 4-channel input is converted to CV_8UC1 working grayscale before Sobel gradient shape matching. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout for gradient shape matching. | `Rejected` | `VerifiedRejection` | None | No output; rejected prior to native image processing. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | Unsupported bit depth for gradient shape matching. | `Rejected` | `VerifiedRejection` | None | No output; rejected prior to native image processing. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_16SC1 | CV_16S 1-channel input is supported via explicit grayscale conversion and affine range quantization to CV_8UC1. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_16SC3 | CV_16S 3-channel input is supported via explicit grayscale conversion and affine range quantization to CV_8UC1. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_16SC4 | CV_16S 4-channel input is supported via explicit grayscale conversion and affine range quantization to CV_8UC1. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_16UC1 | CV_16U 1-channel input is supported via explicit grayscale conversion and affine range quantization to CV_8UC1. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_16UC3 | CV_16U 3-channel input is supported via explicit grayscale conversion and affine range quantization to CV_8UC1. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_16UC4 | CV_16U 4-channel input is supported via explicit grayscale conversion and affine range quantization to CV_8UC1. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_8UC1 | CV_8U 1-channel input is supported via explicit grayscale conversion and affine range quantization to CV_8UC1. | `Allowed` | `VerifiedSupport` | Direct CV_8UC1 Sobel gradient extraction without depth conversion. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_8UC3 | CV_8U 3-channel input is supported via explicit grayscale conversion and affine range quantization to CV_8UC1. | `Allowed` | `VerifiedConversion` | BGR/BGRA converted to CV_8UC1 grayscale via explicit color conversion before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_8UC4 | CV_8U 4-channel input is supported via explicit grayscale conversion and affine range quantization to CV_8UC1. | `Allowed` | `VerifiedConversion` | BGR/BGRA converted to CV_8UC1 grayscale via explicit color conversion before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_32FC1 | Finite CV_32F 1-channel input is converted to CV_8UC1 working grayscale before Sobel gradient shape matching. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_32FC3 | Finite CV_32F 3-channel input is converted to CV_8UC1 working grayscale before Sobel gradient shape matching. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_32FC4 | Finite CV_32F 4-channel input is converted to CV_8UC1 working grayscale before Sobel gradient shape matching. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_64FC1 | Finite CV_64F 1-channel input is converted to CV_8UC1 working grayscale before Sobel gradient shape matching. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_64FC3 | Finite CV_64F 3-channel input is converted to CV_8UC1 working grayscale before Sobel gradient shape matching. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_64FC4 | Finite CV_64F 4-channel input is converted to CV_8UC1 working grayscale before Sobel gradient shape matching. | `Allowed` | `VerifiedConversion` | C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F), then joint [min, max] linear quantization (or per-image affine range quantization when depths differ) to CV_8UC1 before Sobel gradient extraction. | Visualization output Image is CV_8UC3. | 8-bit 0..255 working intensity domain for Sobel gradient extraction and direction quantization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout for gradient shape matching. | `Rejected` | `VerifiedRejection` | None | No output; rejected prior to native image processing. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `Template` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | Unsupported bit depth for gradient shape matching. | `Rejected` | `VerifiedRejection` | None | No output; rejected prior to native image processing. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`AF6DC6B1A7A10114C92EDE01431E2FDD58A9D69E6B157A4746F5B4FD6A62E5C5`
- `type:ClearVision.Product.Infrastructure.Memory.ResourceFingerprint`
- `type:ClearVision.Product.Infrastructure.Operators.GradientShapeMatchCore`
- `type:ClearVision.Product.Infrastructure.Operators.GradientShapeMatchImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.GradientShapeMatcher`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `BoundingBox` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `CacheEnabled` | `Boolean` | 源码顶层输出字典初始化中可见字段。 |
| `Corners` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `DisplayHeight` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `DisplayWidth` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `Enabled` | `Boolean` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `MatchCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `Message` | `String` | 源码通过顶层输出字典索引赋值写入。 |
| `SearchRegion` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `TemplateHeight` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `TemplateWidth` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(T * R * S)，其中 T 为模板梯度特征数，R 为旋转模板数量，S 为待搜索区域像素数 |
| 典型耗时 (Typical Latency) | GradientShapeMatchGoldenRunner 基准：512x384 合成图像 130 个用例全部通过，平均耗时约 92 ms。 |
| 内存特征 (Memory Profile) | O(R * T) 旋转模板特征存储，另加最多 8 个条目的引用计数 LRU 缓存 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 13 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：中等光照变化下轮廓边缘清晰的刚性零件或标识定位。
- 适合 (Suitable)：目标具有明确梯度结构且旋转对称性可控的旋转不变匹配。
- 适合 (Suitable)：配合 TopK 与方向椭圆 NMS 的同视野多实例（含窄长目标）形状检出。
- 不适合 (Not Suitable)：有效梯度特征点少于 10 个的空白或极低纹理模板。
- 不适合 (Not Suitable)：存在显著尺度缩放变化的场景（本算子仅支持固定尺度匹配）。
- 不适合 (Not Suitable)：要求亚像素位姿与亚度级旋转拟合的高精度计量流程。

## 已知限制 / Known Limitations
1. Score 为匹配方向一致率百分比（一致特征数 / 模板总特征数 * 100），而非灰度归一化相关系数。
2. 进程内匹配器缓存容量上限为 8 个条目，超出后按 LRU 策略淘汰回收。
3. 低特征模板（有效梯度特征少于 10 个）会直接触发 InvalidTemplate 硬失败。
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
6. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
7. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。
8. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.3.0 | 2026-12-21 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
