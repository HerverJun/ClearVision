# 形态学操作 / MorphologicalOperation

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `MorphologicalOperationOperator` |
| 枚举值 (Enum) | `OperatorType.MorphologicalOperation` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `SegmentationAndRegion` |
| 分类 (Category) | 分割与区域 |
| 分类顺序 (CategoryOrder) | 3 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:SegmentationAndRegion`, `分类显示:分割与区域`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于支持腐蚀、膨胀、开运算、闭运算、梯度、顶帽、黑帽等形态学操作。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多模式灰阶与二值图像形态学变换` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：支持独立配置宽高与形状（矩形、十字形、椭圆形）的二维结构元素及自定义锚点，调用 OpenCV MorphologyEx 统一执行腐蚀、膨胀、开运算、闭运算、形态学梯度、顶帽或黑帽变换。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 7 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `MorphologyExecutionHelper.Execute -> Cv2.GetStructuringElement -> Cv2.MorphologyEx`
- `OperatorBase.Get*Param(...)`
- `Cv2.GetStructuringElement`
- `Cv2.MorphologyEx`
- `MorphologyExecutionHelper.Execute`
- `MorphologyExecutionHelper.IsValidOperation`
- `MorphologyExecutionHelper.IsValidShape`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Operation` | 操作 | `enum` | Close | Erode/腐蚀；Dilate/膨胀；Open/开运算；Close/闭运算；Gradient/形态学梯度；TopHat/顶帽；BlackHat/黑帽 | Yes | 形态学运算类型：开运算消除细小亮噪点，闭运算弥合暗孔洞与断裂，顶帽/黑帽提取局部亮/暗细节。 |
| `KernelShape` | 核形状 | `enum` | Rect | Rect/矩形；Cross/十字形；Ellipse/椭圆形 | Yes | 结构元素几何形状：矩形具有强方向性，椭圆形接近各向同性适合平滑圆弧轮廓，十字形仅连接四邻域。 |
| `KernelWidth` | 核宽度 | `int` | 3 | [1, 51] | Yes | 结构元素的水平宽度（1~51 px），针对横向纹理或裂纹连接可单独增大宽度。 |
| `KernelHeight` | 核高度 | `int` | 3 | [1, 51] | Yes | 结构元素的垂直高度（1~51 px），可与宽度独立配置以构建各向异性长条形结构元素。 |
| `Iterations` | 迭代次数 | `int` | 1 | [1, 10] | Yes | 基础形态学操作的连续重复迭代次数（1~10 次），多次小核迭代可近似更大感受野。 |
| `AnchorX` | 锚点X | `int` | -1 | - | Yes | 结构元素锚点水平坐标（px，默认 -1 表示自动取结构元素几何中心；与 AnchorY 同时非 -1 时生效）。 |
| `AnchorY` | 锚点Y | `int` | -1 | - | Yes | 结构元素锚点垂直坐标（px，默认 -1 表示自动取结构元素几何中心；越界锚点将由 OpenCV 抛出运行异常）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待处理的二值图、灰度图或多通道彩色图像（逐通道独立执行形态学滤波）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 输出图像 | `Image` | 经指定结构元素与形态学运算处理后的结果图像，通道数与位深同输入。 |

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
- 组合指纹 (Generation Fingerprint)：`ADB5FFDCCAFA2DE95AE0BB55FC2668DBC50F06C8E038CEA4D49AF2F3B3C5285A`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `KernelSize` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H*Kw*Kh*Iterations)（矩形核享受 OpenCV 行列可分离极值滤波优化） |
| 典型耗时 (Typical Latency) | 1080p 单通道图像（3×3~9×9 核，1 次迭代）通常 < 2 ms |
| 内存特征 (Memory Profile) | O(W*H) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 2 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：二值掩膜去毛刺、消除孤立椒盐噪点（开运算）、桥接断裂边缘与填充内部小孔洞（闭运算）。
- 适合 (Suitable)：光照缓慢起伏背景下的细小亮斑提取（顶帽）或暗色缺陷增强（黑帽）以及边缘轮廓粗提取（梯度）。
- 不适合 (Not Suitable)：仅需对稀疏前景区域做集合形态变换的大图场景（直接处理全图矩阵不如游程编码 Region 形态学算子高效）。
- 不适合 (Not Suitable)：需要保持细线单像素拓扑连通性而不发生蚀断的精细结构（应配合骨架化或保边滤波）。

## 已知限制 / Known Limitations
1. AnchorX 与 AnchorY 必须同时不为 -1 才会启用自定义锚点，且未在 ValidateParameters 中拦截超出核宽高范围的非法正整数锚点。
2. 大尺寸椭圆形结构元素在多次迭代下计算开销明显高于可分离的矩形核。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
