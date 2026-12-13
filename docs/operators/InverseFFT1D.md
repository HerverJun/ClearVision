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
该算子用于对一维复数频谱执行逆 FFT；二维复数频谱输入执行逆 DFT 并重建图像信号。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `一维信号与二维图像逆离散傅里叶变换（IDFT）` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：接收一维 Complex[] 或二维双通道复数频谱（自动转换为 CV_32FC2），以 DftFlags.Inverse | Scale | ComplexOutput 执行带尺度归一化的逆 DFT，分离出重建实部信号与虚部残差，并生成波形折线图或 Bone 伪彩预览图。
- 先校验必填输入：`Spectrum`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`OutputSize`。
- 当前元数据未声明参数，执行逻辑主要由输入数据和源码默认策略决定。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `Cv2.Dft(Inverse | Scale | ComplexOutput) / Cv2.Split / Cv2.Normalize / Cv2.ApplyColorMap`
- `Cv2.Dft`
- `Cv2.Split`
- `Cv2.Normalize`
- `Cv2.ApplyColorMap`
- `Cv2.Line`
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
| `Spectrum` | 输入频谱 | `Any` | Yes | 待逆变换的未移位复数频谱，支持一维 Complex[] 数组或二维双通道复数图像（CV_32FC2 的 ImageWrapper）。 |
| `OutputSize` | 目标输出长度 | `Integer` | No | 可选的一维信号截断点数（大于 0 时取前 min(OutputSize, Length) 点做逆变换）；设为 0 或输入二维图像频谱时保持原始尺寸。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Signal` | 重建信号 | `Any` | 逆变换重建的主实数信号（与 Real 实部一致）：一维输入输出 double[] 数组，二维频谱输入输出单通道 CV_32FC1 的 ImageWrapper。 |
| `Real` | 实部数据 | `Any` | 逆傅里叶变换结果的实部分量：一维为 double[] 数组，二维为单通道浮点 CV_32FC1 的 ImageWrapper。 |
| `Imaginary` | 虚部数据 | `Any` | 逆傅里叶变换结果的虚部分量（对称实信号频谱重建后通常接近于零）：一维为 double[] 数组，二维为 CV_32FC1 的 ImageWrapper。 |
| `Image` | 重建可视化图像 | `Image` | 重建实部信号的可视化预览图（CV_8UC3）：一维绘制绿色时域波形图，二维输出 MinMax 归一化后的 Bone 伪彩色图。 |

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
- 组合指纹 (Generation Fingerprint)：`8A50B3E8F7DA9B586FB285CBB6ED171A1582D7525DE3C5DC42EF1ACADC7D950F`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `ProcessingTimeMs` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `SignalLength` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 一维频谱 O(N log N)，二维频谱 O(W×H×log(W×H)) |
| 典型耗时 (Typical Latency) | 取决于频谱点数或二维尺寸的素因子分解特性，常规 1024×1024 二维复数频谱逆变换约数毫秒至十余毫秒 |
| 内存特征 (Memory Profile) | 一维频谱 O(N)，二维频谱 O(W×H) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：未发现同名算子测试入口，建议补充关键路径和边界输入验证。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 3 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：紧接在 FFT 与频域滤波算子之后，将滤除周期条纹或高频干扰后的复数频谱还原为空域灰度图像或一维时域信号
- 适合 (Suitable)：频域相位相关或合成复数频谱的空域实部与虚部分量验证重建
- 不适合 (Not Suitable)：仅输入单通道幅度谱（无相位或非双通道复数结构）直接重建原图（缺少虚部构成的复数双通道会导致校验失败）
- 不适合 (Not Suitable)：经过外部中心化移位（fftshift）却未逆移位（ifftshift）的复数频谱直接重建（会导致重建空域相位棋盘格翻转）

## 已知限制 / Known Limitations
1. Image 主图像端口输出的是经 0~255 归一化并套用 Bone 伪彩映射的三通道可视化预览图（CV_8UC3）；如需精确重建浮点图像请读取 Signal 或 Real 端口（CV_32FC1）
2. OutputSize 端口仅对一维 Complex[] 频谱生效且仅支持截断（取 min(OutputSize, Length)），不对一维补零也不改变二维频谱输出尺寸
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
