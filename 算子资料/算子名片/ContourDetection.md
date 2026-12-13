# 轮廓检测 / FindContours

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `FindContoursOperator` |
| 枚举值 (Enum) | `OperatorType.ContourDetection` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `FeatureExtraction` |
| 分类 (Category) | 特征提取 |
| 分类顺序 (CategoryOrder) | 4 |
| 版本 (Version) | `1.0.0` |
| 生命周期 (Lifecycle) | 稳定 `Stable` |
| 生命周期说明 (Lifecycle Note) | - |
| 默认隐藏 (Default Hidden) | No |
| AI 默认推荐 (Default AI Recommendation) | No |
| AI 必须披露状态 (Requires Disclosure) | Yes |
| Execution | `Implemented` |
| AlgorithmQuality | `Unknown` |
| ProductionReadiness | `Unknown` |
| FieldValidation | `NotValidated` |
| Quality Evidence Refs |  |
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:FeatureExtraction`, `分类显示:特征提取`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于查找图像轮廓，提取边缘点集和层次关系，供后续测量和拟合使用。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多阈值预处理与层级重映射轮廓提取` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：将输入图像转为单通道灰度，按选定阈值模式生成二值掩膜后调用 Suzuki85 边界追踪（Cv2.FindContours）提取多边形点链与拓扑树，按围合面积区间过滤后同步将父子/兄弟层级索引重映射至新紧凑下标，输出点集、摘要与绘制预览图。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 11 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `EnsureSingleChannelGray -> ApplyThreshold(Threshold/Otsu/AdaptiveThreshold) -> Cv2.FindContours -> Cv2.ContourArea -> RemapHierarchy`
- `OperatorBase.Get*Param(...)`
- `Cv2.FindContours`
- `Cv2.ContourArea`
- `Cv2.CountNonZero`
- `Cv2.DrawContours`
- `Cv2.Moments`
- `Cv2.Circle`
- `Cv2.PutText`
- `Cv2.ArcLength`
- `Cv2.BoundingRect`
- `Cv2.Threshold`
- `Cv2.AdaptiveThreshold`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Mode` | 检索模式 | `enum` | External | External/外部；List/列表；Tree/树 | Yes | 轮廓拓扑层级检索模式：外部仅提取最外层包络轮廓，列表提取全部轮廓不建树，树模式完整重建内外孔洞嵌套父子层级。 |
| `Method` | 近似方法 | `enum` | Simple | Simple/简单；None/无 | Yes | 轮廓点链压缩近似方法：简单模式仅保留水平/垂直/对角线段的端点以节省内存，无压缩保留边界上的全部连续像素点。 |
| `MinArea` | 最小面积 | `int` | 100 | - | Yes | 保留轮廓的最小有向围合面积下限（像素²，>= 0，小于该面积的细碎噪点轮廓将被剔除）。 |
| `MaxArea` | 最大面积 | `int` | 100000 | - | Yes | 保留轮廓的最大围合面积上限（像素²，必须大于最小面积，用于过滤整幅图像外框或大块背景轮廓）。 |
| `Threshold` | 二值化阈值 | `double` | 127 | - | Yes | Manual 手动全局阈值模式下的二值化灰度分割阈值（0~255）。 |
| `MaxValue` | 二值化最大值 | `double` | 255 | - | Yes | 二值化中间掩膜的前景非零灰度上限值（0~255，轮廓提取将所有非零像素视为前景）。 |
| `ThresholdType` | 阈值类型 | `enum` | Binary | Binary/正向二值化（提取亮目标）；BinaryInv/反向二值化（提取暗目标） | Yes | 前景二值化极性：正向提取亮于阈值的目标轮廓，反向提取暗于阈值的目标轮廓。 |
| `DrawContours` | 绘制轮廓 | `bool` | true | - | Yes | 是否在结果图像上绘制筛选后的轮廓线、几何矩质心点与索引编号（关闭可节省多轮廓渲染开销）。 |
| `ThresholdMode` | 阈值模式 | `enum` | Manual | Manual/手动固定阈值；Otsu/Otsu自动全局阈值；AdaptiveMean/局部均值自适应阈值；AdaptiveGaussian/局部高斯自适应阈值；InputBinary/已二值化图像（非零即前景） | Yes | 轮廓查找前的图像二值化策略：支持固定阈值、Otsu 自动双峰分割、局部自适应分割或直接消费上游二值掩膜。 |
| `AdaptiveBlockSize` | Adaptive Block Size | `int` | 31 | [3, 301] | Yes | AdaptiveMean 或 AdaptiveGaussian 模式下计算局部阈值的邻域窗口尺寸（3~301 px，偶数会自动加 1 转为奇数）。 |
| `AdaptiveC` | Adaptive C | `double` | 2 | [-255, 255] | Yes | 自适应阈值模式下从局部邻域均值或高斯加权均值中减去的灰度偏移常数（-255~255）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 图像 | `Image` | Yes | 待提取轮廓的灰度图、二值图或彩色图（多通道自动转为单通道灰度后按指定阈值模式二值化）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 开启绘制时叠加了绿色筛选后轮廓线、红色质心圆点与蓝色序号标注的 8 位 BGR 可视化图像。 |
| `Contours` | 轮廓数据 | `Contour` | 通过面积区间筛选后的轮廓点集列表（List<List<Position>>，每条轮廓包含有序整型像素坐标序列）。 |
| `ContourCount` | 轮廓数量 | `Integer` | 满足最小与最大面积约束的筛选后轮廓总条数。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:3, Rejected:0, Unknown:25 | Legacy 8U compatibility allowance — unverified | CV_8U | CV_8U | 1, 3, 4 | Legacy 8U compatibility allowance — unverified. Higher-depth and undeclared combinations remain Unknown and fail closed. | None | Operator-specific legacy output policy; no Stage 2 depth widening. | 8-bit native numeric domain; no implicit MinMax conversion. | NotApplicableFor8U | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4 | Legacy 8U execution path retained for compatibility; no per-operator E2 evidence. | `Allowed` | `LegacyCompatibilityAllowance` | None | Operator-specific legacy output policy; no Stage 2 depth widening. | 8-bit legacy numeric domain. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E0_SOURCE_AUDIT` |
| `Image` | Default | CV_8UC2, CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16UC1, CV_16UC2, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_32FC1, CV_32FC2, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | No operator-specific executable evidence is registered. | `Unknown` | `Unknown` | None | Operator-specific legacy output policy; no Stage 2 depth widening. | Undefined until verified. | `Any` | `IMAGE_CONTRACT_UNKNOWN` | `Unknown` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`0CB96E4AA98E17531F1A694697CAD15555039CD25606065A69B7B903BD6A6972`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H + C*L)（C 为检出轮廓总数，L 为轮廓平均点数） |
| 典型耗时 (Typical Latency) | 1080p 图像常规模式约 2~8 ms |
| 内存特征 (Memory Profile) | O(W*H + P_total)（P_total 为保留轮廓点总规模） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 2 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：提取工件外边界、孔洞内轮廓及嵌套拓扑关系，供下游直线/圆/椭圆几何拟合、形状匹配或轮廓周长面积测量使用。
- 不适合 (Not Suitable)：边缘断裂未闭合导致内外轮廓贯通的弱梯度目标（需先做形态学闭运算或改用边缘卡尺拟合）。
- 不适合 (Not Suitable)：直接需要亚像素连续梯度边缘点而非二值化栅格阶梯边界的高精度计量场景（应改用 SubpixelEdgeDetection）。

## 已知限制 / Known Limitations
1. 高深位图像在自适应或 Otsu 阈值分支下受 OpenCV 8 位单通道输入约束限制，建议先归一化为 8 位图像。
2. 面积过滤可能剔除某个父轮廓或中间层轮廓，此时被剔除节点的父子/兄弟重映射索引会置为 -1。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
