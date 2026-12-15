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
该算子用于对一维或二维复数频谱执行频域滤波，用于保留或抑制指定频率成分。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `巴特沃斯（Butterworth）一维与二维频域滤波` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：按未移位 DFT 索引计算有符号归一化频率（二维预计算一维频率平方表求欧氏频率半径），基于对称钳位后的截止频率与阶数构建一维或二维连续巴特沃斯传递函数掩膜（低通/高通/带通/带阻），校验复频谱有限性后逐元素相乘，并以标准 fftshift 中心化与物理增益 [0, 1] 线性映射生成响应可视化图。
- 先校验必填输入：`Spectrum`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`FilterType`、`CutoffLow`、`CutoffHigh`、`Order`。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `FrequencyFilterCore.CreateFilterMask1D / CreateFilterMask2DBuffer / ShiftQuadrantsBuffer / Cv2.Merge / Cv2.Multiply / Cv2.ApplyColorMap`
- `Cv2.Merge`
- `Cv2.Multiply`
- `Cv2.ApplyColorMap`
- `Cv2.Line`
- `Cv2.PutText`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `FilterType` | 滤波器类型 | `enum` | lowpass | lowpass/低通滤波；highpass/高通滤波；bandpass/带通滤波；bandstop/带阻滤波 | Yes | 巴特沃斯频域滤波器类型（未连接 FilterType 输入端口时生效，兼容别名 low、high、band、notch）。 |
| `CutoffLow` | 低截止频率 | `double` | 0.1 | [1E-06, 0.5] | Yes | 归一化低截止频率（范围 [1e-6, 0.5]，默认 0.1），作为低通/高通截止频率或带通/带阻频带下限。 |
| `CutoffHigh` | 高截止频率 | `double` | 0.3 | [1E-06, 0.5] | Yes | 归一化高截止频率（范围 [1e-6, 0.5]，默认 0.3），仅在带通与带阻模式下与低截止频率共同定义通阻频带。 |
| `Order` | 滤波器阶数 | `int` | 2 | [1, 32] | Yes | 巴特沃斯滤波器滚降阶数（范围 [1, 32]，默认 2），低通与高通两侧统一对称应用该阶数。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Spectrum` | 输入频谱 | `Any` | Yes | 待滤波的未移位复数频谱，支持非空有限值一维 Complex[] 数组或二维双通道复数图像（CV_32FC2 / CV_64FC2 的 ImageWrapper）。 |
| `FilterType` | 滤波器类型 | `String` | No | 可选的巴特沃斯频域滤波模式输入（覆盖同名参数），支持 lowpass/low（低通）、highpass/high（高通）、bandpass/band（带通）、bandstop/notch（带阻）。 |
| `CutoffLow` | 低截止频率 | `Float` | No | 可选的归一化低截止频率输入（覆盖同名参数，默认 0.1，运行时自动钳位至 1e-6~0.5），用于低通/高通截止点或带通/带阻频带边缘。 |
| `CutoffHigh` | 高截止频率 | `Float` | No | 可选的归一化高截止频率输入（覆盖同名参数，默认 0.3，运行时自动钳位至 1e-6~0.5），在带通与带阻模式下与低截止频率共同定义通阻频带。 |
| `Order` | 滤波器阶数 | `Integer` | No | 可选的巴特沃斯滤波器阶数输入（覆盖同名参数，默认 2，运行时对称钳位至 1~32），阶数越大频率过渡带越陡峭。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `FilteredSpectrum` | 滤波后频谱 | `Any` | 乘以频率传递函数掩膜后的未移位复数频谱（一维为 Complex[]，二维为 CV_32FC2 的 ImageWrapper）。 |
| `FilterMask` | 滤波掩膜 | `Any` | 各频率点的巴特沃斯增益权重掩膜（取值 0~1，一维为 double[]，二维为单通道 CV_32FC1 的 ImageWrapper）。 |
| `Image` | 掩膜可视化图像 | `Image` | 滤波器频率传递特性预览图（CV_8UC3）：一维绘制增益曲线，二维输出标准 fftshift 中心化与 [0, 1]->[0, 255] 线性映射的 Turbo 伪彩色掩膜图。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `CutoffHigh` | metadata; - | visible: -; hidden: ANY(FilterType == lowpass \|\| FilterType == low \|\| FilterType == highpass \|\| FilterType == high) | enabled: -; disabled: ANY(FilterType == lowpass \|\| FilterType == low \|\| FilterType == highpass \|\| FilterType == high) | ANY(FilterType == lowpass \|\| FilterType == low \|\| FilterType == highpass \|\| FilterType == high) | - | - | `FREQUENCY_FILTER_CUTOFF_HIGH_ONLY_FOR_BAND_FILTERS` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`06F691B69E25B657221DD35F6F2B78BA1A364BC3991C8BC72B829720BD68C99D`
- `type:ClearVision.Product.Infrastructure.Operators.FrequencyFilterCore`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `EffectiveCutoffHigh` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `EffectiveCutoffLow` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `EffectiveOrder` | `Any` | 源码顶层输出字典初始化中可见字段。 |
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
| 典型耗时 (Typical Latency) | 二维掩膜与象限移位采用纯托管连续数组预计算并单次 Marshal.Copy 写入 Mat，百万像素频谱耗时约数毫秒至十余毫秒 |
| 内存特征 (Memory Profile) | 一维频谱 O(N)，二维频谱 O(W×H) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 4 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：配合 FFT 与 IFFT 算子滤除图像中的全局周期性背景纹理、规则网格干扰或高频传感器噪声
- 适合 (Suitable)：一维测量剖面信号的特定频段平滑（低通）、趋势去除（高通）或窄带谐波提取/抑制（带通/带阻）
- 不适合 (Not Suitable)：已做象限中心化移位（fftshift 后零频在图像中心）的外部复数频谱输入（本算子按零频在左上角的未移位布局计算频率）
- 不适合 (Not Suitable)：非径向对称的特定方向角扇形或单点定向陷波滤波（二维掩膜仅按各向同性径向频率半径衰减）

## 已知限制 / Known Limitations
1. 支持节点参数配置与同名输入端口双通道控制（连接输入端口时优先覆盖节点参数），运行时截止频率自动钳位至 [1e-6, 0.5]、阶数对称钳位至 [1, 32]
2. 二维频谱输入必须为有限数值的双通道复数图像（自动转换为 CV_32FC2），滤波后仍输出未移位频域复数数据，需串联逆傅里叶变换还原空域图像
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-15 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
