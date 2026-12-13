# 图像加法 / ImageAdd

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ImageAddOperator` |
| 枚举值 (Enum) | `OperatorType.ImageAdd` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `ImagePreprocessing` |
| 分类 (Category) | 图像预处理 |
| 分类顺序 (CategoryOrder) | 2 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:ImagePreprocessing`, `分类显示:图像预处理`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于两幅图像叠加/合并。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `双图像对齐与线性加权叠加` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：以 Image1 为基准尺寸、通道与位深，自动将 Image2 转换对齐通道（1/3/4 通道互转）与位深，按 SizeMismatchPolicy 执行缩放、报错、左上角重叠区裁剪或带偏移锚点粘贴后，调用 Cv2.AddWeighted 计算饱和线性加权和。
- 先校验必填输入：`Image1`、`Image2`；缺失时通常返回失败结果。
- 参数解析覆盖 6 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `Cv2.CvtColor / Mat.ConvertTo / Cv2.Resize / Cv2.AddWeighted`
- `OperatorBase.Get*Param(...)`
- `Cv2.CvtColor`
- `Cv2.Resize`
- `Cv2.AddWeighted`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Scale1` | 图像1权重 | `double` | 1 | [0, 10] | Yes | 第一幅图像（Image1）的线性乘性权重系数（范围 0~10.0，1.0 表示原强度叠加）。 |
| `Scale2` | 图像2权重 | `double` | 1 | [0, 10] | Yes | 第二幅图像（Image2）对齐后的线性乘性权重系数（范围 0~10.0，1.0 表示原强度叠加）。 |
| `Offset` | 亮度偏移 | `double` | 0 | [-255, 255] | Yes | 两幅图像加权求和后附加的全局标量亮度偏置值（范围 -255~255）。 |
| `SizeMismatchPolicy` | 尺寸不一致策略 | `enum` | Resize | Resize/缩放对齐；Fail/严格报错；Crop/重叠区裁剪；AnchorPaste/锚点偏移粘贴 | Yes | 两图宽高不一致时的对齐策略：Resize 缩放图像2至图像1尺寸，Fail 直接报错，Crop 取左上重叠区，AnchorPaste 按偏移粘贴。 |
| `OffsetX` | 图像2偏移X | `int` | 0 | [-100000, 100000] | Yes | 尺寸不一致且策略为 AnchorPaste 时，图像2相对于图像1左上角原点的水平 X 偏移量（单位 px，正值向右）。 |
| `OffsetY` | 图像2偏移Y | `int` | 0 | [-100000, 100000] | Yes | 尺寸不一致且策略为 AnchorPaste 时，图像2相对于图像1左上角原点的垂直 Y 偏移量（单位 px，正值向下）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image1` | 图像1 | `Image` | Yes | 作为输出画布尺寸、通道数（1/3/4）与数值位深基准的第一幅输入图像。 |
| `Image2` | 图像2 | `Image` | Yes | 待与图像1叠加的第二幅输入图像，通道数（1/3/4）或位深不一致时会自动向图像1对齐。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 合成图像 | `Image` | 按 dst = saturate(Image1×Scale1 + Image2×Scale2 + Offset) 计算得到的合成图像，尺寸与类型同图像1。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image1` | Allowed:3, Rejected:0, Unknown:25 | Legacy 8U compatibility allowance — unverified | CV_8U | CV_8U | 1, 3, 4 | Legacy 8U compatibility allowance — unverified. Higher-depth and undeclared combinations remain Unknown and fail closed. | None | Operator-specific legacy output policy; no Stage 2 depth widening. | 8-bit native numeric domain; no implicit MinMax conversion. | NotApplicableFor8U | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |
| `Image2` | Allowed:3, Rejected:0, Unknown:25 | Legacy 8U compatibility allowance — unverified | CV_8U | CV_8U | 1, 3, 4 | Legacy 8U compatibility allowance — unverified. Higher-depth and undeclared combinations remain Unknown and fail closed. | None | Operator-specific legacy output policy; no Stage 2 depth widening. | 8-bit native numeric domain; no implicit MinMax conversion. | NotApplicableFor8U | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image1` | Default | CV_8UC1, CV_8UC3, CV_8UC4 | Legacy 8U execution path retained for compatibility; no per-operator E2 evidence. | `Allowed` | `LegacyCompatibilityAllowance` | None | Operator-specific legacy output policy; no Stage 2 depth widening. | 8-bit legacy numeric domain. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E0_SOURCE_AUDIT` |
| `Image1` | Default | CV_8UC2, CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16UC1, CV_16UC2, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_32FC1, CV_32FC2, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | No operator-specific executable evidence is registered. | `Unknown` | `Unknown` | None | Operator-specific legacy output policy; no Stage 2 depth widening. | Undefined until verified. | `Any` | `IMAGE_CONTRACT_UNKNOWN` | `Unknown` |
| `Image2` | Default | CV_8UC1, CV_8UC3, CV_8UC4 | Legacy 8U execution path retained for compatibility; no per-operator E2 evidence. | `Allowed` | `LegacyCompatibilityAllowance` | None | Operator-specific legacy output policy; no Stage 2 depth widening. | 8-bit legacy numeric domain. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E0_SOURCE_AUDIT` |
| `Image2` | Default | CV_8UC2, CV_8SC1, CV_8SC2, CV_8SC3, CV_8SC4, CV_16UC1, CV_16UC2, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC2, CV_16SC3, CV_16SC4, CV_32SC1, CV_32SC2, CV_32SC3, CV_32SC4, CV_32FC1, CV_32FC2, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC2, CV_64FC3, CV_64FC4 | No operator-specific executable evidence is registered. | `Unknown` | `Unknown` | None | Operator-specific legacy output policy; no Stage 2 depth widening. | Undefined until verified. | `Any` | `IMAGE_CONTRACT_UNKNOWN` | `Unknown` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`C70F883A50D9A62615B13C1F33E92BBA11076C61DF03234D41BC7CDD0F06413A`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `PolicyMessage` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W_1×H_1×C_1) |
| 典型耗时 (Typical Latency) | 常规百万像素图像叠加耗时约 1~4 毫秒（若触发跨尺寸 Resize 或位深/通道转换则略增） |
| 内存特征 (Memory Profile) | O(W_1×H_1×C_1) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 4 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：多光源或多曝光采集图像的线性亮度补偿叠加与特征增强合并
- 适合 (Suitable)：将局部掩膜、标记图层或辅助纹理按指定偏移坐标（AnchorPaste）叠加至基准画布
- 不适合 (Not Suitable)：需要保留超出位深上限溢出的无饱和高精度累积（整数位深下 AddWeighted 会做饱和截断，如 8U 截断至 255）
- 不适合 (Not Suitable)：存在未配准几何旋转或视差的双相机图像直接叠加（会产生重影，需先做几何变换或拼接配准）

## 已知限制 / Known Limitations
1. 输出图像的分辨率、通道数与位深始终以 Image1 为基准；尺寸相同时忽略偏移量直接叠加（仅尺寸不同且选 AnchorPaste 时应用 OffsetX/OffsetY）
2. 通道自动对齐仅支持 1、3、4 通道之间的转换，双通道（如复数频谱）与其他通道数混用会返回失败
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
