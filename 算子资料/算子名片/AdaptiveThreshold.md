# 自适应阈值 / AdaptiveThreshold

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `AdaptiveThresholdOperator` |
| 枚举值 (Enum) | `OperatorType.AdaptiveThreshold` |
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
该算子用于根据局部均值或高斯加权均值进行自适应阈值分割，适合光照不均场景。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `保精度局部邻域自适应阈值分割` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：将 CV_8U/CV_16U/CV_32F（1/3/4 通道）输入图像在源位深下转换为单通道灰度（严禁将 16U/32F 量化截断为 8 位字节），提升至 CV_64FC1 连续双精度浮点域，按 BORDER_REPLICATE 边界计算奇数邻域窗口的算术均值或高斯加权均值（OpenCV getGaussianKernel 标准 sigma），直接以当前位深原生灰度强度单位减去常数 C 动态判定每像素极性，最后按源位深比例输出二值图像。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 5 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `AdaptiveThresholdCore.TryParseParameters -> Cv2.CheckRange(32F) -> EnsureSingleChannelGray -> CV_64FC1(Cv2.BoxFilter / Cv2.GaussianBlur, BorderTypes.Replicate) -> Cv2.Compare -> RestoreBinaryMaskToSourceDepth`
- `Cv2.CheckRange`
- `Cv2.BoxFilter`
- `Cv2.GaussianBlur`
- `Cv2.Compare`
- `Cv2.Absdiff`
- `Cv2.Max`
- `Cv2.ScaleAdd`
- `Cv2.Subtract`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `OperatorImageDepthHelper.RestoreBinaryMaskToSourceDepth`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `MaxValue` | Max Value | `double` | 255 | [0, 255] | Yes | 满足阈值条件像素赋予的前景灰度值（8 位标称基准 0~255；16U 自动按 MaxValue/255*65535 缩放，32F 按 MaxValue/255 缩放至 [0,1]）。 |
| `AdaptiveMethod` | Adaptive Method | `enum` | Gaussian | Gaussian/高斯加权均值；Mean/局部算术均值 | Yes | 局部阈值计算方法：高斯加权均值抗噪更平滑，算术均值对阶跃边缘响应更快。 |
| `ThresholdType` | Threshold Type | `enum` | Binary | Binary/正向二值化；BinaryInv/反向二值化 | Yes | 二值化极性：正向将高于局部阈值（localMean - C）的像素置为前景值，反向将不高于局部阈值的像素置为前景值。 |
| `BlockSize` | 块大小 | `int` | 11 | [3, 255] | Yes | 计算局部阈值的邻域窗口边长（严格要求 3~255 px 奇数整型，偶数将拒绝执行）。 |
| `C` | C | `double` | 2 | [-65535, 65535] | Yes | 从局部均值或高斯加权均值中减去的常数偏移量（直接作用于当前图像位深的灰度强度单位：8U 为 0~255 灰阶，16U 为 0~65535 原生灰阶，32F 为原生浮点强度单位）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待分割的灰度图或彩色图像（支持 CV_8U/CV_16U/CV_32F 的 1/3/4 通道输入，多通道自动保位深转为单通道灰度并在双精度浮点域计算局部阈值）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 二值图像 | `Image` | 自适应局部阈值分割后的单通道二值图像（位深与准入灰度图严格一致：CV_8UC1 / CV_16UC1 / CV_32FC1）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3, 4 | Exact support is declared for CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) images. | C3/C4 convert to grayscale at source bit depth via BGR2GRAY/BGRA2GRAY; local Mean/Gaussian threshold evaluation runs in continuous double precision without 8-bit quantization or per-frame dynamic range stretching. | Single-channel binary output preserving source bit depth (CV_8UC1, CV_16UC1, or CV_32FC1) with foreground scaled from 8-bit nominal MaxValue. | Native grayscale intensity domain (CV_8U: 0..255, CV_16U: 0..65535, CV_32F: native float units) where C subtracts directly in native intensity units. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_16UC1 | CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) inputs preserve native grayscale precision in double-precision local Mean/Gaussian adaptive thresholding without 8-bit quantization. | `Allowed` | `VerifiedSupport` | Single-channel grayscale consumed at native depth and evaluated in double-precision local window filtering. | Single-channel binary mask preserving admitted input depth (CV_8UC1, CV_16UC1, or CV_32FC1) with scaled foreground value. | Native grayscale intensity domain (CV_8U: 0..255, CV_16U: 0..65535, CV_32F: native float units); C applies directly in native intensity units without per-frame dynamic range stretching. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1 | CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) inputs preserve native grayscale precision in double-precision local Mean/Gaussian adaptive thresholding without 8-bit quantization. | `Allowed` | `VerifiedSupport` | Single-channel grayscale consumed at native depth and evaluated in double-precision local window filtering. | Single-channel binary mask preserving admitted input depth (CV_8UC1, CV_16UC1, or CV_32FC1) with scaled foreground value. | Native grayscale intensity domain (CV_8U: 0..255, CV_16U: 0..65535, CV_32F: native float units); C applies directly in native intensity units without per-frame dynamic range stretching. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4, CV_16UC3, CV_16UC4 | CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) inputs preserve native grayscale precision in double-precision local Mean/Gaussian adaptive thresholding without 8-bit quantization. | `Allowed` | `VerifiedConversion` | C3/C4 convert via BGR2GRAY/BGRA2GRAY preserving source bit depth, then evaluate local threshold in double-precision floating point without byte truncation. | Single-channel binary mask preserving admitted input depth (CV_8UC1, CV_16UC1, or CV_32FC1) with scaled foreground value. | Native grayscale intensity domain (CV_8U: 0..255, CV_16U: 0..65535, CV_32F: native float units); C applies directly in native intensity units without per-frame dynamic range stretching. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC3, CV_32FC4 | CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) inputs preserve native grayscale precision in double-precision local Mean/Gaussian adaptive thresholding without 8-bit quantization. | `Allowed` | `VerifiedConversion` | C3/C4 convert via BGR2GRAY/BGRA2GRAY preserving source bit depth, then evaluate local threshold in double-precision floating point without byte truncation. | Single-channel binary mask preserving admitted input depth (CV_8UC1, CV_16UC1, or CV_32FC1) with scaled foreground value. | Native grayscale intensity domain (CV_8U: 0..255, CV_16U: 0..65535, CV_32F: native float units); C applies directly in native intensity units without per-frame dynamic range stretching. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Signed integer and 64-bit floating-point bit depths do not have a verified foreground scaling contract for AdaptiveThreshold. | `Rejected` | `VerifiedRejection` | None | No output; rejected before local filtering. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout; AdaptiveThreshold requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA. | `Rejected` | `VerifiedRejection` | None | No output; rejected before local filtering. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`35E04EDC622E0A5D0DDAFD292ACFC8B22CB7C95BB5EFA8E4692BFF3F7664D4F1`
- `type:ClearVision.Product.Infrastructure.Operators.AdaptiveThresholdCore`
- `type:ClearVision.Product.Infrastructure.Operators.AdaptiveThresholdImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `InputBitDepth` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `OutputMatType` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H)（盒式均值分离滑动）至 O(W*H*B)（一维可分离高斯卷积，B 为奇数窗口尺寸） |
| 典型耗时 (Typical Latency) | 1080p 灰度图像通常 < 4 ms |
| 内存特征 (Memory Profile) | O(W*H) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 8 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：存在渐晕、阴影或梯度光照不均的文档、字符及表面微弱对比度缺陷二值化分割。
- 适合 (Suitable)：16 位工业相机高动态范围场景下同时存在全局大幅亮暗跨度与局部微弱灰阶差目标的保精度提取。
- 不适合 (Not Suitable)：大面积纯色无纹理背景区域（当窗口内无目标且 C 过小或为负值时易将微弱底噪放大为伪前景）。
- 不适合 (Not Suitable)：目标实心尺寸远大于邻域窗口上限（255 px）导致目标内部中心被局部均值吞没的大块区域。

## 已知限制 / Known Limitations
1. BlockSize 严格要求为 3~255 范围内的奇数整型，传入偶数或非整数将直接失败关闭而非静默篡改。
2. 常数偏移量 C 直接作用于当前图像位深的灰度强度单位（8U 为 0~255 灰阶，16U 为 0~65535 原生灰阶，32F 为原生浮点强度单位），跨位深迁移流程时需按对应物理量程设定 C。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-19 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
