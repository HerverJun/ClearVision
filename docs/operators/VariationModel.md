# 统计黄金模板比对 / VariationModel

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `VariationModelOperator` |
| 枚举值 (Enum) | `OperatorType.VariationModel` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `defect-detection`, `unsupervised`, `variation-model`, `分类:DefectDetection`, `分类显示:缺陷检测`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于基于多张正常品（OK）图像统计均值与标准差容差包络（Variation Model），自动放宽边界抖动区并高速检出表面缺失、异物、丝印缺陷与错装。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `统计黄金模板（Variation Model）逐像素自适应容差比对` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含模型或推理资源解析逻辑，核心结果取决于模型文件、标签配置、阈值和运行时推理环境。

## 实现策略 / Implementation Strategy
- 核心实现策略：从单文件 .cvvar 模板加载经多张 OK 样本学习得到的逐像素均值图与标准差（或 MAD）容差图，内置引用计数文件指纹缓存；推理时自动按模板 ROI 裁剪（如有）、可选执行相位相关平移微对齐，按 |I - μ| > max(AbsThreshold, VarThreshold * σ) 计算超限像素掩码与归一化差异响应，再经形态学去噪和面积过滤输出缺陷列表与可视化结果。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 8 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `VariationModelCore (Welford Mean/Std & Median/MAD + Edge Tolerance Dilation) + OpenCvSharp PhaseCorrelate 平移配准与形态学连通域过滤`
- `OperatorBase.Get*Param(...)`
- `Cv2.GetStructuringElement`
- `Cv2.MorphologyEx`
- `Cv2.FindContours`
- `Cv2.ContourArea`
- `Cv2.BoundingRect`
- `Cv2.DrawContours`
- `Cv2.ApplyColorMap`
- `Cv2.CvtColor`
- `Cv2.Rectangle`
- `Cv2.PutText`
- `Cv2.PhaseCorrelate`
- `Cv2.WarpAffine`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ModelPath` | 模板模型路径 | `file` | "" | - | Yes | 通过无监督模型工作台生成的统计黄金模板文件路径（.cvvar）。 |
| `AbsThreshold` | 绝对灰度容差 | `double` | 15 | [1, 255] | Yes | 像素允许偏离均值的保底绝对灰度差（1~255，默认 15.0）。 |
| `VarThreshold` | 标准差倍率 | `double` | 3 | [0.5, 20] | Yes | 允许偏离标准差（或 MAD）的倍率系数（0.5~20.0，默认 3.0）；调大可进一步降低边界抖动误报。 |
| `ScoreThreshold` | 异常判定阈值 | `double` | 0.35 | [0.01, 1] | Yes | 判定为异常（IsAnomaly=true）的归一化分数门限（0.01~1.0）。 |
| `MinDefectArea` | 最小缺陷面积 | `int` | 20 | [1, 10000000] | Yes | 保留为有效缺陷的最小连通域像素面积（px²，默认 20）。 |
| `MorphOpenSize` | 形态学去噪核 | `int` | 3 | [0, 31] | Yes | 二值掩膜开运算去孤立噪点的核边长（0 表示关闭，奇数生效，默认 3）。 |
| `EnablePhaseAlignment` | 启用平移微配准 | `bool` | true | - | Yes | 推理前是否使用相位相关自动补偿小幅平移偏移（建议开启以抵抗治具微抖动）。 |
| `MaxAlignmentShift` | 最大配准偏移(px) | `double` | 24 | [1, 200] | Yes | 相位相关配准允许补偿的最大平移像素数，超限时放弃偏移并记录诊断。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待比对的 8 位灰度或 BGR 彩色检测图像。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 在输入图像上叠加红色缺陷轮廓框、异常分与缺陷计数的可视化结果图像。 |
| `DiffMap` | 差异热力图 | `Image` | 像素级超限偏差响应渲染的 Turbo 伪彩色热力图。 |
| `DefectMask` | 缺陷掩码 | `Image` | 经形态学清理与最小面积过滤后的 8 位单通道二值缺陷掩码。 |
| `AnomalyScore` | 异常分数 | `Float` | 图像级归一化异常得分（0.0~1.0），超过 ScoreThreshold 或存在有效缺陷时判定为异常。 |
| `IsAnomaly` | 是否异常 | `Boolean` | 异常判定结果：检出有效缺陷连通域且得分达到阈值时返回 true。 |
| `DefectCount` | 缺陷数量 | `Integer` | 通过最小面积过滤的有效缺陷连通域数量。 |
| `DefectArea` | 缺陷总面积 | `Float` | 所有有效缺陷连通域的累计像素面积（px²）。 |
| `Diagnostics` | 诊断信息 | `Any` | 包含模板尺寸、统计模式、平移配准偏移量与生效阈值的结构化诊断字典。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `ModelPath` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | model_resource | - | `VARIATION_MODEL_PATH_REQUIRED` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:2, Rejected:2, Unknown:0 | Verified production support is present. | CV_8U | CV_8U | 1, 3 | Verified 8-bit grayscale/BGR statistical variation template domain. | Matches the trained template channel mode without dynamic range compression. | 8-bit defect mask, Turbo diff heatmap, and visualization output. | Legacy 0..255 8-bit intensity domain. | NotApplicableFor8U | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_8UC3 | Statistical golden-template variation model supports 8-bit grayscale and BGR images. | `Allowed` | `VerifiedSupport` | Input image is converted to match the trained template channel layout (1-channel gray or 3-channel BGR). | Outputs 8-bit defect mask, Turbo heatmap DiffMap, and annotated BGR visualization. | Legacy 0..255 8-bit intensity domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E1_UNIT_TESTS` |
| `Image` | Default | CV_8UC2, CV_8UC4 | VariationModel requires an 8-bit grayscale or 3-channel BGR image. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E1_UNIT_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`2FA7CE194B4C9012557C3E8900D9682E52453F42F9A3CF1040111BACEED09A2C`
- `type:ClearVision.Product.Infrastructure.AI.Unsupervised.VariationModelCore`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.VariationModelImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W*H)（可选相位相关配准额外 O(W*H log(W*H))） |
| 典型耗时 (Typical Latency) | 纯 CPU 约 1~5 ms（640×480 图像） |
| 内存特征 (Memory Profile) | O(W*H) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：标签印刷、丝印字符缺陷、错印、漏印及污损的高速在线比对。
- 适合 (Suitable)：PCB 元件、冲压件、连接器、固定结构件的漏装、多料与外观异常检测（建议配合位置补正或开启相位配准）。
- 不适合 (Not Suitable)：工件存在大角度旋转或非刚性剧烈形变且上游未做几何对齐的场景。
- 不适合 (Not Suitable)：随机纹理背景且每次成像纹理排布完全不同的材质（请改用 AnomalyDetection 异常检测）。

## 已知限制 / Known Limitations
1. 内置相位相关配准仅补偿小幅平移偏移，若存在旋转请在上游串联位置补正算子。
2. 推理图像尺寸与模板不一致时会自动缩放对齐至模板尺寸，建议保持采图分辨率一致。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。
6. 模型推理类路径依赖模型文件、标签、运行时库和硬件后端，算法准确率不由算子元数据单独保证。
7. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-26 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
