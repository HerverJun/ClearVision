# CLAHE增强 / ClaheEnhancement

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ClaheEnhancementOperator` |
| 枚举值 (Enum) | `OperatorType.ClaheEnhancement` |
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
该算子用于使用自适应直方图均衡提升局部对比度，适合低对比或光照不均的图像。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `限制对比度自适应直方图均衡化（CLAHE）` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：将图像划分为 TileWidth×TileHeight 局部网格，在指定颜色空间的亮度通道（Lab-L、HSV-V、YCrCb-Y）、灰度图或全通道上对局部直方图做 ClipLimit 限幅裁剪与重分布，再经双线性插值消除网格块边界。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 5 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `Cv2.CreateCLAHE / CLAHE.Apply / Cv2.CvtColor / Cv2.Split / Cv2.Merge`
- `OperatorBase.Get*Param(...)`
- `Cv2.CreateCLAHE`
- `Cv2.CvtColor`
- `Cv2.Split`
- `Cv2.Merge`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ClipLimit` | 裁剪限制 | `double` | 2 | [0, 40] | Yes | 局部直方图对比度放大限幅阈值（范围 0~40），用于截断过高直方图峰值以抑制平坦区域噪声过度放大。 |
| `TileWidth` | 网格宽度 | `int` | 8 | [2, 64] | Yes | 水平方向划分的局部上下文网格列数（范围 2~64），决定单个均衡化子块的水平尺寸。 |
| `TileHeight` | 网格高度 | `int` | 8 | [2, 64] | Yes | 垂直方向划分的局部上下文网格行数（范围 2~64），决定单个均衡化子块的垂直尺寸。 |
| `ColorSpace` | 颜色空间 | `enum` | Lab | Lab/Lab - L通道；HSV/HSV - V通道；Gray/灰度；All/所有通道 | Yes | Channel 设为 Auto 时彩色图像的转换空间：Lab/HSV 仅增强亮度分量以保持色调，Gray 转灰度增强，All 逐通道增强。 |
| `Channel` | 目标通道 | `enum` | Auto | Auto/自动；L/L通道；V/V通道；Y/Y通道；All/所有通道 | Yes | 指定均衡化处理分支：Auto 遵循颜色空间参数，L/V/Y 分别强制在 Lab/HSV/YCrCb 亮度通道处理，All 对 BGR 全通道独立处理。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 图像 | `Image` | Yes | 待增强局部对比度的输入图像，支持 CV_8U 或 CV_16U 位深的单通道灰度图或三通道 BGR 彩色图。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 增强图像 | `Image` | 完成局部自适应对比度增强后的输出图像；除 Gray 模式输出单通道灰度图外，其余模式保持原通道数。 |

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
- 组合指纹 (Generation Fingerprint)：`25507FEAB2EF4678D2D654485659E3FF47A0980014DCABAAB235981F213AEDD0`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `ResolvedChannel` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `ResolvedColorSpace` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `TileSize` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W×H×C) |
| 典型耗时 (Typical Latency) | 百万像素级单通道或亮度通道增强通常在数毫秒内完成，彩色图含色彩空间往返转换开销 |
| 内存特征 (Memory Profile) | O(W×H×C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 2 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：背光不均、反光或阴影遮挡场景下的工件表面低对比度划痕、字符与纹理细节增强
- 适合 (Suitable)：内窥或暗场照明图像的局部动态范围拉伸且避免全局直方图均衡导致的过曝噪声
- 不适合 (Not Suitable)：依赖绝对灰度值进行光度立体或辐射定标测量的定量灰度分析任务
- 不适合 (Not Suitable)：大面积纯色极低信噪比背景（ClipLimit 偏大时仍会将传感器底噪放大为伪纹理）

## 已知限制 / Known Limitations
1. 底层 OpenCV CLAHE 仅支持 8 位无符号（CV_8U）和 16 位无符号（CV_16U）图像，不支持浮点型 Mat
2. 当彩色图像选择 ColorSpace=Gray（且 Channel=Auto）时，输出将转换为单通道灰度图像而非三通道彩色图像
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
