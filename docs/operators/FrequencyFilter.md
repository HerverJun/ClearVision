# 频域滤波 / FrequencyFilter

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `FrequencyFilterOperator` |
| 枚举值 (Enum) | `OperatorType.FrequencyFilter` |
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
该算子用于对一维或二维复数频谱执行频域滤波，用于保留或抑制指定频率成分。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `巴特沃斯（Butterworth）一维与二维频域滤波` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：按未移位 DFT 索引计算有符号归一化频率（二维取欧氏频率半径），基于钳位后的截止频率与阶数构建一维或二维巴特沃斯传递函数掩膜（低通/高通/带通/带阻），再与输入复数频谱实部和虚部逐元素相乘并生成响应可视化图。
- 先校验必填输入：`Spectrum`、`FilterType`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`CutoffLow`、`CutoffHigh`、`Order`。
- 当前元数据未声明参数，执行逻辑主要由输入数据和源码默认策略决定。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `CreateFilterMask1D / CreateFilterMask2D / Cv2.Merge / Cv2.Multiply / Cv2.ApplyColorMap`
- `Cv2.Merge`
- `Cv2.Multiply`
- `Cv2.ApplyColorMap`
- `Cv2.Normalize`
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
| `Spectrum` | 输入频谱 | `Any` | Yes | 待滤波的未移位复数频谱，支持一维 Complex[] 数组或二维双通道复数图像（CV_32FC2 的 ImageWrapper）。 |
| `FilterType` | 滤波器类型 | `String` | Yes | 巴特沃斯频域滤波模式字符串，支持 lowpass/low（低通）、highpass/high（高通）、bandpass/band（带通）、bandstop/notch（带阻）。 |
| `CutoffLow` | 低截止频率 | `Float` | No | 归一化低截止频率（默认 0.1，自动钳位至 1e-6~0.5），用于低通/高通的截止点或带通/带阻的频带下限。 |
| `CutoffHigh` | 高截止频率 | `Float` | No | 归一化高截止频率（默认 0.3，自动钳位至 1e-6~0.5），仅在带通与带阻模式下与低截止频率共同定义通阻频带。 |
| `Order` | 滤波器阶数 | `Integer` | No | 巴特沃斯滤波器阶数（默认 2，小于 1 时按 1 处理），阶数越大频率过渡带越陡峭。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `FilteredSpectrum` | 滤波后频谱 | `Any` | 乘以频率传递函数掩膜后的未移位复数频谱（一维为 Complex[]，二维为 CV_32FC2 的 ImageWrapper）。 |
| `FilterMask` | 滤波掩膜 | `Any` | 各频率点的巴特沃斯增益权重掩膜（取值 0~1，一维为 double[]，二维为单通道 CV_32FC1 的 ImageWrapper）。 |
| `Image` | 掩膜可视化图像 | `Image` | 滤波器频率传递特性预览图（CV_8UC3）：一维绘制增益曲线，二维输出中心化移位后的 Turbo 伪彩色掩膜图。 |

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
- 组合指纹 (Generation Fingerprint)：`8B7C28FD80E56E29E0E1D51C42B5DBD24051CD57458A1B45BF5ABEA87C5B2D39`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `EffectiveCutoffHigh` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `EffectiveCutoffLow` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `IsShifted` | `Boolean` | 源码顶层输出字典初始化中可见字段。 |
| `ProcessingTimeMs` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `SpectrumKind` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `WasClamped` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 一维频谱 O(N)，二维频谱 O(W×H) |
| 典型耗时 (Typical Latency) | 二维掩膜采用托管逐像素频率公式求值与象限移位可视化，百万像素频谱耗时约十余至数十毫秒 |
| 内存特征 (Memory Profile) | 一维频谱 O(N)，二维频谱 O(W×H) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：未发现同名算子测试入口，建议补充关键路径和边界输入验证。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 4 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：配合 FFT 与 IFFT 算子滤除图像中的全局周期性背景纹理、规则网格干扰或高频传感器噪声
- 适合 (Suitable)：一维测量剖面信号的特定频段平滑（低通）、趋势去除（高通）或窄带谐波提取/抑制（带通/带阻）
- 不适合 (Not Suitable)：已做象限中心化移位（fftshift 后零频在图像中心）的外部复数频谱输入（本算子按零频在左上角的未移位布局计算频率）
- 不适合 (Not Suitable)：非径向对称的特定方向角扇形或单点定向陷波滤波（二维掩膜仅按各向同性径向频率半径衰减）

## 已知限制 / Known Limitations
1. 该算子通过输入端口而非静态 OperatorParam 接收滤波类型、截止频率和阶数，截止频率会自动钳位在 [1e-6, 0.5] 归一化区间
2. 二维频谱输入必须为双通道复数图像（自动转换或克隆为 CV_32FC2），滤波后仍输出频域复数数据，需串联逆傅里叶变换还原空域图像
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
