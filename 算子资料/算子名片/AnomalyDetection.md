# 异常检测 / AnomalyDetection

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `AnomalyDetectionOperator` |
| 枚举值 (Enum) | `OperatorType.AnomalyDetection` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `AiInference` |
| 分类 (Category) | AI推理 |
| 分类顺序 (CategoryOrder) | 9 |
| 版本 (Version) | `1.4.0` |
| 生命周期 (Lifecycle) | 实验 `Experimental` |
| 生命周期说明 (Lifecycle Note) | 简化 PatchCore 风格实现，部署前必须使用现场数据验证特征库、阈值和稳定性。 |
| 默认隐藏 (Default Hidden) | No |
| AI 默认推荐 (Default AI Recommendation) | Yes |
| AI 必须披露状态 (Requires Disclosure) | Yes |
| Execution | `Implemented` |
| AlgorithmQuality | `PublicDatasetEvidence` |
| ProductionReadiness | `Experimental` |
| FieldValidation | `NotValidated` |
| Quality Evidence Refs | quality/evals/reports/AnomalyDetection_mvtec_baseline.json<br>quality/evals/reports/operator-precision-after-acceptance.json<br>quality/evals/reports/operator-precision-phase5-comparison.json<br>quality/evals/reports/operator-quality-phase5-evidence.json |
| Evidence Scope | `DefaultMode` |
| Evidence Identity | `clearvision-operator-quality-phase5-evidence@1.0.0:b937c489f0c3cd36387b35663e7490b52aa32d9708e6ab3e92f3722ff2f95210/anomaly-mode-scoped-public-and-contract-evidence` |
| Mode Evidence | FeatureExtractor=lab_gradient_stats(default): PublicDatasetEvidence; adopted=True; default=True; Traditional mode has MVTec-lite public-dataset evidence.<br>FeatureExtractor=onnx_embedding: SyntheticBenchmarkEvidence; adopted=True; default=False; Preprocessing/model/feature-bank identity contract is fail-closed; no public-dataset accuracy claim is inherited from traditional mode. |
| 标签 (Tags) | `AlgorithmQuality:PublicDatasetEvidence`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Experimental`, `anomaly-detection`, `experimental`, `industrial-remediation`, `分类:AiInference`, `分类显示:AI推理`, `生命周期:Experimental`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于运行简化版 PatchCore 异常检测器，支持训练/推理模式和特征库持久化。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `简化版 PatchCore 局部特征记忆库无监督异常检测` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含模型或推理资源解析逻辑，核心结果取决于模型文件、标签配置、阈值和运行时推理环境。

## 实现策略 / Implementation Strategy
- 核心实现策略：支持训练（train）与推理（inference）双模式；按滑动窗口（PatchSize/PatchStride）提取图像块特征（支持免模型的 lab_gradient_stats 颜色梯度统计特征或带 SHA-256 与预处理指纹闭环校验的 onnx_embedding 深度特征），训练阶段通过 Coreset 子采样构建并持久化正常样本特征记忆库，推理阶段经引用计数缓存加载特征库，计算各图块到正常特征库的最近邻距离并生成图像级异常分数、热力图与二值异常掩码。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Image`、`NormalImages`。
- 参数解析覆盖 17 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `SimplePatchCoreDetector (BuildFeatureBank / Analyze) + Lab梯度统计 / ONNX Embedding 特征提取 + Coreset 最近邻距离`
- `OperatorBase.Get*Param(...)`
- `Path.GetFullPath`
- `File.Exists`
- `SimplePatchCoreDetector.BuildFeatureBank`
- `SimplePatchCoreDetector.Save`
- `SimplePatchCoreDetector.Analyze`
- `SimplePatchCoreDetector.Load`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Mode` | 模式 | `enum` | inference | inference/推理模式；train/训练模式 | Yes | 运行模式：inference 加载已有特征库对单帧图像执行异常推理；train 从 NormalImages 提取特征并构建正常记忆库。 |
| `FeatureBankPath` | 特征库路径 | `file` | "" | - | No | 推理模式下直接加载的本地正常样本特征库文件路径（与 ModelId 二选一互斥配置）。 |
| `SaveFeatureBankPath` | 保存特征库路径 | `file` | "" | - | No | 训练模式下将构建完成的正常特征记忆库序列化保存到磁盘的目标文件路径（仅训练模式生效）。 |
| `ModelId` | 模型ID | `string` | "" | - | No | 通过模型目录（ModelCatalog）检索特征库资源的标识 ID（推理模式下与 FeatureBankPath 二选一）。 |
| `ModelCatalogPath` | 模型目录路径 | `file` | "" | - | No | 模型资源目录 JSON 清单文件路径；当通过 ModelId 或 EmbeddingModelId 解析资源时用于定位自定义目录。 |
| `Backbone` | 主干网络 | `string` | simple_patchcore | - | No | 异常检测算法骨干标识，当前仅支持 simple_patchcore（兼容别名 patchcore）。 |
| `FeatureExtractorId` | 特征提取器 ID | `string` | lab_gradient_stats | - | No | 图块特征提取器类型：lab_gradient_stats 使用免模型 Lab 色彩与梯度统计；onnx_embedding 逐块提取 ONNX 深度向量；onnx_feature_map 整图一次前向输出多尺度空间特征图。 |
| `EmbeddingModelId` | 嵌入模型 ID | `string` | "" | - | No | 当 FeatureExtractorId 为 onnx_embedding 时，从模型目录检索深度特征提取 ONNX 模型的标识 ID。 |
| `EmbeddingModelPath` | 嵌入模型路径 | `file` | "" | - | No | 当 FeatureExtractorId 为 onnx_embedding 时，直接指定的深度特征提取 ONNX 模型本地文件路径。 |
| `EmbeddingManifestPath` | Embedding Manifest Path | `file` | "" | - | No | ONNX 嵌入模型的伴随清单文件路径，用于严格校验模型 SHA-256 哈希与图像归一化预处理指纹一致性。 |
| `PatchSize` | 补丁大小 | `int` | 32 | [4, 256] | Yes | 局部特征提取滑动窗口的正方形边长（单位：像素 px，范围 4~256，默认 32）。 |
| `PatchStride` | 补丁步长 | `int` | 16 | [1, 256] | Yes | 滑动窗口在水平与垂直方向的移动步长（单位：像素 px，范围 1~256，默认 16）；步长越小空间定位越精细但耗时增加。 |
| `CoresetRatio` | 核心集比例 | `double` | 0.2 | [0.01, 1] | Yes | 训练阶段保留到记忆库的核心集特征采样比例（0.01~1.0，默认 0.2）；调小可压缩特征库体积并加速最近邻检索。 |
| `Threshold` | 阈值 | `double` | 0.35 | [0, 1] | Yes | 判定图像及像素区域存在异常的归一化分数阈值（0.0~1.0，默认 0.35）；得分达到或超过该值判定为异常。 |
| `EnableCandidateProfile` | Enable Candidate Profile | `bool` | false | - | Yes | 是否启用预设候选调优参数组合（开启后若选用 mvtec_lite_v2 将自动接管窗口大小、步长、采样率与阈值）。 |
| `CandidateProfile` | Candidate Profile | `enum` | default | default/默认配置；mvtec_lite_v2/MVTec轻量预设v2 | Yes | 候选超参数预设方案：default 使用面板手动参数；mvtec_lite_v2 采用 16px 窗口/8px 步长/0.02 采样率与 0.10 阈值。 |
| `CandidateFallbackMode` | Candidate Fallback Mode | `enum` | UseDefault | UseDefault/回退默认参数；Fail/直接报错失败 | Yes | 当已加载的特征库结构与所选 CandidateProfile 不兼容时的处理策略：UseDefault 自动回退常规参数，Fail 阻断报错。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | No | 推理模式下的待检测输入图像；训练模式下若连入则作为训练完成后的预览评估图像（未连入时取首张正常样本图）。 |
| `NormalImages` | 正常样本图像集 | `Any` | No | 训练模式（Mode=train）下用于构建无缺陷正常特征记忆库的合格品图像列表（支持 ImageWrapper/Mat 集合）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `AnomalyScore` | 异常分数 | `Float` | 图像级归一化异常得分（0.0~1.0），分数越高代表与正常特征库偏离越显著。 |
| `IsAnomaly` | 是否异常 | `Boolean` | 异常判定布尔结果；当 AnomalyScore 大于或等于实际生效阈值（ThresholdUsed）时输出 true。 |
| `AnomalyMap` | 异常热力图 | `Image` | 将图块最近邻异常距离插值映射回原图尺寸生成的像素级异常响应热力图像。 |
| `AnomalyMask` | 异常掩码 | `Image` | 按生效阈值对异常响应图二值化生成的缺陷区域掩码图像。 |
| `FeatureBankPath` | 特征库路径 | `String` | 本次推理实际加载或训练模式持久化保存的特征库文件完整路径。 |
| `PatchCount` | 图块数量 | `Integer` | 当前特征记忆库中经 Coreset 采样保留的特征向量总块数（或当前分析滑窗图块计数）。 |
| `ThresholdUsed` | 实际阈值 | `Float` | 本次异常判定实际采用的分数阈值（启用候选配置预设时可能覆盖基础 Threshold 参数）。 |
| `Diagnostics` | 诊断信息 | `Any` | 包含运行模式、特征提取器类型、模型/特征库来源、预处理指纹及候选配置回退原因的结构化诊断字典。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `EmbeddingManifestPath` | required; ANY(FeatureExtractorId == onnx_embedding \|\| FeatureExtractorId == onnx_feature_map) | visible: -; hidden: ALL(FeatureExtractorId != onnx_embedding && FeatureExtractorId != onnx_feature_map) | enabled: -; disabled: ALL(FeatureExtractorId != onnx_embedding && FeatureExtractorId != onnx_feature_map) | ALL(FeatureExtractorId != onnx_embedding && FeatureExtractorId != onnx_feature_map) | model_resource | - | `ANOMALY_EMBEDDING_MANIFEST_REQUIRED` |
| `EmbeddingModelId` | required; ALL(Mode == train); ANY(FeatureExtractorId == onnx_embedding \|\| FeatureExtractorId == onnx_feature_map) | visible: -; hidden: ALL(FeatureExtractorId != onnx_embedding && FeatureExtractorId != onnx_feature_map) | enabled: -; disabled: ALL(FeatureExtractorId != onnx_embedding && FeatureExtractorId != onnx_feature_map) | ALL(FeatureExtractorId != onnx_embedding && FeatureExtractorId != onnx_feature_map) | model_resource | - | `ANOMALY_TRAINING_EMBEDDING_MODEL_REQUIRED` |
| `EmbeddingModelPath` | required; ALL(Mode == train); ANY(FeatureExtractorId == onnx_embedding \|\| FeatureExtractorId == onnx_feature_map) | visible: -; hidden: ALL(FeatureExtractorId != onnx_embedding && FeatureExtractorId != onnx_feature_map) | enabled: -; disabled: ALL(FeatureExtractorId != onnx_embedding && FeatureExtractorId != onnx_feature_map) | ALL(FeatureExtractorId != onnx_embedding && FeatureExtractorId != onnx_feature_map) | model_resource | - | `ANOMALY_TRAINING_EMBEDDING_MODEL_REQUIRED` |
| `FeatureBankPath` | metadata; ALL(Mode == inference) | visible: -; hidden: - | enabled: -; disabled: - | - | feature_bank | - | `ANOMALY_FEATURE_BANK_SOURCE_REQUIRED` |
| `ModelCatalogPath` | optional; - | visible: -; hidden: - | enabled: -; disabled: ALL(ModelId is empty && EmbeddingModelId is empty) | - | model_catalog | - | `ANOMALY_CATALOG_REQUIRES_RESOURCE_ID` |
| `ModelId` | metadata; ALL(Mode == inference) | visible: -; hidden: - | enabled: -; disabled: - | - | feature_bank | - | `ANOMALY_FEATURE_BANK_SOURCE_REQUIRED` |
| `SaveFeatureBankPath` | optional; - | visible: -; hidden: ALL(Mode == inference) | enabled: -; disabled: ALL(Mode == inference) | ALL(Mode == inference) | feature_bank | - | `ANOMALY_FEATURE_BANK_SAVE_ONLY_FOR_TRAINING` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:1, Rejected:3, Unknown:0 | Verified production support is present. | CV_8U | CV_8U, CV_32F | 3 | Verified 8-bit BGR anomaly-detection input domain. | No depth scaling before PatchCore; ONNX preprocessing normalizes explicitly. | Float score map with 8-bit mask and visualization evidence. | Legacy 0..255 BGR intensity domain. | NotApplicableFor8U | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_8UC2, CV_8UC4 | Anomaly detection requires an 8-bit BGR image. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_NIGHTLY_MODEL_TESTS` |
| `Image` | Default | CV_8UC3 | Simplified PatchCore and ONNX embedding evidence is verified for 8-bit BGR images. | `Allowed` | `VerifiedSupport` | BGR is consumed directly by the PatchCore feature path and normalized by ONNX preprocessing. | Score maps are CV_32FC1 and masks/visualizations are 8-bit. | Legacy 0..255 BGR intensity domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_NIGHTLY_MODEL_TESTS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`9782ED506864C4FE830019E2E3E866D086359EA580F7FAE6743EB5AF007DA15C`
- `type:ClearVision.Product.Infrastructure.AI.Anomaly.OnnxPatchEmbeddingExtractor`
- `type:ClearVision.Product.Infrastructure.AI.Anomaly.SimplePatchCoreDetector`
- `type:ClearVision.Product.Infrastructure.Operators.AnomalyDetectionCore`
- `type:ClearVision.Product.Infrastructure.Operators.AnomalyDetectionImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 推理阶段 O(P * B * D)，训练阶段 O(N * P * B * D)，其中 P 为单图滑窗块数，B 为 Coreset 特征库向量数，D 为特征维度 |
| 典型耗时 (Typical Latency) | Lab 统计特征推理约 5~25 ms（取决于图像分辨率、PatchStride 与 Coreset 规模）；ONNX 嵌入模式视骨干网络大小而定 |
| 内存特征 (Memory Profile) | O(B * D + W*H)（内置最多 8 个特征库的引用计数缓存） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 18 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：仅拥有合格品（OK）样本、缺乏缺陷标注样本时的工业表面划痕、污渍、异物等无监督异常初筛。
- 适合 (Suitable)：现场小批量正常图像快速构建本地特征库并立即输出像素级异常热力图与二值掩码。
- 不适合 (Not Suitable)：背景剧烈变化、工件位置未对齐或光照波动显著且未做归一化固定的非受控场景。
- 不适合 (Not Suitable)：需要对缺陷做精细多类别语义区分的任务（请改用 DeepLearning 目标检测/分类或 SemanticSegmentation）。

## 已知限制 / Known Limitations
1. 当前为实验态（Experimental）简化版 PatchCore 实现，上线前必须使用产线真实样本标定阈值与误报率。
2. 使用 onnx_embedding 深度特征时，推理端 ONNX 模型文件 SHA-256 与预处理清单指纹必须与训练特征库严格一致，否则按安全闭环直接拒绝推理。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
4. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。
5. 模型推理类路径依赖模型文件、标签、运行时库和硬件后端，算法准确率不由算子元数据单独保证。
6. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.4.0 | 2026-12-26 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
