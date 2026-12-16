# 边缘检测 / CannyEdge

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `CannyEdgeOperator` |
| 枚举值 (Enum) | `OperatorType.EdgeDetection` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `FeatureExtraction` |
| 分类 (Category) | 特征提取 |
| 分类顺序 (CategoryOrder) | 4 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:FeatureExtraction`, `分类显示:特征提取`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于使用 Canny 进行边缘检测，并可选自动阈值。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `Canny 多策略自适应梯度边缘与 ONNX 深度边缘检测` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含模型或推理资源解析逻辑，核心结果取决于模型文件、标签配置、阈值和运行时推理环境。

## 实现策略 / Implementation Strategy
- 核心实现策略：支持双引擎切换：Canny 分支将输入量化至 8 位灰度，可选高斯平滑及四种自动阈值策略（灰度中值、70/90 梯度分位数、50/82 高召回分位数、梯度 Otsu）后执行非极大值抑制与滞后阈值追踪；OnnxEdge 分支基于引用计数缓存复用 ONNX 会话，推理边缘概率图（超出 [0,1] 自动施加 Sigmoid）并重采样二值化。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 14 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `EnsureSingleChannelGray -> Cv2.GaussianBlur(可选) -> 自动阈值估算 / Cv2.Canny | OnnxRuntime InferenceSession -> Sigmoid/Threshold`
- `OperatorBase.Get*Param(...)`
- `Cv2.GaussianBlur`
- `Cv2.Canny`
- `Cv2.CountNonZero`
- `Cv2.Sobel`
- `Cv2.Magnitude`
- `Cv2.Normalize`
- `Cv2.Threshold`
- `Cv2.Resize`
- `Cv2.CvtColor`
- `Cv2.CalcHist`
- `File.Exists`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Method` | 方法 | `enum` | Canny | Canny/Canny经典梯度边缘；OnnxEdge/ONNX深度边缘模型 | Yes | 边缘提取算法引擎：Canny 采用经典高斯平滑与双阈值滞后连接，OnnxEdge 调用外部 ONNX 深度网络推理概率图后二值化。 |
| `Threshold1` | 低阈值 | `double` | 50 | [0, 255] | Yes | Canny 双阈值滞后连接的低阈值（0~255，梯度高于该值且与强边缘连通的弱边缘像素予以保留；开启自动阈值时被覆盖）。 |
| `Threshold2` | 高阈值 | `double` | 150 | [0, 255] | Yes | Canny 双阈值滞后连接的高阈值（0~255，梯度高于该值的像素直接判定为强边缘种子；开启自动阈值时被覆盖）。 |
| `AutoThreshold` | 自动阈值 | `bool` | false | - | Yes | 在 Canny 模式下是否根据图像灰度或梯度分布自动估算高低双阈值（开启后忽略手动设置的 Threshold1 与 Threshold2）。 |
| `AutoThresholdSigma` | 自动阈值Sigma | `double` | 0.33 | [0.01, 1] | Yes | MedianIntensity 自动阈值策略下的中值浮动比例系数 σ（0.01~1.0，分别按 (1±σ)·Median 计算高低阈值）。 |
| `AutoThresholdStrategy` | Auto Threshold Strategy | `enum` | MedianIntensity | MedianIntensity/灰度中值浮动；GradientPercentile/梯度幅值分位数(70%/90%)；RecallGuardPercentile/高召回梯度分位数(50%/82%)；OtsuGradient/梯度幅值Otsu分割 | Yes | Canny 自动双阈值估算策略：支持基于灰度中值比例或基于 Sobel 梯度幅值直方图分位数/Otsu 的自适应策略。 |
| `EnableGaussianBlur` | 启用高斯模糊 | `bool` | true | - | Yes | 在 Canny 梯度计算前是否执行 σ=1.0 的高斯平滑滤波以抑制高频噪声伪边缘。 |
| `GaussianKernelSize` | 高斯核大小 | `int` | 5 | [3, 15] | Yes | 前置高斯平滑核的边长尺寸（3~15 px，传入偶数时在运行时自动加 1 转为奇数）。 |
| `ApertureSize` | Sobel孔径大小 | `enum` | 3 | 3/3x3标准Sobel核；5/5x5宽感受野Sobel核；7/7x7大尺度抗噪Sobel核 | Yes | Canny 内部计算梯度导数的 Sobel 算子孔径尺寸（核越大抗噪越强但梯度幅值量纲随之放大）。 |
| `L2Gradient` | L2 梯度 | `bool` | false | - | Yes | 使用 L2 范数计算梯度幅值，更精确但稍慢 |
| `EdgeModelPath` | Edge Model Path | `file` | "" | - | No | OnnxEdge 模式下的本地 ONNX 边缘检测模型文件路径（与 EdgeModelId 二选一配置）。 |
| `EdgeModelId` | Edge Model Id | `string` | "" | - | No | OnnxEdge 模式下在模型目录清单中注册的边缘模型唯一标识符（与 EdgeModelPath 互斥）。 |
| `ModelCatalogPath` | 模型目录路径 | `file` | "" | - | No | OnnxEdge 模式下配合 EdgeModelId 解析模型文件路径的可选自定义模型目录清单文件路径。 |
| `EdgeBinarizationThreshold` | Edge Binarization Threshold | `double` | 0.5 | [0, 1] | No | OnnxEdge 模式下将归一化边缘概率图（0~1）截断为二值边缘图的概率阈值。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待提取边缘的灰度图或彩色图像（Canny 分支内部转为 8 位单通道灰度，OnnxEdge 分支缩放转为归一化 RGB 张量）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 边缘图像 | `Image` | 提取出的 8 位单通道二值边缘掩膜图像（CV_8UC1，边缘像素为 255，背景为 0）。 |
| `Edges` | 边缘PNG字节 | `Image` | 二值边缘图像的 PNG 编码字节数组（byte[]，通过 dst.ToBytes(.png) 导出，供跨节点序列化或兼容下游消费）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `EdgeBinarizationThreshold` | optional; - | visible: -; hidden: ALL(Method != OnnxEdge) | enabled: -; disabled: ALL(Method != OnnxEdge) | ALL(Method != OnnxEdge) | - | - | `EDGE_BINARIZATION_ONLY_FOR_ONNX` |
| `EdgeModelId` | optional; ALL(Method == OnnxEdge) | visible: -; hidden: ALL(Method != OnnxEdge) | enabled: -; disabled: ALL(Method != OnnxEdge) | ALL(Method != OnnxEdge) | model_resource | - | `EDGE_ONNX_MODEL_SOURCE_REQUIRED` |
| `EdgeModelPath` | optional; ALL(Method == OnnxEdge) | visible: -; hidden: ALL(Method != OnnxEdge) | enabled: -; disabled: ALL(Method != OnnxEdge) | ALL(Method != OnnxEdge) | model_resource | - | `EDGE_ONNX_MODEL_SOURCE_REQUIRED` |
| `ModelCatalogPath` | optional; - | visible: -; hidden: - | enabled: -; disabled: ANY(Method != OnnxEdge \|\| EdgeModelId is empty \|\| EdgeModelPath is not empty) | - | model_catalog | - | `EDGE_MODEL_CATALOG_REQUIRES_MODEL_ID` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:3, Rejected:1, Unknown:0 | Verified production support is present. | CV_8U | CV_8U | 1, 3, 4 | Verified 8-bit edge-detection inputs. | Convert to grayscale or model RGB without depth scaling. | 8-bit edge and visualization outputs. | Thresholds use the 0..255 intensity domain. | NotApplicableFor8U | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1 | Canny and ONNX preprocessing accept verified 8-bit C1/C3/C4 images. | `Allowed` | `VerifiedSupport` | C3/C4 -> Gray for Canny; model preprocessing normalizes to three channels. | Edge mask is CV_8UC1 and visualization follows the operator output contract. | Legacy 0..255 threshold domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4 | Canny and ONNX preprocessing accept verified 8-bit C1/C3/C4 images. | `Allowed` | `VerifiedConversion` | C3/C4 -> Gray for Canny; model preprocessing normalizes to three channels. | Edge mask is CV_8UC1 and visualization follows the operator output contract. | Legacy 0..255 threshold domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2 | Unsupported image channel count. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`E0204383B125BFD2046A0B4265BBFDF0CC80D65B80116445E771C90981F274F6`
- `type:ClearVision.Product.Infrastructure.Operators.EdgeDetectionImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `EdgePixelRatio` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `InputBitDepth` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `ModelSource` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `ResolvedModelCatalogPath` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `Threshold1Used` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Threshold2Used` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | Canny 分支为 O(W*H*G^2)；OnnxEdge 分支取决于模型输入分辨率与网络计算量 FLOPs |
| 典型耗时 (Typical Latency) | 1080p 图像标准 Canny 模式约 1.5~5 ms（开启梯度分位数自动阈值约 4~10 ms）；OnnxEdge 视模型规模而定 |
| 内存特征 (Memory Profile) | O(W*H)（ONNX 会话池最多缓存 4 个活跃模型实例） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 5 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：工件机械轮廓、台阶边缘、裂纹纹理及印刷边界的单像素级连续二值边缘提取。
- 适合 (Suitable)：光照对比度波动场景下结合梯度分位数或梯度 Otsu 的免调参 Canny 边缘提取，以及复杂纹理背景下基于 ONNX 模型的语义边缘提取。
- 不适合 (Not Suitable)：需要直接输出亚像素浮点边缘坐标与法向角度的高精度几何量测（应改用 SubpixelEdgeDetection 算子）。

## 已知限制 / Known Limitations
1. 高深位输入（如 16U/32F）在进入 Canny 前会先线性映射为 8 位字节图像。
2. OnnxEdge 模型输出经二值化截断后通常为多像素宽度的边缘带，未内置非极大值细化步骤。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
6. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。
7. 模型推理类路径依赖模型文件、标签、运行时库和硬件后端，算法准确率不由算子元数据单独保证。
8. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-16 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
