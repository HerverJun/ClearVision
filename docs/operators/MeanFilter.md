# 均值滤波 / MeanFilter

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `MeanFilterOperator` |
| 枚举值 (Enum) | `OperatorType.MeanFilter` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `ImagePreprocessing` |
| 分类 (Category) | 图像预处理 |
| 分类顺序 (CategoryOrder) | 2 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:ImagePreprocessing`, `分类显示:图像预处理`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于使用均值（方框）滤波平滑图像噪声。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `归一化方框均值平滑滤波` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：通过共享空间滤波内核校验图像准入契约与边界类型，保留用户配置的奇偶方形窗口尺寸 KernelSize×KernelSize，调用 OpenCV 可分离归一化方框滤波 Cv2.Blur 计算邻域算术平均值。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 2 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `SpatialFilterKernel.Apply -> Cv2.Blur`
- `OperatorBase.Get*Param(...)`
- `Cv2.Blur`
- `SpatialFilterKernel.Apply`
- `SpatialFilterKernel.TryValidate`
- `SpatialFilterKernel.TryValidateInput`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `KernelSize` | 核大小 | `int` | 5 | [1, 63] | Yes | 方形均值滤波窗口边长（单位 px，范围 1~63）；同时支持奇数和偶数尺寸，保留原始配置边长执行。 |
| `BorderType` | 边界类型 | `enum` | 4 | 0/常量填充(Constant)；1/边缘复制(Replicate)；2/镜像反射(Reflect)；3/周期环绕(Wrap)；4/默认反射(Default) | Yes | 图像边缘邻域外推填充策略（对应 OpenCV BorderTypes 整数值；当前共享内核仅允许 0/1/2/4，选择 3 会校验失败）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 输入图像 | `Image` | Yes | 待执行均值平滑的输入图像，支持 CV_8U、CV_16U、CV_16S、CV_32F 或 CV_64F 位深的 1、3 或 4 通道图像（拒绝 NaN/Infinity）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 输出图像 | `Image` | 经 K×K 邻域算术平均平滑后的输出图像，完整保留输入图像的分辨率、通道数与数值位深。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:15, Rejected:0, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | CV_8U, CV_16U, CV_16S, CV_32F, CV_64F | 1, 3, 4 | Mean shared-kernel admission matrix. | None | Preserve input depth and channel count. | Preserve native numeric domain; floating inputs containing NaN/Infinity are rejected. | RejectNaNAndInfinity | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Mean | CV_8UC1, CV_8UC3, CV_8UC4, CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4 | KernelSize 1..63; even kernels remain even; border 0/1/2/4. | `Allowed` | `VerifiedSupport` | None | Preserve input depth/channels. | Preserve native numeric domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Mean | CV_32FC1, CV_32FC3, CV_32FC4, CV_64FC1, CV_64FC3, CV_64FC4 | KernelSize 1..63; even kernels remain even; border 0/1/2/4. | `Allowed` | `VerifiedSupport` | None | Preserve input depth/channels. | Preserve native numeric domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`974DC6659953087F752809F3D33725E94C3C99A38C55E1873D1EE44008AF9E44`
- `type:ClearVision.Product.Infrastructure.Operators.SpatialFilterImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.SpatialFilterKernel`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `BorderTypeApplied` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `FilterMode` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `KernelSizeApplied` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W×H×C)（基于行列可分离滑动累加和，近似与核大小无关） |
| 典型耗时 (Typical Latency) | 得益于积分/滑动窗口优化，百万像素图像即便在较大核尺寸下耗时通常也在 1~3 毫秒以内 |
| 内存特征 (Memory Profile) | O(W×H×C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 3 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：对实时节拍要求严苛的快速均匀随机背景噪声平滑与粗略背景亮度估计
- 适合 (Suitable)：阈值分割或斑点（Blob）粗提取前快速抹平细碎高频纹理干扰
- 不适合 (Not Suitable)：需要精细保持目标边缘陡峭度与亚像素轮廓位置的精密尺寸测量（等权方框核会显著柔化边缘并可能引入方框振铃效应）
- 不适合 (Not Suitable)：孤立高亮或纯黑椒盐坏点去噪（极值会被均值扩散到整个 K×K 邻域形成灰斑，应改用中值滤波）

## 已知限制 / Known Limitations
1. 支持 CV_8U、CV_16U、CV_16S、CV_32F、CV_64F 位深的 1/3/4 通道图像（拒绝 NaN/Infinity），但偶数核不会自动转为奇数核
2. BorderType 虽在选项中列出 3（Wrap），但共享内核 SpatialFilterKernel.TryValidate 仅允许 0、1、2、4，配置为 3 时会校验失败
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-16 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
