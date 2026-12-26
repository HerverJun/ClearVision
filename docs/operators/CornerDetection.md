# 角点检测 / CornerDetection

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `CornerDetectionOperator` |
| 枚举值 (Enum) | `OperatorType.CornerDetection` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `FeatureExtraction` |
| 分类 (Category) | 特征提取 |
| 分类顺序 (CategoryOrder) | 4 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:FeatureExtraction`, `分类显示:特征提取`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于使用 Harris 或 Shi-Tomasi 检测角点，支持条件参数隔离、高位深保精度检测与安全亚像素精化。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `Shi-Tomasi / Harris 角点检测与自适应安全窗口亚像素梯度正交精化` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：支持 CV_8U/CV_16U/CV_32F（1/3/4 通道）输入图像（CV_32F 前置拦截 NaN/Infinity）：CV_8U 在原生 CV_8UC1 域执行，CV_16U 与有限 CV_32F 保留全动态范围在 CV_32FC1 浮点域执行（平坦常值图像直接短路返回 0 角点）；按 Shi-Tomasi 最小特征值或可调 HarrisK 的 Harris 响应结合开区间 QualityLevel ∈ (0,1) 与 MinDistance 非极大值抑制提取强角点，开启亚像素时依据图像尺寸自动规划或钳位安全搜索半窗执行梯度正交精化，并对非有限、越界或超窗漂移精化点执行像素级回退，最终在标准 CV_8UC3 画布上安全绘制十字准星。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 8 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `CornerDetectionCore + OperatorImageDepthHelper + Cv2.CheckRange(32F) -> Cv2.GoodFeaturesToTrack(CV_8UC1/CV_32FC1) -> Cv2.CornerSubPix(自适应安全半窗) -> 漂移/越界回退与去重`
- `Cv2.CheckRange`
- `Cv2.GoodFeaturesToTrack`
- `Cv2.CornerSubPix`
- `Cv2.MinMaxLoc`
- `Cv2.Subtract`
- `Cv2.DrawMarker`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Method` | 方法 | `enum` | ShiTomasi | Harris/Harris自相关响应角点；ShiTomasi/Shi-Tomasi最小特征值角点 | Yes | 角点响应度量算法：Shi-Tomasi 直接取梯度结构张量较小特征值，Harris 计算 det(M) - k*trace(M)^2 自相关响应。 |
| `MaxCorners` | 最大角点数 | `int` | 100 | [1, 5000] | Yes | 按角点响应强度降序保留的最大角点数量上限（1~5000 个）。 |
| `QualityLevel` | 质量等级 | `double` | 0.01 | [1E-06, 0.999999] | Yes | 角点最低响应质量比例系数（严格开区间 (0, 1)），不高于全图最强角点响应乘以该系数的弱候选点将被剔除。 |
| `MinDistance` | 最小距离 | `double` | 10 | [0, 10000] | Yes | 保留角点之间的最小欧氏像素间距（0~10000 px），用于在强角点邻域执行空间非极大值抑制以防扎堆。 |
| `BlockSize` | 块大小 | `int` | 3 | [2, 31] | Yes | 计算每个像素邻域梯度导数协方差矩阵（结构张量）的平均窗口边长（2~31 px）。 |
| `HarrisK` | Harris自由参数K | `double` | 0.04 | [0.0001, 0.2499] | Yes | 仅 Harris 模式生效：Harris 响应 det(M) - k*trace(M)^2 的迹惩罚系数（严格开区间 (0, 0.25)，经典经验值为 0.04）。 |
| `EnableSubPixel` | 启用亚像素精化 | `bool` | true | - | Yes | 是否对检出角点执行梯度点积正交亚像素迭代精化（CornerSubPix）。 |
| `SubPixWinSize` | 亚像素半窗半径 | `int` | 5 | [1, 32] | Yes | 仅启用亚像素精化时生效：亚像素搜索窗口半宽半径 r（实际邻域为 (2r+1)×(2r+1)，1~32 px；小尺寸图像会自动钳位至安全半径）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待提取关键角点的输入图像，支持 CV_8U / CV_16U / CV_32F 位深的 1/3/4 通道灰度、BGR 或 BGRA 图像。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 角点标注图 | `Image` | 在标准 CV_8UC3 可视化底图上以红色十字准星标记全部检出角点位置的结果图像。 |
| `Corners` | 角点列表 | `PointList` | 按角点响应强度降序排列的角点坐标列表（List<Position>，含双精度 X、Y 像素坐标）。 |
| `Count` | 角点数量 | `Integer` | 实际检出并通过非极大值最小间距抑制的关键角点总数。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `HarrisK` | metadata; - | visible: -; hidden: ALL(Method != Harris) | enabled: -; disabled: ALL(Method != Harris) | ALL(Method != Harris) | - | - | `CORNER_DETECTION_HARRIS_K_ONLY_IN_HARRIS_MODE` |
| `SubPixWinSize` | metadata; - | visible: -; hidden: ALL(EnableSubPixel == false) | enabled: -; disabled: ALL(EnableSubPixel == false) | ALL(EnableSubPixel == false) | - | - | `CORNER_DETECTION_SUBPIX_WINSIZE_ONLY_WHEN_SUBPIXEL_ENABLED` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:9, Rejected:19, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_32F | 1, 3, 4 | Verified support for CV_8U, CV_16U, and finite CV_32F grayscale, BGR, and BGRA inputs. | Explicit BGR/BGRA to single-channel grayscale conversion; CV_8UC1 runs natively, while CV_16U and finite CV_32F execute in CV_32FC1 without 8-bit quantization. | Output Image is always CV_8UC3 visualization canvas. | Native 8-bit grayscale domain for CV_8U and full-precision 32-bit float grayscale domain for CV_16U/CV_32F. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1 | Single-channel or BGR/BGRA image admitted for Shi-Tomasi / Harris corner detection and optional subpixel refinement. | `Allowed` | `VerifiedSupport` | None; native CV_8UC1 single-channel execution for GoodFeaturesToTrack and CornerSubPix. | Output Image is always CV_8UC3 visualization canvas; Corners and Count are pixel-domain feature outputs. | Native 8-bit 0..255 grayscale structure-tensor and subpixel gradient working domain. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC1 | Single-channel or BGR/BGRA image admitted for Shi-Tomasi / Harris corner detection and optional subpixel refinement. | `Allowed` | `VerifiedSupport` | Native finite CV_32FC1 execution (extreme micro/macro spans affine-scaled within CV_32FC1 to prevent float32 overflow/underflow). | Output Image is always CV_8UC3 visualization canvas; Corners and Count are pixel-domain feature outputs. | 32-bit floating-point grayscale structure-tensor and subpixel gradient working domain preserving full 16U/32F precision. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC3, CV_8UC4 | Single-channel or BGR/BGRA image admitted for Shi-Tomasi / Harris corner detection and optional subpixel refinement. | `Allowed` | `VerifiedConversion` | BGR/BGRA -> CV_8UC1 grayscale without depth rescaling. | Output Image is always CV_8UC3 visualization canvas; Corners and Count are pixel-domain feature outputs. | Native 8-bit 0..255 grayscale structure-tensor and subpixel gradient working domain. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_16UC1 | Single-channel or BGR/BGRA image admitted for Shi-Tomasi / Harris corner detection and optional subpixel refinement. | `Allowed` | `VerifiedConversion` | CV_16UC1 -> CV_32FC1 lossless floating-point promotion without 8-bit quantization. | Output Image is always CV_8UC3 visualization canvas; Corners and Count are pixel-domain feature outputs. | 32-bit floating-point grayscale structure-tensor and subpixel gradient working domain preserving full 16U/32F precision. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_16UC3, CV_16UC4 | Single-channel or BGR/BGRA image admitted for Shi-Tomasi / Harris corner detection and optional subpixel refinement. | `Allowed` | `VerifiedConversion` | BGR/BGRA -> CV_16UC1 grayscale -> CV_32FC1 lossless floating-point promotion without 8-bit quantization. | Output Image is always CV_8UC3 visualization canvas; Corners and Count are pixel-domain feature outputs. | 32-bit floating-point grayscale structure-tensor and subpixel gradient working domain preserving full 16U/32F precision. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_32FC3, CV_32FC4 | Single-channel or BGR/BGRA image admitted for Shi-Tomasi / Harris corner detection and optional subpixel refinement. | `Allowed` | `VerifiedConversion` | BGR/BGRA -> finite CV_32FC1 grayscale (extreme micro/macro spans affine-scaled within CV_32FC1 to prevent float32 overflow/underflow). | Output Image is always CV_8UC3 visualization canvas; Corners and Count are pixel-domain feature outputs. | 32-bit floating-point grayscale structure-tensor and subpixel gradient working domain preserving full 16U/32F precision. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_32FC2 | Unsupported 2-channel image layout. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | Unsupported bit depth for GoodFeaturesToTrack and CornerSubPix. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_OPERATOR_AND_PACKAGE_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`9E771A778D9D41ACCF388340303E1CA745C03734BBCA9C8002E99115C06D3039`
- `type:ClearVision.Product.Infrastructure.Operators.CornerDetectionCore`
- `type:ClearVision.Product.Infrastructure.Operators.CornerDetectionImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H*B^2 + N*R^2*I_sub)（B 为结构张量窗口尺寸，N 为检出角点数，R 为亚像素半窗半径，I_sub <= 30 为亚像素迭代次数） |
| 典型耗时 (Typical Latency) | 1080p 图像（检出 100~500 个角点）通常 3~9 ms |
| 内存特征 (Memory Profile) | O(W*H)（单通道灰度/浮点工作缓冲与 CV_8UC3 可视化底图） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：棋盘格相机标定板内角点、矩形工件顶点、十字靶标交叉点及图像配准跟踪特征点的亚像素提取。
- 适合 (Suitable)：16 位工业相机与 32 位浮点预处理图像在不损失高动态量化精度前提下的关键角点定位。
- 不适合 (Not Suitable)：圆弧平滑过渡无双向梯度突变的边缘目标，或存在大幅尺度缩放变化的跨视角匹配（本身不具备尺度不变特征描述子）。

## 已知限制 / Known Limitations
1. 当图像宽或高小于 7 px 时，因不满足 OpenCV CornerSubPix 最小邻域边界 (2*win+5) 将自动跳过亚像素精化并保留整像素角点；小尺寸图像会自动将亚像素半窗钳位至最大安全半径。
2. 密集角点间距小于 2*SubPixWinSize+1 时邻近边缘可能拉偏亚像素收敛，建议缩小 SubPixWinSize 或关闭 EnableSubPixel；漂移超出搜索半窗或跳出图像边界的精化点会自动回退至原整像素角点。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
