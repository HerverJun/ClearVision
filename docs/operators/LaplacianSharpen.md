# 拉普拉斯锐化 / LaplacianSharpen

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `LaplacianSharpenOperator` |
| 枚举值 (Enum) | `OperatorType.LaplacianSharpen` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `ImagePreprocessing` |
| 分类 (Category) | 图像预处理 |
| 分类顺序 (CategoryOrder) | 2 |
| 版本 (Version) | `1.0.3` |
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
该算子用于在浮点域保留拉普拉斯响应符号，并按 dst = src - strength × laplacian 锐化。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `有符号浮点拉普拉斯二阶导数图像锐化` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：前置严格校验参数与 CV_32F 输入有限性，在 CV_64F 连续双精度浮点域提取无整数二次量化损失的精确亮度（Y = 0.114*B + 0.587*G + 0.299*R）并计算保留正负符号的拉普拉斯二阶微分响应（三通道彩色图将有符号亮度二阶导等量广播回 BGR 三通道），按 dst = src - SharpenStrength × Scale × laplacian 线性叠加后经有限性门禁饱和转换回输入原始位深。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 3 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `LaplacianSharpenCore.TryParseParameters / Cv2.CheckRange / Cv2.Split / Cv2.Laplacian / Cv2.AddWeighted / Mat.ConvertTo`
- `Cv2.CheckRange`
- `Cv2.Split`
- `Cv2.Laplacian`
- `Cv2.AddWeighted`
- `Cv2.Merge`
- `Cv2.ScaleAdd`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `KernelSize` | 核大小 | `int` | 3 | [1, 7] | Yes | 范围 1-7；偶数按兼容规则向上规范化为下一奇数，并在输出元数据返回实际值。 |
| `Scale` | 缩放因子 | `double` | 1 | [0.1, 10] | Yes | 缩放有符号 Laplacian 响应。 |
| `SharpenStrength` | 锐化强度 | `double` | 1 | [0, 5] | Yes | 公式 dst = src - SharpenStrength × laplacian；0 为严格恒等。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 图像 | `Image` | Yes | 待边缘增强锐化的输入图像，支持 CV_8U、CV_16U 或 CV_32F 位深的 1 通道灰度图或 3 通道 BGR 彩色图像。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 锐化图像 | `Image` | 叠加有符号拉普拉斯二阶导修正并饱和转换回原始位深与通道数的锐化输出图像。 |
| `KernelSize` | 实际核大小 | `Integer` | 经奇偶规范化后实际参与拉普拉斯卷积计算的奇数核尺寸（1、3、5 或 7）。 |
| `Scale` | 实际拉普拉斯缩放 | `Float` | 本次拉普拉斯算子实际应用的二阶导数响应缩放系数。 |
| `SharpenStrength` | 实际锐化强度 | `Float` | 本次锐化叠加公式中实际生效的锐化权重强度（0 表示恒等直通）。 |
| `OutputMatType` | 输出 Mat 类型 | `String` | 输出锐化图像的 OpenCV MatType 字符串（如 CV_8UC1、CV_16UC3、CV_32FC1 等，与输入一致）。 |
| `ColorPolicy` | 彩色图策略 | `String` | 实际执行的通道锐化策略标识：单通道返回 SingleChannel，三通道返回 LuminanceBroadcast（亮度响应广播）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `KernelSize` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `LAPLACIAN_KERNEL_SIZE` |
| `Scale` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `LAPLACIAN_SCALE` |
| `SharpenStrength` | metadata; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `LAPLACIAN_SHARPEN_STRENGTH` |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:6, Rejected:2, Unknown:0 | Verified production support is present. | CV_8U, CV_16U, CV_32F | CV_8U, CV_16U, CV_32F | 1, 3 | Stage 1 native-value Laplacian sharpening contract. | Color -> Gray for derivative computation; result is restored in the source numeric domain. | Preserve source depth and channel count. | No MinMax conversion; native-domain Laplacian response. | RejectNaNAndInfinityForFloatingVariants | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Default | CV_8UC1, CV_16UC1 | Stage 1 native-value Laplacian sharpening path. | `Allowed` | `VerifiedSupport` | Color -> Gray for derivative computation; restore result in source domain. | Preserve source depth and channel count. | No MinMax conversion; native-domain Laplacian response. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE1_REGRESSION` |
| `Image` | Default | CV_32FC1 | Stage 1 native-value Laplacian sharpening path. | `Allowed` | `VerifiedSupport` | Color -> Gray for derivative computation; restore result in source domain. | Preserve source depth and channel count. | No MinMax conversion; native-domain Laplacian response. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE1_REGRESSION` |
| `Image` | Default | CV_8UC3, CV_16UC3 | Stage 1 native-value Laplacian sharpening path. | `Allowed` | `VerifiedConversion` | Color -> Gray for derivative computation; restore result in source domain. | Preserve source depth and channel count. | No MinMax conversion; native-domain Laplacian response. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE1_REGRESSION` |
| `Image` | Default | CV_32FC3 | Stage 1 native-value Laplacian sharpening path. | `Allowed` | `VerifiedConversion` | Color -> Gray for derivative computation; restore result in source domain. | Preserve source depth and channel count. | No MinMax conversion; native-domain Laplacian response. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_STAGE1_REGRESSION` |
| `Image` | Default | CV_64FC1, CV_64FC3 | The Stage 1 Laplacian contract intentionally excludes CV_64F. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_STAGE1_REGRESSION` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| `ColorPolicy` | - | `LAPLACIAN_SHARPEN_OUTPUT` |
| `Image` | - | `LAPLACIAN_SHARPEN_OUTPUT` |
| `KernelSize` | - | `LAPLACIAN_SHARPEN_OUTPUT` |
| `OutputMatType` | - | `LAPLACIAN_SHARPEN_OUTPUT` |
| `Scale` | - | `LAPLACIAN_SHARPEN_OUTPUT` |
| `SharpenStrength` | - | `LAPLACIAN_SHARPEN_OUTPUT` |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`57F6F23FF54E9BCC3A0B45C975CBC529447A5C63CB4034F150292A60F4CD01FD`
- `type:ClearVision.Product.Infrastructure.Operators.ImageInputRuntimeContractEvaluator`
- `type:ClearVision.Product.Infrastructure.Operators.LaplacianSharpenCore`
- `type:ClearVision.Product.Infrastructure.Operators.LaplacianSharpenImageContractProvider`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W×H×K²) |
| 典型耗时 (Typical Latency) | 百万像素图像在 3×3 或 5×5 核尺寸下浮点拉普拉斯锐化耗时约 2~5 毫秒（SharpenStrength=0 时经输入有限性校验后直接克隆原图） |
| 内存特征 (Memory Profile) | O(W×H×C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 8 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：轻微离焦模糊的条码边缘、刻印字符、PCB 走线或精密零件轮廓的边缘陡峭度增强
- 适合 (Suitable)：彩色工业图像在不引入独立通道伪彩边缘（色边）与整数灰度二次量化阶梯噪声前提下的亮度细节锐化
- 不适合 (Not Suitable)：未经平滑预处理的高传感器噪声或强颗粒背景图像直接大幅锐化（二阶微分会急剧放大高频噪点）
- 不适合 (Not Suitable)：四通道（BGRA）或双精度浮点（CV_64F）图像输入（当前准入校验会直接拒绝）

## 已知限制 / Known Limitations
1. 仅支持 1 通道或 3 通道且位深为 CV_8U、CV_16U 或 CV_32F 的输入图像
2. 彩色图像固定采用连续浮点亮度通道拉普拉斯响应向 BGR 等量广播（LuminanceBroadcast），对等亮度纯色度跳变边界不产生锐化响应
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.3 | 2026-12-18 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
