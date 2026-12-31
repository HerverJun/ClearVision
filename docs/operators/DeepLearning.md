# 深度学习 / DeepLearning

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `DeepLearningOperator` |
| 枚举值 (Enum) | `OperatorType.DeepLearning` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `AiInference` |
| 分类 (Category) | AI推理 |
| 分类顺序 (CategoryOrder) | 9 |
| 版本 (Version) | `1.2.0` |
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
该算子用于统一 ONNX 深度学习推理入口，支持目标检测、图像分类和语义分割；默认保持历史 YOLO 目标检测行为。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `统一多任务 ONNX 深度学习推理引擎（YOLO 目标检测 / 图像分类 / 语义分割）` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含模型或推理资源解析逻辑，核心结果取决于模型文件、标签配置、阈值和运行时推理环境。

## 实现策略 / Implementation Strategy
- 核心实现策略：支持直接指定 ONNX 模型路径（ModelPath）或通过模型目录清单（ModelCatalogPath + ModelId）双模式解析模型资产；内置带引用计数租约与文件指纹热更新检测的 LRU 会话缓存（默认缓存 3 个模型）与有界张量缓冲池；按 TaskType（或可靠 Auto 推断）分发至目标检测（支持 YOLOv5/v6/v8/v11 的 RawYolo 候选框解码+内部 NMS 与 EndToEndNms 直出格式）、图像分类或语义分割管线，并严格校验标签来源契约。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 27 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `Microsoft.ML.OnnxRuntime.InferenceSession + OpenCvSharp Letterbox/归一化预处理 + YOLO 解码与内部 NMS / Top-K Softmax / 像素级语义分割`
- `Cv2.Resize`
- `Cv2.Merge`
- `Cv2.Split`
- `Cv2.MinMaxLoc`
- `Cv2.GetTextSize`
- `Cv2.Line`
- `Cv2.PutText`
- `File.Exists`
- `Path.GetFullPath`
- `Path.GetDirectoryName`
- `Path.Combine`
- `OnnxSessionProviderHelper.CreateSession`
- `InferenceSession`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `TaskType` | 任务类型 | `enum` | ObjectDetection | ObjectDetection/目标检测；ImageClassification/图像分类；SemanticSegmentation/语义分割；Auto/可靠自动识别 | Yes | 默认 ObjectDetection 保持旧流程；Auto 仅在模型目录类型或输出形状能唯一判定时生效。 |
| `ModelPath` | 模型路径 | `file` | "" | - | Yes | 本地 ONNX 模型文件（.onnx）路径；与 ModelId 二选一配置，直接指定模型权重文件。 |
| `Confidence` | 置信度阈值 | `double` | 0.5 | [0, 1] | Yes | 目标检测候选框过滤的最低置信度阈值（0.0~1.0，默认 0.5），低于该分数的预测框将被丢弃。 |
| `ModelVersion` | YOLO版本 | `enum` | Auto | Auto/自动检测；YOLOv5/YOLOv5 模型；YOLOv6/YOLOv6 模型；YOLOv8/YOLOv8 模型；YOLOv11/YOLOv11 模型 | Yes | YOLO 目标检测模型的架构版本：Auto 根据输出张量维度自动适配 YOLOv5/v6/v8/v11 解码逻辑。 |
| `InputSize` | 输入尺寸 | `int` | 640 | [320, 1280] | Yes | 目标检测 Letterbox 等比缩放填充的目标正方形边长（单位：px，范围 320~1280，常用 640）。 |
| `UseGpu` | 使用GPU | `bool` | true | - | Yes | 当 ExecutionProvider 设为 Auto 时是否优先尝试启用 CUDA GPU 硬件加速（不可用时安全回退 CPU）。 |
| `GpuDeviceId` | GPU设备ID | `int` | 0 | [0, 15] | Yes | 多显卡主机上启用 CUDA 推理时绑定的目标 GPU 设备索引号（0~15，默认 0 号显卡）。 |
| `TargetClasses` | 目标类别 | `string` | "" | - | Yes | 检测目标类别（逗号分隔，如 person,car），为空则检测所有类别 |
| `LabelsPath` | 标签文件路径 | `file` | "" | - | Yes | 无 ONNX metadata names 时的后备标签文件路径（每行一个标签）；模型包含 metadata names 时忽略此项。为空时查找模型目录 labels.txt，仍不可用则执行失败。 |
| `EnableInternalNms` | 启用内部NMS | `bool` | true | - | Yes | 仅用于 RawYolo 输出的后处理开关；OutputFormat=EndToEndNms 时信任 ONNX 模型内部候选框抑制/NMS，平台侧不再额外拆出 BoxNms。 |
| `NmsIouThreshold` | NMS IoU阈值 | `double` | 0.45 | [0, 1] | Yes | 内部 NMS 与预览 NMS 使用的 IoU 阈值。 |
| `OutputFormat` | 输出格式 | `enum` | Auto | Auto/自动识别；RawYolo/原始 YOLO；EndToEndNms/端到端 NMS | Yes | Auto 自动识别；RawYolo 表示原始 YOLO 输出；EndToEndNms 表示模型已输出 NMS 后的 [x1,y1,x2,y2,score,class] 检测结果。 |
| `DetectionMode` | 检测模式 | `enum` | Defect | Defect/缺陷检测；Object/目标检测 | Yes | 缺陷检测：检出目标视为缺陷(NG)；目标检测：检出目标视为正常(OK) |
| `TopK` | 分类 Top-K | `int` | 5 | [1, 100] | Yes | 图像分类任务输出的最高置信度候选类别数量上限（1~100，默认输出前 5 类）。 |
| `ClassificationInputSize` | 分类输入尺寸 | `string` | Auto | - | Yes | Auto 使用模型目录或 ONNX 静态输入尺寸；也可填写 Width,Height。 |
| `ClassificationScoreMode` | 分类分数模式 | `enum` | Auto | Auto/自动识别 logits/概率；Logits/执行 Softmax；Probabilities/概率直出 | Yes | 图像分类输出分数归一化方式：Auto 自动识别原始 logits 并做 Softmax，或直接透传已归一化概率。 |
| `ClassNames` | 类别名称 | `string` | "" | - | Yes | JSON 数组或逗号分隔；ONNX metadata names 和模型目录 class_names 优先。 |
| `SegmentationInputSize` | 分割输入尺寸 | `string` | Auto | - | Yes | Auto 使用模型目录或 ONNX 静态输入尺寸；也可填写 Width,Height。 |
| `NumClasses` | 分割类别数 | `int` | 21 | [2, 4096] | Yes | 语义分割任务配置的模型类别总数（2~4096，默认 21；模型目录含类别数定义且保持默认值时优先用目录值）。 |
| `MaxClassMasks` | 最大类别掩码数 | `int` | 32 | [0, 4096] | Yes | 语义分割单帧最多生成的按类别独立二值掩码图像数量（0~4096，设为 0 则不生成独立类别掩码）。 |
| `ExecutionProvider` | 执行后端 | `enum` | Auto | Auto/跟随 UseGpu；CPU/仅使用 CPU；CUDA/CUDA 优先并允许 CPU 回退 | Yes | ONNX Runtime 执行硬件后端：Auto 跟随 UseGpu 开关，CPU 强制纯处理器运行，CUDA 优先显卡并在缺失时回退。 |
| `ScaleToUnitRange` | 缩放到 0-1 | `bool` | true | - | Yes | 图像分类与语义分割预处理时是否先将 8 位像素值除以 255.0 归一化至 [0, 1] 浮点区间。 |
| `ChannelOrder` | 通道顺序 | `enum` | RGB | RGB/RGB 通道顺序；BGR/BGR 通道顺序 | Yes | 图像分类与语义分割送入 ONNX 输入张量的三通道颜色排列顺序（RGB 或 BGR，默认 RGB）。 |
| `Mean` | 归一化均值 | `string` | 0,0,0 | - | Yes | 图像分类与语义分割各通道减均值参数，按当前 ChannelOrder 顺序以英文逗号分隔 3 个浮点数（如 0.485,0.456,0.406）。 |
| `Std` | 归一化标准差 | `string` | 1,1,1 | - | Yes | 图像分类与语义分割各通道除标准差参数，以英文逗号分隔 3 个正浮点数（如 0.229,0.224,0.225）。 |
| `ModelId` | 模型ID | `string` | "" | - | Yes | 从模型目录（ModelCatalog）中按唯一标识符绑定 ONNX 模型资产的 ID（与 ModelPath 二选一互斥）。 |
| `ModelCatalogPath` | 模型目录路径 | `file` | "" | - | Yes | 自定义模型目录 JSON 清单文件路径；配合 ModelId 使用，留空时查找系统默认模型目录。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待执行深度学习推理的输入图像（支持单通道灰度、BGR 或 BGRA 图像，内部自动转换通道与尺寸）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 结果图像 | `Image` | 绘制了检测边界框、分类标签置信度或语义分割伪彩色叠加层的可视化结果图像。 |
| `OriginalImage` | 原始图像 | `Image` | 未经任何标注绘制的原始输入图像透传副本，便于下游算子在原图上裁剪 ROI 或做二次测量。 |
| `DetectionList` | 检测列表 | `DetectionList` | 目标检测任务检出的全部候选结果列表（DetectionResult 集合，含边界框坐标、类别名、类别索引与置信度）。 |
| `Defects` | 缺陷列表 | `DetectionList` | DetectionMode=Defect（缺陷检测模式）下输出的检出缺陷目标列表。 |
| `DefectCount` | 缺陷数量 | `Integer` | DetectionMode=Defect（缺陷检测模式）下检出的缺陷总数量。 |
| `Objects` | 目标列表 | `DetectionList` | DetectionMode=Object（常规目标检测模式）下输出的检出目标列表。 |
| `ObjectCount` | 目标数量 | `Integer` | DetectionMode=Object（常规目标检测模式）下检出的目标总数量。 |
| `TaskType` | 实际任务类型 | `String` | 本次推理最终解析并实际执行的任务类型（ObjectDetection、ImageClassification 或 SemanticSegmentation）。 |
| `RequestedTaskType` | 请求任务类型 | `String` | 算子参数面板上用户原始配置的请求任务类型字符串（含 Auto）。 |
| `TaskResolutionSource` | 任务识别来源 | `String` | 当请求任务类型为 Auto 时，决定最终任务类型的判定依据来源（如显式参数、模型目录类型或输出张量形状）。 |
| `TaskResolutionEvidence` | 任务识别依据 | `String` | 任务类型自动识别的具体证据描述（如匹配到的目录模型类型或 ONNX 输出维度特征）。 |
| `StatusCode` | 状态码 | `String` | 深度学习算子业务执行状态码（如 OK 表示推理正常完成）。 |
| `StatusMessage` | 状态信息 | `String` | 深度学习推理结果摘要或业务状态说明文本。 |
| `TopClassLabel` | 最高类别 | `String` | 图像分类任务下得分排名第一的预测类别名称。 |
| `TopClassConfidence` | 最高类别置信度 | `Float` | 图像分类任务下最高预测类别的置信度分数（0.0~1.0）。 |
| `ClassificationTopK` | 分类 Top-K | `Any` | 图像分类任务下按得分降序排列的前 Top-K 个候选类别及其分数明细列表。 |
| `ClassificationResult` | 分类结果 | `Any` | 图像分类任务的完整结构化结果对象（包含最高类别、Top-K 列表、分数模式与标签契约信息）。 |
| `SegmentationMap` | 分割类别图 | `Image` | 语义分割任务下还原至原图尺寸的单通道类别索引图像（每个像素值为对应类别 ID）。 |
| `ColoredMap` | 分割可视化 | `Image` | 语义分割任务下按调色板着色的伪彩色分割可视化图像。 |
| `ClassMasks` | 类别掩码 | `Any` | 语义分割任务下按类别名称索引的单类别二值掩码图像字典（受 MaxClassMasks 数量上限控制）。 |
| `ClassCount` | 分割类别数 | `Integer` | 语义分割结果中在当前画面内实际出现（至少包含 1 个像素）的类别数量。 |
| `ClassMaskCount` | 类别掩码数 | `Integer` | 本次语义分割实际生成并放入 ClassMasks 字典中的单类别掩码图像数量。 |
| `OmittedClassMaskCount` | 未输出类别掩码数 | `Integer` | 因超出 MaxClassMasks 上限而省略未生成独立二值掩码的出现类别数量。 |
| `PresentClasses` | 出现类别 | `Any` | 语义分割画面中实际出现的类别摘要列表（含类别 ID、类别名、像素占比等统计）。 |
| `ResolvedModelPath` | 解析后的模型路径 | `String` | 经直接路径或模型目录解析后实际加载的本地 ONNX 模型文件完整路径。 |
| `ResolvedModelId` | 解析后的模型ID | `String` | 通过模型目录模式加载时解析生效的模型唯一标识 ID（直接路径模式下为空）。 |
| `ResolvedModelCatalogPath` | 解析后的模型目录路径 | `String` | 通过模型目录模式加载时实际使用的模型目录清单 JSON 文件路径。 |
| `ModelSource` | 模型来源 | `String` | 模型解析来源标识（如 explicit_path 表示直接路径，model_catalog 表示模型目录资产）。 |
| `ModelProvenance` | 模型来源信息 | `Any` | 记录模型来源、文件哈希/时间戳、目录条目元数据及标签解析契约的模型溯源对象。 |
| `PostprocessDiagnostics` | 后处理诊断 | `Any` | 目标检测/分类/分割后处理诊断详情（含输出张量维度、NMS 前后框数、分数变换模式等统计）。 |
| `OutputFormat` | 实际输出格式 | `String` | 目标检测任务实际识别或应用的模型输出张量格式（RawYolo 或 EndToEndNms）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `ChannelOrder` | metadata; - | visible: -; hidden: ALL(TaskType == ObjectDetection) | enabled: -; disabled: ALL(TaskType == ObjectDetection) | ALL(TaskType == ObjectDetection) | - | - | `DEEP_LEARNING_PREPROCESS_ONLY_FOR_CLASSIFICATION_OR_SEGMENTATION` |
| `ClassNames` | optional; - | visible: -; hidden: ALL(TaskType == ObjectDetection) | enabled: -; disabled: ALL(TaskType == ObjectDetection) | ALL(TaskType == ObjectDetection) | - | - | `DEEP_LEARNING_CLASS_NAMES_FOR_CLASSIFICATION_OR_SEGMENTATION` |
| `ClassificationInputSize` | metadata; - | visible: -; hidden: ANY(TaskType == ObjectDetection \|\| TaskType == SemanticSegmentation) | enabled: -; disabled: ANY(TaskType == ObjectDetection \|\| TaskType == SemanticSegmentation) | ANY(TaskType == ObjectDetection \|\| TaskType == SemanticSegmentation) | - | - | `DEEP_LEARNING_INPUT_SIZE_ONLY_FOR_CLASSIFICATION` |
| `ClassificationScoreMode` | metadata; - | visible: -; hidden: ANY(TaskType == ObjectDetection \|\| TaskType == SemanticSegmentation) | enabled: -; disabled: ANY(TaskType == ObjectDetection \|\| TaskType == SemanticSegmentation) | ANY(TaskType == ObjectDetection \|\| TaskType == SemanticSegmentation) | - | - | `DEEP_LEARNING_SCORE_MODE_ONLY_FOR_CLASSIFICATION` |
| `Confidence` | metadata; - | visible: -; hidden: ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation) | enabled: -; disabled: ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation) | ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation) | - | - | `DEEP_LEARNING_CONFIDENCE_ONLY_FOR_DETECTION` |
| `DetectionMode` | metadata; - | visible: -; hidden: ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation) | enabled: -; disabled: ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation) | ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation) | - | - | `DEEP_LEARNING_DETECTION_MODE_ONLY_FOR_DETECTION` |
| `EnableInternalNms` | metadata; - | visible: -; hidden: ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation) | enabled: -; disabled: ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation \|\| OutputFormat == EndToEndNms) | ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation) | - | - | `DEEP_LEARNING_MODEL_OWNS_END_TO_END_NMS` |
| `ExecutionProvider` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `DEEP_LEARNING_EXECUTION_PROVIDER` |
| `GpuDeviceId` | metadata; - | visible: -; hidden: - | enabled: -; disabled: ALL(ExecutionProvider == CPU) | - | - | - | `DEEP_LEARNING_GPU_DEVICE_DISABLED_WITHOUT_GPU` |
| `InputSize` | metadata; - | visible: -; hidden: ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation) | enabled: -; disabled: ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation) | ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation) | - | - | `DEEP_LEARNING_DETECTION_INPUT_SIZE_ONLY_FOR_DETECTION` |
| `LabelsPath` | optional; - | visible: -; hidden: ALL(TaskType == SemanticSegmentation) | enabled: -; disabled: ALL(TaskType == SemanticSegmentation) | ALL(TaskType == SemanticSegmentation) | model_labels | - | `DEEP_LEARNING_LABELS_FOR_DETECTION_OR_CLASSIFICATION` |
| `MaxClassMasks` | metadata; - | visible: -; hidden: ANY(TaskType == ObjectDetection \|\| TaskType == ImageClassification) | enabled: -; disabled: ANY(TaskType == ObjectDetection \|\| TaskType == ImageClassification) | ANY(TaskType == ObjectDetection \|\| TaskType == ImageClassification) | - | - | `DEEP_LEARNING_CLASS_MASKS_ONLY_FOR_SEGMENTATION` |
| `Mean` | metadata; - | visible: -; hidden: ALL(TaskType == ObjectDetection) | enabled: -; disabled: ALL(TaskType == ObjectDetection) | ALL(TaskType == ObjectDetection) | - | - | `DEEP_LEARNING_PREPROCESS_ONLY_FOR_CLASSIFICATION_OR_SEGMENTATION` |
| `ModelCatalogPath` | optional; - | visible: -; hidden: - | enabled: -; disabled: ANY(ModelId is empty \|\| ModelPath is not empty) | - | model_catalog | - | `DEEP_LEARNING_CATALOG_REQUIRES_MODEL_ID` |
| `ModelId` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | model_resource | - | `DEEP_LEARNING_MODEL_SOURCE_REQUIRED` |
| `ModelPath` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | model_resource | - | `DEEP_LEARNING_MODEL_SOURCE_REQUIRED` |
| `ModelVersion` | metadata; - | visible: -; hidden: ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation) | enabled: -; disabled: ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation) | ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation) | - | - | `DEEP_LEARNING_YOLO_VERSION_ONLY_FOR_DETECTION` |
| `NmsIouThreshold` | metadata; ALL(OutputFormat == RawYolo && EnableInternalNms == true); ANY(TaskType == ObjectDetection \|\| TaskType == Auto) | visible: -; hidden: ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation \|\| OutputFormat == EndToEndNms \|\| EnableInternalNms == false) | enabled: -; disabled: ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation \|\| OutputFormat == EndToEndNms \|\| EnableInternalNms == false) | ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation \|\| OutputFormat == EndToEndNms \|\| EnableInternalNms == false) | - | - | `DEEP_LEARNING_NMS_THRESHOLD_ACTIVE_FOR_INTERNAL_NMS` |
| `NumClasses` | metadata; - | visible: -; hidden: ANY(TaskType == ObjectDetection \|\| TaskType == ImageClassification) | enabled: -; disabled: ANY(TaskType == ObjectDetection \|\| TaskType == ImageClassification) | ANY(TaskType == ObjectDetection \|\| TaskType == ImageClassification) | - | - | `DEEP_LEARNING_CLASS_COUNT_ONLY_FOR_SEGMENTATION` |
| `OutputFormat` | metadata; - | visible: -; hidden: ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation) | enabled: -; disabled: ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation) | ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation) | - | - | `DEEP_LEARNING_OUTPUT_FORMAT_ONLY_FOR_DETECTION` |
| `ScaleToUnitRange` | metadata; - | visible: -; hidden: ALL(TaskType == ObjectDetection) | enabled: -; disabled: ALL(TaskType == ObjectDetection) | ALL(TaskType == ObjectDetection) | - | - | `DEEP_LEARNING_PREPROCESS_ONLY_FOR_CLASSIFICATION_OR_SEGMENTATION` |
| `SegmentationInputSize` | metadata; - | visible: -; hidden: ANY(TaskType == ObjectDetection \|\| TaskType == ImageClassification) | enabled: -; disabled: ANY(TaskType == ObjectDetection \|\| TaskType == ImageClassification) | ANY(TaskType == ObjectDetection \|\| TaskType == ImageClassification) | - | - | `DEEP_LEARNING_INPUT_SIZE_ONLY_FOR_SEGMENTATION` |
| `Std` | metadata; - | visible: -; hidden: ALL(TaskType == ObjectDetection) | enabled: -; disabled: ALL(TaskType == ObjectDetection) | ALL(TaskType == ObjectDetection) | - | - | `DEEP_LEARNING_PREPROCESS_ONLY_FOR_CLASSIFICATION_OR_SEGMENTATION` |
| `TargetClasses` | optional; - | visible: -; hidden: ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation) | enabled: -; disabled: ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation) | ANY(TaskType == ImageClassification \|\| TaskType == SemanticSegmentation) | - | - | `DEEP_LEARNING_TARGET_CLASSES_ONLY_FOR_DETECTION` |
| `TaskType` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `DEEP_LEARNING_TASK_TYPE` |
| `TopK` | metadata; - | visible: -; hidden: ANY(TaskType == ObjectDetection \|\| TaskType == SemanticSegmentation) | enabled: -; disabled: ANY(TaskType == ObjectDetection \|\| TaskType == SemanticSegmentation) | ANY(TaskType == ObjectDetection \|\| TaskType == SemanticSegmentation) | - | - | `DEEP_LEARNING_TOP_K_ONLY_FOR_CLASSIFICATION` |
| `UseGpu` | metadata; - | visible: -; hidden: - | enabled: -; disabled: ANY(ExecutionProvider == CPU \|\| ExecutionProvider == CUDA) | - | - | - | `DEEP_LEARNING_USE_GPU_ONLY_FOR_AUTO_PROVIDER` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U | 1, 3, 4 | Admits CV_8U, CV_16U, CV_16S, CV_32F and CV_64F for 1, 3 and 4 channels; rejects CV_8S, CV_32S and 2-channel layouts. | ConvertTo8BitBgr | Tensor input normalized to float32 3-channel layout; visualization output CV_8UC3. | CV_8U preserves exact values; CV_16U/CV_16S/CV_32F/CV_64F undergo overflow-safe conversion to 8-bit BGR. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | Admitted 1/3/4-channel images are depth-safely converted to 8-bit BGR tensors and visualization canvases without unsupported CvtColor depth paths. | `Allowed` | `VerifiedSupport` | ConvertTo8BitBgr | Tensor input normalized to [1,3,H,W] or [1,H,W,3] float32; visualization output CV_8UC3. | CV_8U preserves exact byte values; CV_16U scales by 1/256; CV_16S maps dynamically to [0,255]; CV_32F/CV_64F preserve [0,1]/[0,255]/[0,65535] domains and reject non-finite values. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | Admitted 1/3/4-channel images are depth-safely converted to 8-bit BGR tensors and visualization canvases without unsupported CvtColor depth paths. | `Allowed` | `VerifiedSupport` | ConvertTo8BitBgr | Tensor input normalized to [1,3,H,W] or [1,H,W,3] float32; visualization output CV_8UC3. | CV_8U preserves exact byte values; CV_16U scales by 1/256; CV_16S maps dynamically to [0,255]; CV_32F/CV_64F preserve [0,1]/[0,255]/[0,65535] domains and reject non-finite values. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4 | Deep learning preprocessing does not admit CV_8S or CV_32S depths. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8UC2, CV_16UC2, CV_16SC2, CV_32FC2, CV_64FC2 | Unsupported 2-channel image layout for deep learning tensor preprocessing. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| `ClassCount` | ALL(TaskType == SemanticSegmentation) | `DEEP_LEARNING_SEGMENTATION_OUTPUT` |
| `ClassMaskCount` | ALL(TaskType == SemanticSegmentation) | `DEEP_LEARNING_SEGMENTATION_OUTPUT` |
| `ClassMasks` | ALL(TaskType == SemanticSegmentation) | `DEEP_LEARNING_SEGMENTATION_OUTPUT` |
| `ClassificationResult` | ALL(TaskType == ImageClassification) | `DEEP_LEARNING_CLASSIFICATION_OUTPUT` |
| `ClassificationTopK` | ALL(TaskType == ImageClassification) | `DEEP_LEARNING_CLASSIFICATION_OUTPUT` |
| `ColoredMap` | ALL(TaskType == SemanticSegmentation) | `DEEP_LEARNING_SEGMENTATION_OUTPUT` |
| `DefectCount` | ALL(TaskType == ObjectDetection && DetectionMode == Defect) | `DEEP_LEARNING_DEFECT_OUTPUT` |
| `Defects` | ALL(TaskType == ObjectDetection && DetectionMode == Defect) | `DEEP_LEARNING_DEFECT_OUTPUT` |
| `DetectionList` | ALL(TaskType == ObjectDetection) | `DEEP_LEARNING_DETECTION_OUTPUT` |
| `ObjectCount` | ALL(TaskType == ObjectDetection && DetectionMode == Object) | `DEEP_LEARNING_OBJECT_OUTPUT` |
| `Objects` | ALL(TaskType == ObjectDetection && DetectionMode == Object) | `DEEP_LEARNING_OBJECT_OUTPUT` |
| `OmittedClassMaskCount` | ALL(TaskType == SemanticSegmentation) | `DEEP_LEARNING_SEGMENTATION_OUTPUT` |
| `PresentClasses` | ALL(TaskType == SemanticSegmentation) | `DEEP_LEARNING_SEGMENTATION_OUTPUT` |
| `SegmentationMap` | ALL(TaskType == SemanticSegmentation) | `DEEP_LEARNING_SEGMENTATION_OUTPUT` |
| `TopClassConfidence` | ALL(TaskType == ImageClassification) | `DEEP_LEARNING_CLASSIFICATION_OUTPUT` |
| `TopClassLabel` | ALL(TaskType == ImageClassification) | `DEEP_LEARNING_CLASSIFICATION_OUTPUT` |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`B2C94833EE9D7FF8E5BA13B9FDEBE6E49E50D6C5D4582C4A85F1838CAAB62540`
- `source:ClearVision.Product/src/ClearVision.Product.Infrastructure/Operators/OnnxModelFileVersion.cs`
- `type:ClearVision.Product.Infrastructure.AI.Runtime.OnnxSessionProviderHelper`
- `type:ClearVision.Product.Infrastructure.Operators.DeepLearningCore`
- `type:ClearVision.Product.Infrastructure.Operators.DeepLearningImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.DeepLearningTaskResolver`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.SemanticSegmentationOperator`
- `type:ClearVision.Product.Infrastructure.Services.DeepLearningLabelResolver`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `InputHeight` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `InputLayout` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `InputSizeSource` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `InputWidth` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `LabelSource` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `OutputName` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `OutputShape` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `ResolvedScoreMode` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 预处理与后处理 O(W*H + C*log C)（C 为候选框或类别数）；核心耗时取决于 ONNX 计算图 FLOPs |
| 典型耗时 (Typical Latency) | 视模型规模与硬件后端而定：640x640 轻量 YOLO 在 CUDA GPU 上约 3~12 ms，CPU 4 线程约 25~120 ms |
| 内存特征 (Memory Profile) | O(M_model + W_in*H_in*3)（受 LRU 模型会话缓存上限与默认 256MB 张量池上限约束） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 37 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：基于 YOLOv5/v6/v8/v11 ONNX 模型的工业表面缺陷定位（Defect 模式）或零部件存在性/计数检测（Object 模式）。
- 适合 (Suitable)：统一使用标准化模型目录（ModelCatalog）管理分类、检测与分割多任务视觉推理节点。
- 不适合 (Not Suitable)：无任何缺陷样本且未训练监督模型的冷启动无监督异常检测（请改用 AnomalyDetection）。
- 不适合 (Not Suitable)：未导出为标准 ONNX 算子图或依赖自定义非标 C++ 插件算子的专有框架权重文件。

## 已知限制 / Known Limitations
1. TaskType 设为 Auto 时仅在模型目录元数据或输出张量形状可无歧义唯一判定任务时才放行，否则报错要求显式指定。
2. 目标检测与图像分类要求必须能从 ONNX metadata names、模型目录、LabelsPath/ClassNames 或同目录 labels.txt 解析出有效类别标签，禁止静默退回无意义占位标签。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。
6. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。
7. 模型推理类路径依赖模型文件、标签、运行时库和硬件后端，算法准确率不由算子元数据单独保证。
8. 源码包含状态缓存或实例级状态，长流程运行时需要关注状态清理、并发调用和实例复用边界。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.2.0 | 2026-12-31 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
