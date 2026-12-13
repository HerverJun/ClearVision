# 帧变化触发 / FrameChangeTrigger

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `FrameChangeTriggerOperator` |
| 枚举值 (Enum) | `OperatorType.FrameChangeTrigger` |
| 暴露分类 (Exposure) | `package-internal` |
| 暴露原因 (Exposure Reason) | Runtime trigger stays product-internal and outside the package-public projection. |
| 分类 ID (CategoryId) | `FlowControl` |
| 分类 (Category) | 流程控制 |
| 分类顺序 (CategoryOrder) | 12 |
| 版本 (Version) | `1.0.1` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:FlowControl`, `分类显示:流程控制`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于通过连续帧 ROI 变化判断端子是否到达；未到料时短路当前检测周期，避免空帧进入深度学习。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于 ROI 灰度帧差、参考背景更新与边沿冷却的视频流到料软触发` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：按算子实例维护参考灰度 ROI 状态机，提取并可选模糊/亮度归一化当前帧 ROI，与上一帧、稳定背景或 EMA 参考帧做绝对灰度差分及可选形态学开运算，结合像素数/占比双门限、连续变化帧确认、上升沿锁定与冷却窗口判定到料；未触发且开启跳过开关时直接发出 ShortCircuit 短路下游推理。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 20 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 源码包含短路输出路径，可在条件不满足时阻止后续节点继续执行。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `FrameChangeTriggerKernel.BuildGrayRoi / Evaluate + ExecutionStateKey + OperatorExecutionOutput.ShortCircuit`
- `FrameChangeTriggerKernel.BuildGrayRoi`
- `FrameChangeTriggerKernel.Evaluate`
- `FrameChangeTriggerKernel.ResolveRoi`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Enabled` | 启用检测 | `bool` | true | - | Yes | 关闭后图像直接放行，不做帧差判断。 |
| `ShortCircuitWhenNotTriggered` | 未触发时跳过本轮 | `bool` | true | - | Yes | 开启后，未检测到到料变化时短路当前流程，不执行后续 YOLO 和结果输出。 |
| `Profile` | 参数配置档 | `enum` | line_fast_default | line_fast_default/快速默认档(line_fast_default)；line_noise_guard/抗噪保护档(line_noise_guard)；line_low_contrast/低对比增强档(line_low_contrast) | Yes | 默认 line_fast_default；line_noise_guard 和 line_low_contrast 必须作为证据 profile 显式启用。 |
| `PixelThreshold` | 像素差阈值 | `int` | 30 | [1, 255] | Yes | 单个像素灰度差超过该值才计入变化区域。现场反光/抖动多时可适当调高。 |
| `MinChangeRatio` | 最小变化比例 | `double` | 0.02 | [0, 1] | Yes | ROI 内变化像素占比达到该值才认为到料。误触发多时调高，漏检时调低。 |
| `MinChangePixels` | 最小变化像素数 | `int` | 500 | >= 0 | Yes | ROI 内变化像素数量下限，用于过滤小面积噪声。 |
| `CooldownMs` | 冷却时间(ms) | `int` | 1200 | [0, 60000] | Yes | 触发后在该时间内抑制重复触发，防止同一端子停留期间重复判定。 |
| `RoiX` | 检测区域X | `int` | 0 | >= 0 | Yes | 到料检测 ROI 左上角 X。 |
| `RoiY` | 检测区域Y | `int` | 0 | >= 0 | Yes | 到料检测 ROI 左上角 Y。 |
| `RoiW` | 检测区域宽度 | `int` | 0 | >= 0 | Yes | 到料检测 ROI 宽度；0 表示从 X 到图像右边界。 |
| `RoiH` | 检测区域高度 | `int` | 0 | >= 0 | Yes | 到料检测 ROI 高度；0 表示从 Y 到图像下边界。 |
| `BlurSize` | 降噪模糊核 | `int` | 0 | [0, 15] | Yes | 0 表示关闭；开启时必须为 3 到 15 的奇数。 |
| `MorphOpenSize` | 开运算核 | `int` | 0 | [0, 15] | Yes | 0 表示关闭；开启时必须为 3 到 15 的奇数，用于去除孤立噪声。 |
| `NormalizeMode` | 亮度归一化 | `enum` | None | None/不归一化；MeanShift/均值对齐；PercentileClip/分位数截断 | Yes | None、MeanShift 或 PercentileClip。 |
| `ReferenceUpdateMode` | 参考帧更新 | `enum` | PreviousFrame | PreviousFrame/上一帧差分；StableBackground/稳定背景更新；ExponentialMovingAverage/指数滑动平均(EMA) | Yes | PreviousFrame、StableBackground 或 ExponentialMovingAverage。 |
| `ReferenceUpdateAlpha` | 参考更新系数 | `double` | 0.05 | [0, 1] | Yes | 仅 ExponentialMovingAverage 使用，范围 0 到 1。 |
| `AdaptivePixelThreshold` | 自适应像素阈值 | `bool` | false | - | Yes | 默认关闭；低对比 evidence profile 可显式启用。 |
| `MinConsecutiveChangedFrames` | 连续变化帧数 | `int` | 1 | >= 1 | Yes | 至少连续多少帧达到变化阈值才触发，用于抑制单帧闪烁。 |
| `ResetAfterNoChangeFrames` | 无变化复位帧数 | `int` | 1 | >= 0 | Yes | 连续无变化达到该帧数后复位边沿状态；0 表示关闭。 |
| `TriggerOnRisingEdgeOnly` | 仅上升沿触发 | `bool` | true | - | Yes | 开启后持续变化只在进入变化状态的边沿触发一次。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 连续采集的当前帧输入图像（非空 Mat），用于 ROI 帧差分析并在放行时克隆透传。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 输出图像 | `Image` | 原样克隆透传的当前帧图像，供触发放行后的下游视觉或 AI 算子继续处理。 |
| `Triggered` | 是否触发 | `Boolean` | 本帧是否满足到料变化、边沿与冷却条件并触发放行（关闭启用检测时恒为 true）。 |
| `ChangeScore` | 变化比例 | `Float` | 当前检测 ROI 内超过有效灰度差阈值的变化像素占总像素比例（0.0~1.0）。 |
| `ChangedPixels` | 变化像素数 | `Integer` | 当前检测 ROI 内超过有效灰度差阈值的变化像素总个数。 |
| `Reason` | 判定原因 | `String` | 本帧触发或抑制的内部状态码说明（如 baseline_init、cooldown、below_threshold、triggered、disabled 等）。 |
| `BaselineReady` | 基线已建立 | `Boolean` | 当前实例是否已完成参考基线帧初始化并具备帧差比对条件。 |
| `TotalPixels` | 有效像素数 | `Integer` | 实际生效的裁剪后检测 ROI 区域总像素数量（宽 × 高）。 |
| `CooldownRemainingMs` | 剩余冷却时间(ms) | `Integer` | 前一次触发后当前仍处于重复触发抑制窗口的剩余毫秒数（未处于冷却期时为 0）。 |
| `EffectivePixelThreshold` | 有效像素差阈值 | `Integer` | 本帧实际生效的单像素灰度差阈值（开启自适应像素阈值时可能动态调整）。 |
| `EffectiveMinChangeRatio` | 有效最小变化比例 | `Float` | 本帧实际生效的最小变化像素占比门限。 |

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
- 组合指纹 (Generation Fingerprint)：`0F567E07DD2F2CEE809CB57ABC59F7E5F98906E5452F01078860E1F2EDA20160`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `ConsecutiveChangedFrames` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `NoChangeFrames` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `NoMaterialFrame` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `StateKey` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `StateScope` | `Any` | 源码通过顶层输出字典索引赋值写入。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W_roi * H_roi)，与检测区域像素面积呈线性关系 |
| 典型耗时 (Typical Latency) | 0.5~3 ms（典型 1080p 局部或全幅 ROI） |
| 内存特征 (Memory Profile) | O(W_roi * H_roi) 每活跃算子实例（缓存参考帧与克隆透传帧） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 3 条 `OperatorExecutionOutput.Failure(...)` 路径。
- 短路契约：算子可返回 `ShortCircuit`，用于阻止后续节点在当前周期继续执行。

## 适用场景 / Use Cases
- 适合 (Suitable)：连续视频流采集中检测传送带端子/工件进入视野并仅在到料上升沿放行下游深度学习检测。
- 适合 (Suitable)：存在轻微环境光照波动或机械微颤现场的抗噪到料去重触发。
- 不适合 (Not Suitable)：相机本身处于运动扫描状态导致全幅背景剧烈位移的场景。
- 不适合 (Not Suitable)：单帧离线静态图片批处理（首帧仅用于建立基线 BaselineReady=false，默认不会触发）。

## 已知限制 / Known Limitations
1. 首帧进入时需建立参考基线（BaselineReady=false），在启用检测时首帧不会触发放行。
2. 空闲超过 30 分钟（StateTtl）未执行的实例状态会被后台清理，再次运行时将重新经历首帧建基线过程。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
6. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.1 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
