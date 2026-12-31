# 语义分割 / SemanticSegmentation

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `SemanticSegmentationOperator` |
| 枚举值 (Enum) | `OperatorType.SemanticSegmentation` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `AiInference` |
| 分类 (Category) | AI推理 |
| 分类顺序 (CategoryOrder) | 9 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:AiInference`, `分类显示:AI推理`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于运行 ONNX 语义分割模型，输出类别图、着色可视化结果和各类别掩码。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `ONNX 像素级多类别语义分割推理` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含模型或推理资源解析逻辑，核心结果取决于模型文件、标签配置、阈值和运行时推理环境。

## 实现策略 / Implementation Strategy
- 核心实现策略：支持显式 ONNX 模型路径（ModelPath）与模型目录资产（ModelCatalogPath + ModelId）双模式解析，采用带引用计数租约与文件变更指纹校验的会话缓存（最多缓存 4 个会话）；通过 Cv2.Split/Merge 安全提取三通道并兼容多深度（CV_8U/16U/16S/32F/64F）归一化为 NCHW 张量执行推理，支持 [1,C,H,W]、[1,H,W,C] 与 [1,H,W] 输出张量逐像素取最大响应类别并还原至原图尺寸，输出单通道类别索引图、伪彩色图及受 MaxClassMasks 数量上限保护的按类别二值掩码字典。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 12 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `Microsoft.ML.OnnxRuntime.InferenceSession + NCHW 均值方差归一化预处理 + 逐像素 ArgMax 类别解码与伪彩色/掩码生成`
- `Cv2.Split`
- `Cv2.Resize`
- `Cv2.CvtColor`
- `Cv2.Merge`
- `Cv2.MinMaxLoc`
- `Cv2.Compare`
- `File.Exists`
- `JsonSerializer.Serialize`
- `OnnxSessionProviderHelper.ParseMode`
- `OnnxSessionProviderHelper.CreateSession`
- `InferenceSession`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ModelId` | 模型ID | `string` | "" | - | No | 从模型目录（ModelCatalog）中检索语义分割 ONNX 模型的标识 ID（与 ModelPath 二选一互斥）。 |
| `ModelCatalogPath` | 模型目录路径 | `file` | "" | - | No | 自定义模型目录 JSON 清单文件路径；配合 ModelId 解析分割模型与默认输入尺寸/类别名。 |
| `ModelPath` | 模型路径 | `file` | "" | - | No | 直接指定的本地语义分割 ONNX 模型文件（.onnx）路径（与 ModelId 二选一互斥）。 |
| `InputSize` | 输入尺寸 | `string` | 512,512 | - | Yes | 送入分割网络前缩放的模型输入宽高（格式为 Width,Height，如 512,512；目录含尺寸时可自动覆盖默认值）。 |
| `NumClasses` | 类别数量 | `int` | 21 | [2, 4096] | Yes | 语义分割模型输出的类别通道总数（范围 2~4096，默认 21；保持默认值时优先读取模型目录类别数）。 |
| `ClassNames` | 类别名称 | `string` | "" | - | No | 类别名称定义，支持 JSON 字符串数组或英文逗号分隔列表；留空时优先采用模型目录 class_names。 |
| `MaxClassMasks` | 最大类别掩码数 | `int` | 32 | [0, 4096] | Yes | 限制单帧最多生成的按类别二值掩码图像数量（0~4096）；设为 0 时关闭逐类别掩码生成以节省内存。 |
| `ExecutionProvider` | 执行后端 | `enum` | cpu | cpu/CPU 执行后端；cuda/CUDA GPU 加速 | Yes | ONNX Runtime 推理硬件执行后端：cpu 使用处理器多线程执行，cuda 使用 NVIDIA GPU 硬件加速。 |
| `ScaleToUnitRange` | 缩放到单位区间 | `bool` | true | - | Yes | 预处理减均值除标准差前，是否先将输入像素值除以 255.0 缩放至 [0, 1] 归一化区间。 |
| `ChannelOrder` | 通道顺序 | `enum` | RGB | RGB/RGB 通道顺序；BGR/BGR 通道顺序 | Yes | 构建 NCHW 浮点输入张量时的颜色通道排列顺序（RGB 或 BGR，默认 RGB）。 |
| `Mean` | 均值 | `string` | 0,0,0 | - | Yes | 三通道归一化减均值参数，按 ChannelOrder 顺序填 3 个英文逗号分隔数值（如 0.485,0.456,0.406）。 |
| `Std` | 标准差 | `string` | 1,1,1 | - | Yes | 三通道归一化除标准差参数，按 ChannelOrder 顺序填 3 个大于 0 的逗号分隔数值（如 0.229,0.224,0.225）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待执行像素级语义分割的输入图像（支持灰度、BGR 或 BGRA 图像）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `SegmentationMap` | 分割图 | `Image` | 还原至原图尺寸的单通道类别索引图像（每个像素值为预测类别的整数索引 ID）。 |
| `ColoredMap` | 着色结果图 | `Image` | 按固定类别调色板渲染并还原至原图尺寸的伪彩色分割可视化图像。 |
| `ClassMasks` | 类别掩码 | `Any` | 按出现类别名称索引的单类别二值掩码图像（ImageWrapper）字典，受 MaxClassMasks 上限控制。 |
| `ClassCount` | 类别数量 | `Integer` | 当前分割结果画面中实际出现（像素数大于 0）的不同类别总数。 |
| `ClassMaskCount` | 类别掩码数量 | `Integer` | 本次实际生成并包含在 ClassMasks 输出字典中的单类别二值掩码数量。 |
| `OmittedClassMaskCount` | 省略类别掩码数 | `Integer` | 因达到 MaxClassMasks 数量上限而省略未生成独立二值掩码的出现类别数。 |
| `PresentClasses` | 存在类别 | `Any` | 当前画面内实际出现的所有类别名称列表（string[]）。 |
| `ResolvedModelPath` | 解析后的模型路径 | `String` | 经显式路径或模型目录解析后实际加载的本地 ONNX 分割模型文件路径。 |
| `ResolvedModelId` | 解析后的模型ID | `String` | 通过模型目录加载时解析生效的模型唯一标识 ID（直接指定路径时为空）。 |
| `ResolvedModelCatalogPath` | 解析后的模型目录路径 | `String` | 通过模型目录加载时实际读取的模型目录清单 JSON 文件路径。 |
| `ModelSource` | 模型来源 | `String` | 模型加载来源标识（explicit_path 为显式路径，model_catalog 为模型目录资产）。 |
| `ModelProvenance` | 模型来源信息 | `Any` | 包含模型来源、文件标识、目录配置及解析路径的模型溯源元数据负载。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `ModelCatalogPath` | optional; - | visible: -; hidden: - | enabled: -; disabled: ANY(ModelId is empty \|\| ModelPath is not empty) | - | model_catalog | - | `SEMANTIC_SEGMENTATION_CATALOG_REQUIRES_MODEL_ID` |
| `ModelId` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | model_resource | - | `SEMANTIC_SEGMENTATION_MODEL_SOURCE_REQUIRED` |
| `ModelPath` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | model_resource | - | `SEMANTIC_SEGMENTATION_MODEL_SOURCE_REQUIRED` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | 1, 3, 4 | Admits CV_8U, CV_16U, CV_16S, CV_32F, and CV_64F for 1, 3, and 4 channels via overflow-safe split/merge preprocessing. | EnsureThreeChannelFloat32 | Emit CV_8UC1/CV_16UC1 SegmentationMap, CV_8UC3 ColoredMap, and CV_8UC1 per-class binary ClassMasks. | Keep CV_8U scaling exact; normalize non-8U depths safely to float32 without overflow prior to Mean/Std normalization. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | Preprocessing safely converts 1/3/4-channel inputs via Cv2.Split/Merge (avoiding Cv2.CvtColor on CV_16SC3/C4 and CV_64FC3/C4) before resizing and NCHW normalization. | `Allowed` | `VerifiedSupport` | EnsureThreeChannelFloat32 | Emit CV_8UC1/CV_16UC1 SegmentationMap, CV_8UC3 ColoredMap, and CV_8UC1 per-class binary ClassMasks. | Keep CV_8U scaling exact; normalize non-8U depths safely to float32 without overflow prior to Mean/Std normalization. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | Preprocessing safely converts 1/3/4-channel inputs via Cv2.Split/Merge (avoiding Cv2.CvtColor on CV_16SC3/C4 and CV_64FC3/C4) before resizing and NCHW normalization. | `Allowed` | `VerifiedSupport` | EnsureThreeChannelFloat32 | Emit CV_8UC1/CV_16UC1 SegmentationMap, CV_8UC3 ColoredMap, and CV_8UC1 per-class binary ClassMasks. | Keep CV_8U scaling exact; normalize non-8U depths safely to float32 without overflow prior to Mean/Std normalization. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | Semantic segmentation does not admit CV_8S or CV_32S depths. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout for semantic segmentation preprocessing. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`BD5466275238D9E5D7FCC1A2DA62628551AB512C73577180A851BB6F67EC1584`
- `source:ClearVision.Product/src/ClearVision.Product.Infrastructure/Operators/OnnxModelFileVersion.cs`
- `type:ClearVision.Product.Infrastructure.AI.Runtime.ModelCatalog`
- `type:ClearVision.Product.Infrastructure.AI.Runtime.OnnxSessionProviderHelper`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.SemanticSegmentationCore`
- `type:ClearVision.Product.Infrastructure.Operators.SemanticSegmentationImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Services.GpuAvailabilityChecker`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 预处理与后处理解码 O(W_in*H_in*C + W*H*K)（C 为总类别数，K 为实际生成单类掩码数）；主体耗时取决于分割网络算力开销 |
| 典型耗时 (Typical Latency) | 512x512 轻量分割模型在 CUDA 上约 5~20 ms，CPU 上约 40~200 ms |
| 内存特征 (Memory Profile) | O(M_model + W_in*H_in*C + K*W*H)（含模型会话、输出类别张量及 K 张单类掩码图像） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 17 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：涂胶轨迹完整性、焊缝区域提取、多材质表面缺陷像素级面积测量与复杂形状区域分割。
- 适合 (Suitable)：需要将特定目标类别的二值掩码（ClassMasks）直接提取给下游 Blob 连通域或几何测量算子的组合流程。
- 不适合 (Not Suitable)：需要区分同一类别下相互粘连的独立个体实例的任务（语义分割不区分同类不同实例，需用实例分割或目标检测）。
- 不适合 (Not Suitable)：高分辨率大图直接全尺寸输入未缩放导致的显存或延迟超标场景。

## 已知限制 / Known Limitations
1. 当画面中出现的类别数超过 MaxClassMasks 上限时，超出部分的单类二值掩码将被截断省略并记录于 OmittedClassMaskCount。
2. ExecutionProvider 设为 cuda 时要求运行环境已正确部署匹配的 CUDA/cuDNN 动态库，否则会话创建将报错。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。
6. 模型推理类路径依赖模型文件、标签、运行时库和硬件后端，算法准确率不由算子元数据单独保证。
7. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-31 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
