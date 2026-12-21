# 亚像素边缘 / SubpixelEdgeDetection

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `SubpixelEdgeDetectionOperator` |
| 枚举值 (Enum) | `OperatorType.SubpixelEdgeDetection` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `FeatureExtraction` |
| 分类 (Category) | 特征提取 |
| 分类顺序 (CategoryOrder) | 4 |
| 版本 (Version) | `1.0.0` |
| 生命周期 (Lifecycle) | 参考 `Reference` |
| 生命周期说明 (Lifecycle Note) | 非工业定型的亚像素边缘参考实现；用于计量前必须完成应用级精度验证。 |
| 默认隐藏 (Default Hidden) | No |
| AI 默认推荐 (Default AI Recommendation) | No |
| AI 必须披露状态 (Requires Disclosure) | Yes |
| Execution | `Implemented` |
| AlgorithmQuality | `Unknown` |
| ProductionReadiness | `Reference` |
| FieldValidation | `NotValidated` |
| Quality Evidence Refs |  |
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Reference`, `experimental`, `non-industrial-reference`, `subpixel-edge`, `分类:FeatureExtraction`, `分类显示:特征提取`, `生命周期:Reference`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于Non-industrial reference / 非工业定型的亚像素边缘参考实现；用于计量前必须完成应用级验证。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多引擎亚像素边缘定位（Devernay连续高斯导数 / Steger海森特征 / 法向梯度插值）` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：支持 CV_8U/CV_16U/CV_32F（1/3/4 通道，32F 前置拦截 NaN/Infinity）输入与四类参考引擎隔离分派：Devernay 模式直接在原生保位深灰度转连续 CV_64F 场上计算可分离高斯一阶导数，执行轴向一维抛物线亚像素非极大值抑制与双阈值滞后链码连接；Steger 模式固定安全候选门限 (50, 150) 并在连续 CV_64F 高斯一/二阶导数场上提取海森特征方向零交叉亚像素边缘；GradientInterp 与 GaussianFit 模式在 8 位 Canny 候选轮廓点（高位深先经安全仿射映射至 8-bit 仅用于候选提取）上，沿连续 CV_64F 平滑场的 Sobel 梯度法向双线性重采样 M(-1)/M(0)/M(+1) 执行三点抛物线或对数高斯峰值偏移修正（钳位至 ±0.5 px），最终在统一 CV_8UC3 画布上经 Liang-Barsky 视口裁剪安全绘制叠加层。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 5 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `SubpixelEdgeDetectionCore + OperatorImageDepthHelper + Cv2.SepFilter2D -> DevernaySubpixelEdgeEngine.DetectFromGradients | StegerSubpixelEdgeDetector.DetectEdges | Cv2.Canny(8U) -> Cv2.Sobel(CV_64F) -> Cv2.Remap(抛物线/对数高斯三点拟合)`
- `Cv2.SepFilter2D`
- `Cv2.Canny`
- `Cv2.Sobel`
- `Cv2.Remap`
- `Cv2.CheckRange`
- `Cv2.Circle`
- `Cv2.Line`
- `Cv2.PutText`
- `Cv2.MinMaxLoc`
- `Cv2.GaussianBlur`
- `Cv2.CountNonZero`
- `Cv2.FindContours`
- `Cv2.Magnitude`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `LowThreshold` | 低阈值 | `double` | 50 | [0, 255] | Yes | 双阈值滞后边缘追踪的低梯度阈值（0~255，用于连接与强边缘相邻的连续弱边缘点，须小于高阈值；Steger 模式下隐藏并忽略）。 |
| `HighThreshold` | 高阈值 | `double` | 150 | [0, 255] | Yes | 双阈值滞后边缘追踪的高梯度阈值（0~255，梯度强度达到该值的像素作为可靠边缘链起始种子；Steger 模式下隐藏并忽略）。 |
| `Sigma` | 高斯Sigma | `double` | 1 | [0.1, 10] | Yes | 高斯一阶/二阶导数或前置高斯平滑的空间尺度标准差 σ（0.1~10.0 px，σ 越大抗噪越强但紧密平行双边缘易融合）。 |
| `Method` | 方法 | `enum` | GradientInterp | Steger/Steger海森特征脊线亚像素；GradientInterp/GradientInterp法向梯度抛物线插值；GaussianFit/GaussianFit法向对数高斯三点拟合；Devernay/Devernay连续高斯导数亚像素 | Yes | 亚像素定位算法：Devernay 采用连续高斯一阶导数与一维亚像素 NMS 链码追踪，Steger 采用海森二阶导特征，GradientInterp/GaussianFit 基于 Canny 候选点沿法向插值。 |
| `EdgeThreshold` | Steger边缘阈值 | `double` | 10 | [0, 1000] | Yes | 仅在 Steger 海森特征模式下生效的最小边缘响应强度过滤阈值（0~1000，其余三种模式下隐藏并忽略）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待提取亚像素边缘点的输入图像（支持 CV_8U / CV_16U / CV_32F 位深的 1 通道灰度、3 通道 BGR 或 4 通道 BGRA 图像）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 可视化结果图 | `Image` | 统一转换至 CV_8UC3 画布并经视口安全裁剪绘制绿色亚像素边缘圆点、5 px 蓝色单位法向矢量短线与边缘计数标题的可视化图像。 |
| `Edges` | 亚像素边缘点集 | `Any` | 亚像素边缘点字典列表（List<Dictionary<string, object>>，每项包含浮点坐标 X、Y，单位梯度法向量 NormalX、NormalY 及梯度强度 Strength）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `EdgeThreshold` | metadata; - | visible: -; hidden: ALL(Method != Steger) | enabled: -; disabled: ALL(Method != Steger) | ALL(Method != Steger) | - | - | `SUBPIXEL_EDGE_THRESHOLD_ONLY_FOR_STEGER` |
| `HighThreshold` | metadata; - | visible: -; hidden: ALL(Method == Steger) | enabled: -; disabled: ALL(Method == Steger) | ALL(Method == Steger) | - | - | `SUBPIXEL_HIGH_THRESHOLD_IGNORED_IN_STEGER` |
| `LowThreshold` | metadata; - | visible: -; hidden: ALL(Method == Steger) | enabled: -; disabled: ALL(Method == Steger) | ALL(Method == Steger) | - | - | `SUBPIXEL_LOW_THRESHOLD_IGNORED_IN_STEGER` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_32F, CV_64F | 1, 3, 4 | Exact support is declared for CV_8U, CV_16U, and finite CV_32F grayscale (C1), BGR (C3), and BGRA (C4) images. | C3/C4 convert at source bit depth via BGR2GRAY/BGRA2GRAY; subpixel Gaussian and Sobel derivatives evaluate in continuous CV_64F precision while Canny candidate masks on 16U/32F use explicit affine range mapping to CV_8UC1. | Output Image is always a CV_8UC3 visualization canvas generated via EnsureBgr8VisualizationCanvas; Edges outputs floating-point subpixel coordinates and unit normals. | Thresholds operate in the 0..255 continuous intensity domain (LowThreshold/HighThreshold for Devernay/GradientInterp/GaussianFit; EdgeThreshold in 0..1000 for Steger). | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1 | Admitted grayscale (C1), BGR (C3), or BGRA (C4) input across Devernay, Steger, GradientInterp, and GaussianFit reference subpixel engines. | `Allowed` | `VerifiedSupport` | Single-channel 8-bit grayscale runs natively in Canny candidate extraction and promotes to CV_64F for Gaussian/Sobel subpixel derivatives; visualization converts to CV_8UC3. | Output Image port is always a 3-channel 8-bit BGR visualization canvas (CV_8UC3) with [-16384, 16384] viewport-clipped overlays; Edges port emits floating-point subpixel point dictionaries. | Native 0..255 grayscale intensity domain for Canny/Devernay hysteresis thresholds (LowThreshold/HighThreshold) and Steger response threshold (EdgeThreshold). | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4 | Admitted grayscale (C1), BGR (C3), or BGRA (C4) input across Devernay, Steger, GradientInterp, and GaussianFit reference subpixel engines. | `Allowed` | `VerifiedConversion` | BGR/BGRA converts to CV_8UC1 via BGR2GRAY/BGRA2GRAY without depth rescaling, then promotes to CV_64F for Gaussian/Sobel subpixel derivatives; visualization renders on CV_8UC3. | Output Image port is always a 3-channel 8-bit BGR visualization canvas (CV_8UC3) with [-16384, 16384] viewport-clipped overlays; Edges port emits floating-point subpixel point dictionaries. | Native 0..255 grayscale intensity domain for Canny/Devernay hysteresis thresholds (LowThreshold/HighThreshold) and Steger response threshold (EdgeThreshold). | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_16UC1 | Admitted grayscale (C1), BGR (C3), or BGRA (C4) input across Devernay, Steger, GradientInterp, and GaussianFit reference subpixel engines. | `Allowed` | `VerifiedConversion` | CV_16UC1 promotes directly to continuous CV_64F floating-point intensity domain for Gaussian/Sobel subpixel derivatives while Canny candidate masks use explicit affine range mapping to CV_8UC1; visualization renders on CV_8UC3. | Output Image port is always a 3-channel 8-bit BGR visualization canvas (CV_8UC3) with [-16384, 16384] viewport-clipped overlays; Edges port emits floating-point subpixel point dictionaries. | Continuous 0..255 double-precision floating-point gradient domain preserving native 16U/32F sub-LSB continuity without 8-bit byte truncation in subpixel derivative refinement. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_16UC3, CV_16UC4 | Admitted grayscale (C1), BGR (C3), or BGRA (C4) input across Devernay, Steger, GradientInterp, and GaussianFit reference subpixel engines. | `Allowed` | `VerifiedConversion` | BGR/BGRA converts at native 16-bit depth to CV_16UC1, promotes directly to continuous CV_64F for Gaussian/Sobel subpixel derivatives, and maps candidate masks affinely to CV_8UC1; visualization renders on CV_8UC3. | Output Image port is always a 3-channel 8-bit BGR visualization canvas (CV_8UC3) with [-16384, 16384] viewport-clipped overlays; Edges port emits floating-point subpixel point dictionaries. | Continuous 0..255 double-precision floating-point gradient domain preserving native 16U/32F sub-LSB continuity without 8-bit byte truncation in subpixel derivative refinement. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1 | Admitted grayscale (C1), BGR (C3), or BGRA (C4) input across Devernay, Steger, GradientInterp, and GaussianFit reference subpixel engines. | `Allowed` | `VerifiedConversion` | Finite CV_32FC1 promotes directly to continuous CV_64F floating-point intensity domain for Gaussian/Sobel subpixel derivatives while Canny candidate masks use explicit affine range mapping to CV_8UC1; visualization renders on CV_8UC3. | Output Image port is always a 3-channel 8-bit BGR visualization canvas (CV_8UC3) with [-16384, 16384] viewport-clipped overlays; Edges port emits floating-point subpixel point dictionaries. | Continuous 0..255 double-precision floating-point gradient domain preserving native 16U/32F sub-LSB continuity without 8-bit byte truncation in subpixel derivative refinement. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC3, CV_32FC4 | Admitted grayscale (C1), BGR (C3), or BGRA (C4) input across Devernay, Steger, GradientInterp, and GaussianFit reference subpixel engines. | `Allowed` | `VerifiedConversion` | BGR/BGRA converts at native 32-bit float depth to finite CV_32FC1, promotes directly to continuous CV_64F for Gaussian/Sobel subpixel derivatives, and maps candidate masks affinely to CV_8UC1; visualization renders on CV_8UC3. | Output Image port is always a 3-channel 8-bit BGR visualization canvas (CV_8UC3) with [-16384, 16384] viewport-clipped overlays; Edges port emits floating-point subpixel point dictionaries. | Continuous 0..255 double-precision floating-point gradient domain preserving native 16U/32F sub-LSB continuity without 8-bit byte truncation in subpixel derivative refinement. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC3, CV_64FC4 | Signed integer and 64-bit floating-point bit depths are not admitted; SubpixelEdgeDetection supports CV_8U, CV_16U, and finite CV_32F. | `Rejected` | `VerifiedRejection` | None | No output; rejected before subpixel edge extraction. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_8SC2, CV_16UC2, CV_16SC2, CV_32SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout; SubpixelEdgeDetection requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA. | `Rejected` | `VerifiedRejection` | None | No output; rejected before subpixel edge extraction. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`A4C0F9101BA053048F5F47EE30F7F81E0485778EC2B4FC0E1CE5965F7679C3F4`
- `type:ClearVision.Product.Infrastructure.ImageProcessing.StegerSubpixelEdgeDetector`
- `type:ClearVision.Product.Infrastructure.Operators.DevernaySubpixelEdgeEngine`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`
- `type:ClearVision.Product.Infrastructure.Operators.SubpixelEdgeDetectionCore`
- `type:ClearVision.Product.Infrastructure.Operators.SubpixelEdgeDetectionImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H*K_sigma + E)（K_sigma 为与 Sigma 成正比的一维高斯核长，E 为候选边缘点数） |
| 典型耗时 (Typical Latency) | 1080p 图像 GradientInterp/GaussianFit/Devernay 模式通常 8~30 ms；Steger 海森二阶导特征分解开销较高，约 20~80 ms |
| 内存特征 (Memory Profile) | O(W*H + E) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 5 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：需要获取亚像素浮点坐标（X, Y）与局部梯度法向量（NormalX, NormalY）的边缘轮廓预提取、几何拟合前端研究与算法原型对比。
- 适合 (Suitable)：阶跃边缘场景下在 1/3/4 通道（含 BGRA）或 16U/32F 高位深图像上采用 Devernay 连续高斯导数模式获取无栅格阶梯伪影的平滑亚像素边缘链。
- 不适合 (Not Suitable)：未经现场光学标定、重复性验证与 GR&R 量具分析签核的严苛工业尺寸计量终检（当前生命周期为 Reference 非工业定型参考实现）。

## 已知限制 / Known Limitations
1. 所有模式均在 CV_8UC3 输出画布上对每个检出边缘点裁剪绘制圆点与 5 px 法向短线，全图高密度纹理产生数万边缘点时可视化渲染开销显著。
2. Steger 模式内部采用固定安全 Canny 候选门限 (50, 150) 筛选海森特征评估域，极微弱低对比度脊线场景需结合 EdgeThreshold 与前置对比度调整验证。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-19 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
