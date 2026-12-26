# 双边滤波 / BilateralFilter

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `BilateralFilterOperator` |
| 枚举值 (Enum) | `OperatorType.BilateralFilter` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `ImagePreprocessing` |
| 分类 (Category) | 图像预处理 |
| 分类顺序 (CategoryOrder) | 2 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:ImagePreprocessing`, `分类显示:图像预处理`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于边缘保留的平滑滤波。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `保边双边平滑滤波` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：通过共享空间滤波内核校验位深与通道契约，将滤波直径规范化为不小于 3 的奇数并从 MatPool 租借目标缓冲区，结合空间距离权重与像素灰阶/色彩差权重执行保边加权平均。
- 先校验必填输入：`Image`；缺失时通常返回失败结果。
- 参数解析覆盖 3 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `SpatialFilterKernel.Apply -> Cv2.BilateralFilter`
- `Cv2.BilateralFilter`
- `SpatialFilterKernel.Apply`
- `SpatialFilterKernel.TryValidateInput`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Diameter` | 直径 | `int` | 9 | [1, 25] | Yes | 滤波像素邻域直径（单位 px，范围 1~25）；运行时自动规范化为不小于 3 的奇数有效直径。 |
| `SigmaColor` | 色彩Sigma | `double` | 75 | [0.001, 255] | Yes | 值域（色彩/灰阶）高斯核标准差（范围 0.001~255，支持 [0, 1] 归一化浮点图保边），值越大允许跨越大灰阶落差进行混合，保边能力随之减弱。 |
| `SigmaSpace` | 空间Sigma | `double` | 75 | [1, 255] | Yes | 空域（像素坐标距离）高斯核标准差（单位 px，范围 1~255），控制较远邻域像素在规定直径内的平滑权重。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Image` | 图像 | `Image` | Yes | 待执行保边平滑的输入图像，仅支持 CV_8U 或 CV_32F 位深的单通道灰度图或三通道彩色图（拒绝含 NaN/Infinity 的浮点图）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Image` | 图像 | `Image` | 双边滤波去噪后的输出图像，完整保留输入图像的分辨率、通道数与数值位深。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

## 图像输入域合同 / Image Input Domain Contracts
| 输入端口 | 准入摘要 | 验证摘要 | 支持位深（摘要） | 原生位深（摘要） | 支持通道（摘要） | 输入策略 | 隐式转换 | 输出位深 | 动态范围 | 非有限值 | 默认失败码 | 版本 |
|------|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Allowed:4, Rejected:11, Unknown:0 | Verified production support is present. | CV_8U, CV_32F | CV_8U, CV_32F | 1, 3 | Bilateral shared-kernel admission matrix. | None | Preserve input depth and channel count. | Preserve native numeric domain; floating inputs containing NaN/Infinity are rejected. | RejectNaNAndInfinity | `IMAGE_DEPTH_UNSUPPORTED` | `2.1` |

### 精确运行变体 / Exact Runtime Variants
| 输入端口 | 实际模式 | 精确输入类型（非笛卡尔积） | 条件 | 准入 | 验证 | 转换 | 输出 | 动态范围 | 输入值策略 | 失败码 | 证据 |
|------|------|------|------|------|------|------|------|------|------|------|------|
| `Image` | Bilateral | CV_8UC1, CV_8UC3 | Diameter 1..25; effective diameter=max(3,2*floor(d/2)+1); border 0/1/2/4. | `Allowed` | `VerifiedSupport` | None | Preserve input depth/channels. | Preserve native numeric domain. | `Any` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Bilateral | CV_32FC1, CV_32FC3 | Diameter 1..25; effective diameter=max(3,2*floor(d/2)+1); border 0/1/2/4. | `Allowed` | `VerifiedSupport` | None | Preserve input depth/channels. | Preserve native numeric domain. | `RejectNonFinite` | `IMAGE_NONFINITE_INPUT` | `E2_EXECUTABLE_PROBE` |
| `Image` | Bilateral | CV_8UC4, CV_32FC4 | The installed bilateral path admits C1/C3 only. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_CHANNELS_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |
| `Image` | Bilateral | CV_16UC1, CV_16UC3, CV_16UC4, CV_16SC1, CV_16SC3, CV_16SC4, CV_64FC1, CV_64FC3, CV_64FC4 | The installed bilateral path admits CV_8U/CV_32F only. | `Rejected` | `VerifiedRejection` | None | No output; rejected before the native image call. | Not applicable. | `Any` | `IMAGE_DEPTH_UNSUPPORTED` | `E2_EXECUTABLE_PROBE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`30AED2E4F0920A5C0ECA049904F72F323304C9E6B2E8E566F8698C45E85872F9`
- `type:ClearVision.Product.Infrastructure.Operators.SpatialFilterCore`
- `type:ClearVision.Product.Infrastructure.Operators.SpatialFilterImageContractProvider`
- `type:ClearVision.Product.Infrastructure.Operators.SpatialFilterKernel`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `DiameterApplied` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `DiameterRequested` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `FilterMode` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `SigmaColorApplied` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `SigmaSpaceApplied` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(W×H×D²) |
| 典型耗时 (Typical Latency) | 非线性权重计算开销显著高于高斯/均值滤波，耗时随有效直径 D 平方增长 |
| 内存特征 (Memory Profile) | O(W×H×C) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 5 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：金属、塑胶等工件表面细微纹理平滑去噪且需保持边缘轮廓锐利度以供后续亚像素测量
- 适合 (Suitable)：缺陷检测前抑制平坦背景随机传感器噪声而不模糊真实划痕或台阶边缘
- 不适合 (Not Suitable)：高密度椒盐脉冲噪声去除（孤立极值点难以被值域高斯权重消除，应优先使用中值滤波）
- 不适合 (Not Suitable)：超高速节拍且大核半径的全局模糊平滑（建议改用可分离高斯滤波或均值滤波）

## 已知限制 / Known Limitations
1. 受共享滤波契约与 OpenCV 双边滤波限制，仅支持 CV_8U 与 CV_32F 位深的 1 通道或 3 通道图像（不支持 4 通道及 CV_16U/CV_64F）
2. 输入直径会被规范化为有效奇数直径 max(3, 2×floor(Diameter/2)+1)，因此设置 1 或 2 时实际按直径 3 执行
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.2.0 | 2026-12-26 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
