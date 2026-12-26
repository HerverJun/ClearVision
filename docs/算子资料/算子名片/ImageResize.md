# 图像缩放 / ImageResize

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ImageResizeOperator` |
| 枚举值 (Enum) | `OperatorType.ImageResize` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `ImagePreprocessing` |
| 分类 (Category) | 图像预处理 |
| 分类顺序 (CategoryOrder) | 2 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:ImagePreprocessing`, `分类显示:图像预处理`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于按指定目标像素宽高或等比例缩放因子重采样调整图像分辨率。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `二维图像多插值核尺寸缩放重采样` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：根据 UseScale 开关选择按统一比例因子（ScaleFactor）或显式目标宽高（Width×Height）计算并校验输出尺寸，并按所选插值核（最近邻、双线性、双三次、像素区域关系或 Lanczos4）调用 Cv2.Resize 完成保位深保通道空间重采样，对浮点输入与输出执行有限值门禁。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 5 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `ImageResizeCore / Cv2.Resize`
- `Cv2.Resize`
- `Cv2.CheckRange`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Width` | 目标宽度 | `int` | 640 | [1, 8192] | Yes | 当 UseScale 为 false 时输出图像的目标像素宽度（单位 px，范围 1~8192）。 |
| `Height` | 目标高度 | `int` | 480 | [1, 8192] | Yes | 当 UseScale 为 false 时输出图像的目标像素高度（单位 px，范围 1~8192）。 |
| `ScaleFactor` | 缩放比例 | `double` | 1 | [0.01, 10] | Yes | 当 UseScale 为 true 时同时作用于宽和高的等比例缩放倍率（范围 0.01~10.0，1.0 为原尺寸）。 |
| `Interpolation` | 插值方法 | `enum` | Linear | Nearest/最近邻；Linear/双线性；Cubic/三次；Area/区域；Lanczos4 | Yes | 像素重采样插值核：Nearest 适合掩膜，Linear 兼顾速度与质量，Cubic 放大更锐利，Area 适合大幅缩小抗混叠，Lanczos4 适合高质量重采样。 |
| `UseScale` | 使用比例 | `bool` | false | - | Yes | 尺寸指定方式开关：true 时忽略目标宽高并按 ScaleFactor 等比缩放，false 时直接缩放到 Width×Height。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 图像 | `Image` | Yes | 待调整空间分辨率的源图像，支持单通道灰度或多通道彩色及常见整数/浮点位深。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 图像 | `Image` | 重采样缩放后的输出图像，保持与输入图像一致的通道数与数值位深。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `Height` | metadata; - | visible: -; hidden: ALL(UseScale == true) | enabled: -; disabled: ALL(UseScale == true) | ALL(UseScale == true) | - | - | `RESIZE_DIMENSIONS_ONLY_WHEN_USE_SCALE_FALSE` |
| `ScaleFactor` | metadata; - | visible: -; hidden: ALL(UseScale != true) | enabled: -; disabled: ALL(UseScale != true) | ALL(UseScale != true) | - | - | `RESIZE_SCALE_ONLY_WHEN_USE_SCALE_TRUE` |
| `Width` | metadata; - | visible: -; hidden: ALL(UseScale == true) | enabled: -; disabled: ALL(UseScale == true) | ALL(UseScale == true) | - | - | `RESIZE_DIMENSIONS_ONLY_WHEN_USE_SCALE_FALSE` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:13, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | 1, 3, 4 | Admits native OpenCvSharp Cv2.Resize depths (CV_8U, CV_16U, CV_16S, CV_32F, CV_64F) for 1, 3, and 4 channels. | None | Preserve admitted input depth and channel count. | Preserve admitted source numeric domain without implicit depth scaling; reject non-finite floating inputs and overshoot outputs. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC2, CV_8SC2, CV_16UC2, CV_16SC2, CV_32SC2, CV_32FC2, CV_64FC2 | Cv2.Resize contract rejects 2-channel images; only 1, 3, or 4 channels are admitted. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8SC1, CV_8SC3, CV_8SC4, CV_32SC1, CV_32SC3, CV_32SC4 | Cv2.Resize contract rejects CV_8S and CV_32S depths. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | Cv2.Resize natively resamples 1/3/4-channel images across 8U, 16U, 16S, 32F, and 64F while preserving depth and channel count. | `Allowed` | `VerifiedSupport` | None | Preserve admitted input depth and channel count. | Preserve admitted source numeric domain without implicit depth scaling; floating outputs are checked for finite values after resampling. | `Any` | `IMAGE_RESIZE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Default | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | Cv2.Resize natively resamples 1/3/4-channel images across 8U, 16U, 16S, 32F, and 64F while preserving depth and channel count. | `Allowed` | `VerifiedSupport` | None | Preserve admitted input depth and channel count. | Preserve admitted source numeric domain without implicit depth scaling; floating outputs are checked for finite values after resampling. | `RejectNonFinite` | `IMAGE_RESIZE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`7DCBC5ADFA9A2D9114B9262029163B6319E373CB3DA130AD6EA1362C79AC0CED`
- `type:ClearVision.Product.Infrastructure.Operators.ImageContractVariantFactory`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.ImageResizeCore`
- `type:ClearVision.Product.Infrastructure.Operators.ImageResizeImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W_out×H_out×C×K_interp) |
| 典型耗时 (Typical Latency) | 耗时主要由目标分辨率与插值阶数决定，百万像素双线性缩放通常在 1~2 毫秒以内（Cubic/Lanczos4 略慢，Nearest 最快） |
| 内存特征 (Memory Profile) | O(W_out×H_out×C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 9 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：高分辨率工业相机图像在下发粗定位、全局搜索或深度学习模型推理前的降采样加速（缩小推荐 Area 插值）
- 适合 (Suitable)：低分辨率局部特征图放大显示或跨相机分辨率统一对齐（二值掩膜推荐 Nearest 插值以避免产生中间灰阶）
- 不适合 (Not Suitable)：需要亚像素级物理尺寸定标测量却在测量前执行了大幅降采样（高频边缘位置精度会因重采样受损）
- 不适合 (Not Suitable)：按固定目标宽高模式（UseScale=false）强行拉伸非同长宽比图像用于几何圆度或角度测量（会引入各向异性几何变形）

## 已知限制 / Known Limitations
1. 固定尺寸模式下目标宽高上限为 8192×8192；比例缩放模式下受单边 32768px 与总像素 268435456 上限保护且缩放后宽高必须至少为 1px
2. 对二值掩膜或类别标签图若使用默认的 Linear 或 Cubic 插值会在边缘产生插值过渡伪值，需手动切换为 Nearest
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-26 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
