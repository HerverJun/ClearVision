# 颜色分布异常检测 / ColorAnomaly

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ColorAnomalyOperator` |
| 枚举值 (Enum) | `OperatorType.ColorAnomaly` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `DefectDetection` |
| 分类 (Category) | 缺陷检测 |
| 分类顺序 (CategoryOrder) | 6 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `color-anomaly`, `defect-detection`, `unsupervised`, `分类:DefectDetection`, `分类显示:缺陷检测`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于基于正常品（OK）在 CIE Lab 空间建立 6 维颜色与纹理多元高斯正常包络，通过马氏距离检出色差、混料、污渍、泛黄与涂胶异常。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `CIE Lab 6 维色彩与局部纹理多元高斯马氏距离无监督异常检测` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含模型或推理资源解析逻辑，核心结果取决于模型文件、标签配置、阈值和运行时推理环境。

## 实现策略 / Implementation Strategy
- 核心实现策略：从单文件 .cvcolor.json 加载经 OK 正常品学习得到的 Lab 6 维均值向量与正则化协方差逆矩阵（带引用计数缓存）；推理时将 BGR 图像转换至 CIE Lab 空间并按模型滑窗计算每块特征到正常分布的马氏距离，生成像素级异常分数图、Turbo 热力图与二值异常掩码，综合异常得分与异常面积占比进行 OK/NG 判定。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `OpenCvSharp BGR2Lab + ColorAnomalyCore (6-D Lab Mean/Std Regularized Covariance & Mahalanobis Distance)`
- `OperatorBase.Get*Param(...)`
- `Cv2.CvtColor`
- `Cv2.FindContours`
- `Cv2.ContourArea`
- `Cv2.BoundingRect`
- `Cv2.DrawContours`
- `Cv2.GaussianBlur`
- `Cv2.ApplyColorMap`
- `Cv2.Rectangle`
- `Cv2.PutText`
- `Path.GetFullPath`
- `File.Exists`
- `ImageWrapper`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ModelPath` | 颜色模型路径 | `file` | "" | - | Yes | 通过无监督模型工作台生成的颜色正常分布模型文件（.cvcolor.json）。 |
| `ScoreThreshold` | 异常判定阈值 | `double` | 0.35 | [0.01, 1] | Yes | 判定局部像素块色偏异常的归一化得分阈值（0.01~1.0）。 |
| `MinAbnormalAreaRatio` | 最小异常面积占比 | `double` | 0.005 | [0, 1] | Yes | 触发图像级 NG（IsAnomaly=true）所需的最低异常面积比例（默认 0.005 即 0.5%）。 |
| `MinDefectArea` | 最小缺陷面积 | `int` | 25 | [1, 10000000] | Yes | 保留为有效异常色块的最小连通域像素面积（px²，默认 25）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待检测的 8 位 3 通道 BGR 彩色图像。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 在输入图像上绘制异常色块外接框、得分与异常面积占比的可视化结果图像。 |
| `AnomalyMap` | 异常热力图 | `Image` | 基于马氏距离归一化响应生成的 Turbo 伪彩色热力图像。 |
| `AnomalyMask` | 异常掩码 | `Image` | 经最小面积过滤后的 8 位单通道异常区域二值掩码。 |
| `AnomalyScore` | 异常分数 | `Float` | 图像级最高归一化颜色偏离分数（0.0~1.0）。 |
| `AbnormalAreaRatio` | 异常面积占比 | `Float` | 有效异常区域像素占检测区域总像素的比例（0.0~1.0）。 |
| `IsAnomaly` | 是否异常 | `Boolean` | 当有效异常得分达到 ScoreThreshold 且异常面积占比达到 MinAbnormalAreaRatio 时输出 true。 |
| `DefectCount` | 异常区域数 | `Integer` | 通过最小面积过滤的异常色块连通域数量。 |
| `Diagnostics` | 诊断信息 | `Any` | 包含模型来源、训练块数、生效阈值及面积占比的结构化诊断字典。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `ModelPath` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | model_resource | - | `COLOR_ANOMALY_MODEL_PATH_REQUIRED` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:1, Rejected:3, Unknown:0 | Verified production support is present. | CV_8U | CV_8U | 3 | Verified 8-bit BGR color anomaly detection domain. | Converts BGR to CIE Lab prior to multivariate Mahalanobis scoring. | 8-bit defect mask, heatmap, and annotated visualization. | Legacy 0..255 BGR color domain. | NotApplicableFor8U | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_8UC2, CV_8UC4 | ColorAnomaly requires an 8-bit 3-channel BGR image. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E1_UNIT_TESTS` |
| `Image` | Default | CV_8UC3 | Unsupervised Lab color distribution anomaly detection requires 8-bit 3-channel BGR images. | `Allowed` | `VerifiedSupport` | BGR input is converted into CIE Lab color space for patch Mahalanobis distance evaluation. | Outputs 8-bit anomaly mask, Turbo heatmap, and annotated BGR visualization. | Legacy 0..255 BGR color domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E1_UNIT_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`01F024FFB3CDFE8FE9059FCC213D244E1771E00D979F934F2D752B97B82F35EB`
- `type:ClearVision.Product.Infrastructure.AI.Unsupervised.ColorAnomalyCore`
- `type:ClearVision.Product.Infrastructure.Operators.ColorAnomalyImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H) |
| 典型耗时 (Typical Latency) | 纯 CPU 约 2~6 ms（640×480 图像） |
| 内存特征 (Memory Profile) | O(W*H) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：涂胶颜色/断胶、药片色差混料、线束护套颜色偏离及布匹/板材局部脏污泛黄检测。
- 适合 (Suitable)：无需人工微调 HSV/RGB 固定区间，直接通过一批正常品自动学习允许的颜色波动范围。
- 不适合 (Not Suitable)：单幅图像内同时包含多种截然不同色彩图案的复杂多色物体（请改用 VariationModel 或 AnomalyDetection）。
- 不适合 (Not Suitable)：强反光高光变化剧烈且未配置偏振/稳定光源的环境。

## 已知限制 / Known Limitations
1. 仅支持 8 位 3 通道 BGR 彩色图像输入；灰度图无法执行 Lab 色彩建模。
2. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
4. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。
5. 模型推理类路径依赖模型文件、标签、运行时库和硬件后端，算法准确率不由算子元数据单独保证。
6. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
