# 信号/图像傅里叶变换（FFT） / FFT1D

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `FFT1DOperator` |
| 枚举值 (Enum) | `OperatorType.FFT1D` |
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
该算子用于对一维数值信号执行 FFT；图像输入执行完整二维 DFT，并输出复数频谱、幅度和相位。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `一维信号与二维图像离散傅里叶变换（DFT）` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：自动识别输入类型并严格校验非空与有限数值：一维有限数值数组封装为连续复数缓冲调用 Cv2.Dft；图像输入（支持 1/3/4 通道与 8U/16U/32F/64F）统一转为单通道 CV_32FC1 灰度后执行二维复数 DFT，分离实部与虚部计算幅度谱、相位谱，并以标准 fftshift 中心化与抗塌缩对数拉伸生成伪彩预览图。
- 先校验必填输入：`Input`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Axis`。
- 当前元数据未声明参数，执行逻辑主要由输入数据和源码默认策略决定。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `FFT1DCore / OperatorImageDepthHelper.EnsureSingleChannelGray / Cv2.Dft / Cv2.Magnitude / Cv2.Phase / Cv2.ApplyColorMap`
- `Cv2.Dft`
- `Cv2.Magnitude`
- `Cv2.Phase`
- `Cv2.ApplyColorMap`
- `Cv2.Split`
- `Cv2.Line`
- `Cv2.Circle`
- `Cv2.PutText`
- `OperatorImageDepthHelper.EnsureSingleChannelGray`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| - | - | - | - | - | - | - |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Input` | 输入信号或图像 | `Any` | Yes | 待变换的时域一维数组（double[]、float[] 或 int[]）或空域图像（多通道图像会自动转为单通道 CV_32FC1 灰度计算）。 |
| `Axis` | 变换轴 | `Integer` | No | 历史兼容保留的变换轴输入端口；当前运行时自动按输入数据类型分派一维或完整二维 DFT，不消费该轴索引。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Spectrum` | 复数频谱 | `Any` | 未中心化移位（零频位于索引 0 或左上角）的复数频谱：一维输入输出 Complex[] 数组，图像输入输出 CV_32FC2 的 ImageWrapper。 |
| `Magnitude` | 幅度谱 | `Any` | 未对数压缩的线性频谱幅度：一维输入输出 double[] 数组，图像输入输出单通道 CV_32FC1 的 ImageWrapper。 |
| `Phase` | 相位谱 | `Any` | 频谱相位角分布（弧度制）：一维输入输出 double[] 数组，图像输入输出单通道 CV_32FC1 的 ImageWrapper。 |
| `Image` | 频谱可视化图像 | `Image` | 频谱预览图像（CV_8UC3）：一维信号绘制幅度与相位曲线图，二维图像输出中心化移位与对数归一化后的 Jet 伪彩色幅度谱图。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| - | - | - | - | - | - | - | - |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`90AB0FE4AE0AC0198BEE976E4323E036F9D848CEC5417DD91511BB64A6D039EA`
- `type:ClearVision.Product.Infrastructure.Operators.FFT1DCore`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorImageDepthHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `IsShifted` | `Boolean` | 源码顶层输出字典初始化中可见字段。 |
| `ProcessingTimeMs` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `TransformKind` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 一维信号 O(N log N)，二维图像 O(W×H×log(W×H)) |
| 典型耗时 (Typical Latency) | 二维象限移位与对数归一化采用纯托管连续缓冲与 Marshal.Copy 批处理，常规 1024×1024 图像约数毫秒至十余毫秒 |
| 内存特征 (Memory Profile) | 一维信号 O(N)，二维图像 O(W×H) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：织物、晶圆、显示屏或印刷网点等周期性背景纹理的频域特征提取与频域陷波/带阻滤波前置变换
- 适合 (Suitable)：一维灰度剖面信号或传感器采样序列的主频成分与相位分析
- 不适合 (Not Suitable)：需要逐颜色通道保留独立色彩频谱的多通道彩色频域重建（图像输入会统一转为单通道灰度）
- 不适合 (Not Suitable)：非平稳瞬态局部突变信号的时频联合定位（仅提供全局频谱，不具备短时傅里叶或小波的局部空间分辨率）

## 已知限制 / Known Limitations
1. 输出的复数频谱 Spectrum 未做象限中心化移位（IsShifted=false，零频在左上角），仅可视化预览图做了标准 fftshift 中心化对数拉伸
2. Axis 输入端口仅为历史配置兼容保留，当前图像输入固定执行完整二维 DFT 而不按单轴逐行/逐列变换
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-16 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
