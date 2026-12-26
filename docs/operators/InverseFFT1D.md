# 信号/图像逆傅里叶变换（IFFT） / InverseFFT1D

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `InverseFFT1DOperator` |
| 枚举值 (Enum) | `OperatorType.InverseFFT1D` |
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
该算子用于对一维复数频谱执行逆 FFT；二维复数频谱输入执行逆 DFT 并重建图像信号。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `一维信号与二维图像逆离散傅里叶变换（IDFT）` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：前置严格校验 OutputSize 与复数频谱非空及全量有限性：一维 Complex[] 序列以双精度连续交错缓冲（CV_64FC2）调用 Cv2.Dft(Inverse | Scale | ComplexOutput) 并以包络降采样与抗抖动坐标规划绘制时域波形图；二维复数图像（严格限定双通道浮点 CV_32FC2 / CV_64FC2）执行带尺度归一化的二维逆 DFT，分离出 CV_32FC1 实部与虚部，并以抗常值直流塌缩的线性归一化生成 Bone 伪彩预览图。
- 先校验必填输入：`Spectrum`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`OutputSize`。
- 当前元数据未声明参数，执行逻辑主要由输入数据和源码默认策略决定。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `InverseFFT1DCore / Cv2.Dft(Inverse | Scale | ComplexOutput) / Cv2.Split / Cv2.ApplyColorMap`
- `Cv2.Dft`
- `Cv2.Split`
- `Cv2.ApplyColorMap`
- `Cv2.Line`
- `Cv2.Circle`
- `Cv2.PutText`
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
| `Spectrum` | 输入频谱 | `Any` | Yes | 待逆变换的未移位有限值复数频谱，支持一维 Complex[] 序列或二维双通道浮点复数图像（CV_32FC2 / CV_64FC2 的 ImageWrapper）。 |
| `OutputSize` | 目标输出长度 | `Integer` | No | 可选的一维信号正整数截断点数（传入 > 0 时取前 min(OutputSize, Length) 点执行逆变换；未连接或为 null 时保持原始频谱尺寸）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Signal` | 重建信号 | `Any` | 逆变换重建的主实数信号（与 Real 实部数值一致）：一维输入输出 double[] 数组，二维频谱输入输出单通道 CV_32FC1 的 ImageWrapper。 |
| `Real` | 实部数据 | `Any` | 逆傅里叶变换结果的实部分量：一维为独立 double[] 数组，二维为单通道浮点 CV_32FC1 的 ImageWrapper。 |
| `Imaginary` | 虚部数据 | `Any` | 逆傅里叶变换结果的虚部分量（共轭对称实信号频谱重建后接近于零）：一维为 double[] 数组，二维为 CV_32FC1 的 ImageWrapper。 |
| `Image` | 重建可视化图像 | `Image` | 重建实部信号的可视化预览图（CV_8UC3）：一维绘制绿色时域波形图，二维输出抗常值塌缩归一化后的 Bone 伪彩色图。 |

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
- 组合指纹 (Generation Fingerprint)：`AC064F61513CF0DBB4B3CC5CFBE5292016CF056DB1CE10D4D0A387EA481D5937`
- `type:ClearVision.Product.Infrastructure.Operators.InverseFFT1DCore`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `ProcessingTimeMs` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `SignalLength` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `TransformKind` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 一维频谱 O(N log N)，二维频谱 O(W×H×log(W×H)) |
| 典型耗时 (Typical Latency) | 连续内存 Marshal.Copy 批处理消除逐点 P/Invoke，常规 1024 点一维逆变换小于 1 毫秒，1024×1024 二维复数频谱约数毫秒至十余毫秒 |
| 内存特征 (Memory Profile) | 一维频谱 O(N)，二维频谱 O(W×H) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 10 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：紧接在 FFT 与频域滤波算子之后，将滤除周期条纹或高频干扰后的未移位复数频谱还原为空域灰度图像或一维时域信号
- 适合 (Suitable)：频域相位相关或合成复数频谱的空域实部与虚部分量高精度验证重建
- 不适合 (Not Suitable)：仅输入单通道幅度谱或普通三通道空域图像直接重建原图（非双通道浮点复数结构会被前置校验明确拒绝）
- 不适合 (Not Suitable)：经过外部中心化移位（fftshift）却未逆移位（ifftshift）的复数频谱直接输入（会导致重建空域相位棋盘格翻转）

## 已知限制 / Known Limitations
1. Image 主图像端口输出的是经 0~255 归一化（对常值正直流图像保留真实灰度级不塌缩为全黑）并套用 Bone 伪彩映射的三通道预览图（CV_8UC3）；如需精确重建浮点数值请读取 Signal 或 Real 端口（一维为 double[]，二维为 CV_32FC1）
2. OutputSize 端口传入时须为正整数（> 0），仅对一维复数频谱执行截断（取 min(OutputSize, Length)），未传入或为 null 时保持原始频谱尺寸，不对一维补零也不改变二维频谱输出尺寸
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
