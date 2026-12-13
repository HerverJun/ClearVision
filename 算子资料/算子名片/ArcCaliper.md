# 圆弧卡尺 / ArcCaliper

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ArcCaliperOperator` |
| 枚举值 (Enum) | `OperatorType.ArcCaliper` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `Measurement` |
| 分类 (Category) | 测量 |
| 分类顺序 (CategoryOrder) | 7 |
| 版本 (Version) | `1.0.1` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:Measurement`, `分类显示:测量`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于沿圆弧路径检测边缘，支持亚像素精度。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `径向条带剖面圆弧边缘亚像素扫描` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：按 1° 固定角度步长沿给定圆弧生成径向法线扫描线（半长 ±6 px、条带平均厚度 5 px、采样数 33），调用 IndustrialCaliperKernel 提取径向灰度剖面并做高斯平滑与极性感知边缘检测，选取最强响应插值还原为图像亚像素坐标。
- 先校验必填输入：`Image`、`CenterX`、`CenterY`、`Radius`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`StartAngle`、`EndAngle`、`Transition`。
- 当前元数据未声明参数，执行逻辑主要由输入数据和源码默认策略决定。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `圆弧角度采样 -> IndustrialCaliperKernel.SampleBandProfile -> EstimateEdgeThreshold -> DetectEdges -> InterpolatePosition, Cv2.CvtColor/Ellipse`
- `Cv2.CvtColor`
- `Cv2.Ellipse`
- `Cv2.Circle`
- `Cv2.PutText`
- `IndustrialCaliperKernel.SampleBandProfile`
- `IndustrialCaliperKernel.EstimateEdgeThreshold`
- `IndustrialCaliperKernel.DetectEdges`
- `IndustrialCaliperKernel.InterpolatePosition`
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
| `Image` | 输入图像 | `Image` | Yes | 待沿圆弧路径扫描边缘的输入图像（支持单通道灰度图或三通道 BGR 图像）。 |
| `CenterX` | 圆弧中心 X | `Integer` | Yes | 圆弧扫描路径的圆心 X 像素坐标（px），未提供有效整数时回退取图像宽度中心。 |
| `CenterY` | 圆弧中心 Y | `Integer` | Yes | 圆弧扫描路径的圆心 Y 像素坐标（px），未提供有效整数时回退取图像高度中心。 |
| `Radius` | 圆弧半径 | `Integer` | Yes | 圆弧扫描路径的标称半径（px，须大于 0），径向搜索区间为该半径内外 ±6 px。 |
| `StartAngle` | 起始角度 | `Float` | No | 圆弧扫描起始角度（deg，默认 0°），内部自动归一化至 [0°, 360°)。 |
| `EndAngle` | 终止角度 | `Float` | No | 圆弧扫描终止角度（deg，默认 360°），与起始角度构成正方向圆弧扫描跨度。 |
| `Transition` | 极性过渡 | `String` | No | 沿径向由圆心向外的边缘灰度过渡类型：positive（暗到亮）、negative（亮到暗）或 all（双向，默认）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Points` | 边缘点列表 | `Any` | 检出的圆弧亚像素边缘点列表（List<ArcCaliperPoint>，每项含像素坐标 X/Y(px)、角度 Angle(deg)、标称半径 Radius(px) 与梯度对比度 Contrast）。 |
| `Image` | 结果图像 | `Image` | 叠加绘制了圆弧路径、圆心标记与检出边缘点的可视化图像。 |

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
- 组合指纹 (Generation Fingerprint)：`742C32E97C4FF7DE5F7A2EB3E1F23F019E0CFB5D49FCAFE61A7BDCF496F8E955`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `AverageContrast` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Count` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `ProcessingTimeMs` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(A*S)（A 为圆弧角度采样步数，S 为单条径向剖面采样规模） |
| 典型耗时 (Typical Latency) | 31 个合成 Golden 基准用例实测平均 4.169 ms，最大 5.747 ms |
| 内存特征 (Memory Profile) | O(W*H + S + P)（灰度/可视化图像缓冲、单剖面数组 S 及检出边缘点集 P） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：未发现同名算子测试入口，建议补充关键路径和边界输入验证。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：圆心、半径及角度搜索跨度已由上游定位约束的圆弧或环形零件边缘点集亚像素采集。
- 不适合 (Not Suitable)：无先验圆心与半径估计的未知圆全局搜索（应改用圆测量算子）。
- 不适合 (Not Suitable)：低纹理弱对比度圆弧且下游要求对无边缘响应返回显式低置信度失败的场景。

## 已知限制 / Known Limitations
1. 当前角度扫描步长固定为 1°、径向搜索半长固定为 ±6 px，极短圆弧或大偏心目标建议改用圆测量 CaliperFitV2 模式。
2. 距图像边界 6 px 以内的采样点会被跳过；输出包含检出边缘点列表与数量，但尚未逐点暴露定位不确定度或显式无边缘失败状态码。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.1 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
