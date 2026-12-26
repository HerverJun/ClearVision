# 相位解缠绕 / PhaseClosure

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `PhaseClosureOperator` |
| 枚举值 (Enum) | `OperatorType.PhaseClosure` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `Measurement` |
| 分类 (Category) | 测量 |
| 分类顺序 (CategoryOrder) | 7 |
| 版本 (Version) | `1.0.1` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:Measurement`, `分类显示:测量`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于对二维包裹相位图执行 Itoh、质量引导、洪泛或 2D DCT 最小二乘解缠绕，并输出解缠相位、残差点诊断与不连续区域。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `Itoh 行列积分、质量图引导与 2D DCT 全局最小二乘二维相位解缠绕` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：前置拦截浮点 NaN/±Infinity 并校验 PhaseImage 与可选 QualityMap 契约位深（8U/16U/32F/64F × C1/C3）及分辨率严格一致，将输入归一化并折叠至 (-π, π] 包裹相位图，统计 2x2 闭合环路缠绕相位梯度和非零残差点总数（ResidueCount）；按配置在纯托管双精度累积域执行 Itoh 先行后列一维包裹差分积分、基于确定性复合优先级破平局优先队列的质量引导扩展、四邻域 FIFO 广度洪泛解缠（含未访问孤岛补填）或基于 2D Type-II DCT 的全局最小二乘泊松方程求解（dct_ls，支持无权一步求解及外部 QualityMap PCG 加权求解）；当给定波长大于 0 时换算为物理位移场并执行 CV_32F 后置有限值门禁，同步输出 0.9π 跳变不连续掩膜、零梯度安全的平滑质量评分与防次正规极差溢出的三联伪彩可视化图像。
- 先校验必填输入：`PhaseImage`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Wavelength`、`UnwrapMethod`、`QualityMap`。
- 参数解析覆盖 2 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `PhaseClosureCore(TryPrepareWrappedPhaseFromGrayscaleDoubles / CountResidues / ItohUnwrapRadians / QualityGuidedUnwrapRadians / FloodFillUnwrapRadians / DctLeastSquaresUnwrapRadians / DetectDiscontinuities / TryQuantizeToDisplayBytes) + Cv2.CheckRange / Cv2.ApplyColorMap`
- `Cv2.CheckRange`
- `Cv2.ApplyColorMap`
- `Cv2.CvtColor`
- `Cv2.PutText`
- `Cv2.AddWeighted`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `UnwrapMethod` | 解缠绕方法 | `enum` | itoh | itoh/Itoh 行列积分；quality/质量图引导；floodfill/四邻域洪泛；dct_ls/2D DCT 最小二乘 | Yes | 未连接 UnwrapMethod 输入端口时使用的二维相位解缠绕算法。 |
| `Wavelength` | 波长(nm) | `double` | 0 | >= 0 | Yes | 未连接 Wavelength 输入端口时的干涉测量波长（nm，默认 0 表示输出弧度 rad；大于 0 时按 Wavelength/(2π) 换算物理位移）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `PhaseImage` | 包裹相位图 | `Image` | Yes | 输入的二维包裹相位图像（8U/16U 自动按 [0, 2π] 线性缩放后折叠至 (-π, π]，32F/64F 直接按弧度折叠至 (-π, π]）。 |
| `Wavelength` | 波长 | `Float` | No | 干涉测量波长（nm，默认 0）；未连接时优先读取节点参数 Wavelength。大于 0 时将解缠相位按 Wavelength/(2π) 换算为物理位移量，小于等于 0 时保持弧度（rad）。 |
| `UnwrapMethod` | 解缠绕方法 | `String` | No | 解缠绕算法选择字符串（未连接时优先读取节点参数 UnwrapMethod）：itoh（行列顺序积分，默认）、quality（质量图优先队列引导）、floodfill（四邻域洪泛解缠）或 dct_ls（基于 2D Type-II DCT 的全局最小二乘泊松方程解缠）。 |
| `QualityMap` | 质量图 | `Image` | No | 可选外部像素质量权重图（分辨率须与 PhaseImage 完全一致，值越大优先级越高）；未提供时按局部梯度倒数自动生成。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `UnwrappedPhase` | 解缠绕相位图 | `Image` | 连续解缠后的单通道 32 位浮点相位图像（CV_32FC1，Wavelength>0 时量纲为 nm，否则为 rad）。 |
| `Discontinuities` | 相位不连续图 | `Image` | 包裹相位相邻像素跳变幅度超过 0.9π 的相位撕裂/跳变不连续边界二值掩膜图（CV_8UC1）。 |
| `Quality` | 质量评分 | `Float` | 基于解缠相位场 Sobel 梯度幅值标准差计算的平滑稳定性评分（范围 0~1，越接近 1 表示场越平滑）。 |
| `Image` | 结果图像 | `Image` | 横向三联拼接伪彩色可视化图像（依次显示包裹相位 Wrapped、解缠相位 Unwrapped 及不连续掩膜叠加图）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `UnwrapMethod` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | UnwrapMethod | `PHASE_CLOSURE_PORT_OR_PARAM` |
| `Wavelength` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | Wavelength | `PHASE_CLOSURE_PORT_OR_PARAM` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `PhaseImage` | Allowed:8, Rejected:8, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F, CV_64F | CV_32F | 1, 3 | Verified phase-unwrapping input domain. | Normalize to single-channel CV_32F with depth-specific phase scaling. | CV_32FC1 business output with CV_8UC3 visualization. | Reject non-finite floating values; preserve floating phase units. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `QualityMap` | Allowed:8, Rejected:8, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F, CV_64F | CV_32F | 1, 3 | Verified phase-unwrapping input domain. | Normalize to single-channel CV_32F with depth-specific phase scaling. | CV_32FC1 business output with CV_8UC3 visualization. | Reject non-finite floating values; preserve floating phase units. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `PhaseImage` | Default | CV_32FC1 | Phase and optional quality inputs are normalized to single-channel CV_32F. | `Allowed` | `VerifiedSupport` | C3 -> Gray; CV_8U/CV_16U scale to 0..2pi; CV_32F/CV_64F preserve phase values before CV_32F conversion. | UnwrappedPhase is CV_32FC1 and visualization is CV_8UC3. | Integer phase inputs use full-range scaling; floating inputs stay in their native phase domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `PhaseImage` | Default | CV_8UC1, CV_8UC3, CV_16UC1, CV_16UC3 | Phase and optional quality inputs are normalized to single-channel CV_32F. | `Allowed` | `VerifiedConversion` | C3 -> Gray; CV_8U/CV_16U scale to 0..2pi; CV_32F/CV_64F preserve phase values before CV_32F conversion. | UnwrappedPhase is CV_32FC1 and visualization is CV_8UC3. | Integer phase inputs use full-range scaling; floating inputs stay in their native phase domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `PhaseImage` | Default | CV_32FC3, CV_64FC1, CV_64FC3 | Phase and optional quality inputs are normalized to single-channel CV_32F. | `Allowed` | `VerifiedConversion` | C3 -> Gray; CV_8U/CV_16U scale to 0..2pi; CV_32F/CV_64F preserve phase values before CV_32F conversion. | UnwrappedPhase is CV_32FC1 and visualization is CV_8UC3. | Integer phase inputs use full-range scaling; floating inputs stay in their native phase domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `PhaseImage` | Default | CV_8UC2, CV_8UC4, CV_16UC2, CV_16UC4, CV_32FC2, CV_32FC4, CV_64FC2, CV_64FC4 | Unsupported image channel count for phase unwrapping. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |
| `QualityMap` | Default | CV_32FC1 | Phase and optional quality inputs are normalized to single-channel CV_32F. | `Allowed` | `VerifiedSupport` | C3 -> Gray; CV_8U/CV_16U scale to 0..2pi; CV_32F/CV_64F preserve phase values before CV_32F conversion. | UnwrappedPhase is CV_32FC1 and visualization is CV_8UC3. | Integer phase inputs use full-range scaling; floating inputs stay in their native phase domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `QualityMap` | Default | CV_8UC1, CV_8UC3, CV_16UC1, CV_16UC3 | Phase and optional quality inputs are normalized to single-channel CV_32F. | `Allowed` | `VerifiedConversion` | C3 -> Gray; CV_8U/CV_16U scale to 0..2pi; CV_32F/CV_64F preserve phase values before CV_32F conversion. | UnwrappedPhase is CV_32FC1 and visualization is CV_8UC3. | Integer phase inputs use full-range scaling; floating inputs stay in their native phase domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `QualityMap` | Default | CV_32FC3, CV_64FC1, CV_64FC3 | Phase and optional quality inputs are normalized to single-channel CV_32F. | `Allowed` | `VerifiedConversion` | C3 -> Gray; CV_8U/CV_16U scale to 0..2pi; CV_32F/CV_64F preserve phase values before CV_32F conversion. | UnwrappedPhase is CV_32FC1 and visualization is CV_8UC3. | Integer phase inputs use full-range scaling; floating inputs stay in their native phase domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE12_REGRESSION` |
| `QualityMap` | Default | CV_8UC2, CV_8UC4, CV_16UC2, CV_16UC4, CV_32FC2, CV_32FC4, CV_64FC2, CV_64FC4 | Unsupported image channel count for phase unwrapping. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_STAGE12_REGRESSION` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`F79325C0939DDDDB7DC0CE110486E4F172261A50BFBE85552748790055A57A1E`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.PhaseClosureCore`
- `type:ClearVision.Product.Infrastructure.Operators.PhaseClosureImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Method` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `ProcessingTimeMs` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `ResidueCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 质量引导模式（quality）与 DCT 最小二乘模式（dct_ls）为 O(W*H log(W*H))；Itoh 与洪泛（floodfill）模式为 O(W*H) |
| 典型耗时 (Typical Latency) | 22 个合成 Golden 基准用例实测平均 1.429 ms，最大 4.590 ms |
| 内存特征 (Memory Profile) | O(W*H)（包裹/解缠相位缓冲、访问标记、确定性优先队列或 DCT 工作区与三联可视化画布） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 19 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：相邻像素真实相位步长满足平滑采样条件（|Δφ| < π）的连续二维包裹相位图解缠绕。
- 适合 (Suitable)：含局部噪声或孤立残差点（ResidueCount > 0）时可使用 dct_ls 全局最小二乘泊松求解抑制路径积分误差扩散。
- 适合 (Suitable)：光学干涉或条纹投影形貌检测中需同步输出解缠相位（或纳米光程位移）、残差点计数、不连续跳变掩膜与质量评分的场景。
- 不适合 (Not Suitable)：存在超过 π 的大面积真实陡峭台阶断层或高密度非保守奇点、必须依赖外部先验掩膜或枝切法（Branch-Cut）隔离的相位场。

## 已知限制 / Known Limitations
1. quality 模式在未提供外部 QualityMap 时使用包裹相位局部 Sobel 梯度幅值倒数作为内置质量图。
2. dct_ls 为全局 L2 最小二乘解，含残差点时会在残差附近平滑分摊相位不一致性，相较路径积分显著抑制全局 2π 条纹扩散但局部梯度可能略微平滑。
3. 输出的 Quality 为基于解缠后梯度标准差的平滑稳定性启发式评分，并非经计量标定的相位物理不确定度。
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
6. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.1 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
