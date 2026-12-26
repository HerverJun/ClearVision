# 点位偏差计算 / PointAlignment

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `PointAlignmentOperator` |
| 枚举值 (Enum) | `OperatorType.PointAlignment` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `MatchingAndLocalization` |
| 分类 (Category) | 匹配与定位 |
| 分类顺序 (CategoryOrder) | 5 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:MatchingAndLocalization`, `分类显示:匹配与定位`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于计算当前点相对参考点的 X/Y 偏差与距离，或基于二维多点集求解刚性/相似配准变换；属于像素空间偏差与配准工具，按 PixelSize 换算 mm 前需确认标定尺度。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `二维单点有向差值与 Kabsch-Umeyama SO(2) 多点集刚性/相似配准` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：严格以 InvariantCulture 解析参数与二维点/点集输入（拒绝非有限数、布尔值与千分位格式）。单点模式下保持 Offset = CurrentPoint - ReferencePoint 符号契约；多点集模式下先对双精度补偿质心局部中心化以消除大坐标灾难性相消，再通过 Kabsch-Umeyama SO(2) 约束求解 det(R)=+1 的最优真旋转（Rigid 模式尺度恒为 1，Similarity 模式同步估计各向同性尺度 Scale），输出像素空间 2x3 正向配准矩阵 TransformMatrix（Reference ≈ s*R*Current + t）、对齐点集 AlignedPoints、残差统计与共线/镜像诊断。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`CurrentPoint`、`ReferencePoint`、`CurrentPoints`、`ReferencePoints`。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `PointAlignmentCore（双遍补偿质心局部中心化 + 2x2 交叉协方差 SO(2) 极分解/SVD + 尺度不变退化门禁 + 单像素当量换算）`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `OutputUnit` | 输出单位 | `enum` | Pixel | Pixel/像素；mm/毫米 | Yes | 输出偏差、平移分量、距离与残差的计量单位：Pixel 直接输出像素值，mm 按 PixelSize 线性换算为毫米。 |
| `PixelSize` | 像素当量 | `double` | 1 | [1E-09, 1000000] | Yes | 单像素对应的物理毫米尺寸（单位：mm/px，正有限数），在 OutputUnit 为 mm 时参与换算。 |
| `TransformModel` | 配准模型 | `enum` | Rigid | Rigid/刚性变换；Similarity/相似变换 | Yes | 多点配准模式下的二维几何变换模型：Rigid 求解刚性变换（尺度固定为 1），Similarity 基于 Kabsch-Umeyama 同时估计各向同性尺度因子。 |
| `RejectCollinear` | 拒绝共线点集 | `bool` | false | - | Yes | 多点配准模式下是否拦截共线源点集；默认关闭以保留二维 SO(2) 空间中 2 点不重合配准与共线特征刚性对齐能力。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `CurrentPoint` | 当前点 | `Point` | No | 当前实测单点像素坐标（支持 Position、OpenCvSharp 点类型或含有限数值 X/Y 的字典；未连接 CurrentPoints 时亦兼容传入点集序列）。 |
| `ReferencePoint` | 参考点 | `Point` | No | 基准参考单点像素坐标（支持 Position、OpenCvSharp 点类型或含有限数值 X/Y 的字典；未连接 ReferencePoints 时亦兼容传入点集序列）。 |
| `CurrentPoints` | 当前点集 | `PointList` | No | 二维多点配准模式下的当前实测点列表（至少 2 个有效点，须与 ReferencePoints 等长且一一对应）。 |
| `ReferencePoints` | 参考点集 | `PointList` | No | 二维多点配准模式下的基准参考点列表（至少 2 个有效点，须与 CurrentPoints 等长且一一对应）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `OffsetX` | X方向偏差 | `Float` | 当前点（或当前点集质心）相对参考点（或参考点集质心）的 X 轴有向偏差（Current - Reference，单位由 OutputUnit 决定）。 |
| `OffsetY` | Y方向偏差 | `Float` | 当前点（或当前点集质心）相对参考点（或参考点集质心）的 Y 轴有向偏差（Current - Reference，单位由 OutputUnit 决定）。 |
| `Distance` | 直线距离 | `Float` | 当前点（或当前点集质心）与参考点（或参考点集质心）之间的二维欧氏直线距离（单位由 OutputUnit 决定）。 |
| `TranslationX` | 配准平移X | `Float` | 正向配准映射 Reference ≈ s*R*Current + t 的 X 轴平移分量 Tx（单位由 OutputUnit 决定）。 |
| `TranslationY` | 配准平移Y | `Float` | 正向配准映射 Reference ≈ s*R*Current + t 的 Y 轴平移分量 Ty（单位由 OutputUnit 决定）。 |
| `RotationDeg` | 配准旋转角 | `Float` | 将当前点集配准至参考点集的二维真旋转角度（归一化至 [-180°, 180°)，单点模式固定为 0）。 |
| `Scale` | 尺度因子 | `Float` | 各向同性配准尺度因子 s（Rigid 模式与单点模式固定为 1.0，Similarity 模式为 Kabsch-Umeyama 估计尺度）。 |
| `RmsResidual` | 均方根残差 | `Float` | 配准后点集 AlignedPoints 相对参考点集的均方根对齐残差（单位由 OutputUnit 决定，单点模式为 0）。 |
| `MaxResidual` | 最大残差 | `Float` | 配准后点集 AlignedPoints 相对参考点集的最大单点对齐残差（单位由 OutputUnit 决定，单点模式为 0）。 |
| `TransformMatrix` | 变换矩阵 | `Any` | 满足 Reference ≈ s*R*Current + t 的像素空间 2x3 正向配准矩阵（double[2][3]）。 |
| `AlignedPoints` | 对齐点集 | `PointList` | 当前输入点或点集经像素空间正向配准变换 s*R*Current + t 映射后的二维点列表（List<Position>）。 |
| `PointCount` | 点对数量 | `Integer` | 参与本次偏差计算或点集配准的有效二维对应点对数量（单点模式为 1，多点模式 >= 2）。 |
| `IsCollinear` | 是否共线 | `Boolean` | 多点配准模式下源点集是否处于共线几何分布（含 2 点天然共线或 3 点以上共线退化；单点模式固定为 false）。 |
| `IsReflectionDetected` | 检测到镜像反射 | `Boolean` | 多点配准模式下交叉协方差行列式是否为负（存在镜像翻转对应关系，已强制投影修正至 det(R)=+1 的真旋转）。 |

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
- 组合指纹 (Generation Fingerprint)：`827F043A54B0932DDE16A0A3DD247C6099DA1A23E2D212C87187DE097B4E3703`
- `type:ClearVision.Product.Infrastructure.Operators.PointAlignmentCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 单点模式 O(1)；多点配准模式 O(N)，N 为对应点对数量 |
| 典型耗时 (Typical Latency) | < 0.05 ms（单点或百点级纯双精度托管计算） |
| 内存特征 (Memory Profile) | 单点模式 O(1)；多点配准模式 O(N) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 2 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：相机平行正视场景下，单特征点相对于示教基准点的 X/Y 有向位置偏移与距离监控。
- 适合 (Suitable)：基于 2 个及以上二维对应特征点对（角点、圆心、Mark 点群）的平面刚性（Rigid）或相似（Similarity）位姿配准与重投影残差检验。
- 不适合 (Not Suitable)：存在相机倾斜透视、镜头畸变或 X/Y 轴各向异性剪切形变的物理坐标转换（应先执行相机去畸变或九点仿射/透视标定）。
- 不适合 (Not Suitable)：点对之间未建立一一对应关系的无序点云配准（需采用 ICP 或特征匹配算子先行建立对应关系）。

## 已知限制 / Known Limitations
1. OffsetX 与 OffsetY 符号固定为当前点（或当前点集质心）减去参考点（或参考点集质心）；正向配准变换 Reference ≈ s*R*Current + t 的平移分量请读取 TransformMatrix 或 TranslationX/TranslationY。
2. 多点配准强制约束 R ∈ SO(2)（det(R)=+1），当目标点集包含镜像翻转时不会输出反射矩阵，而会给出最优真旋转并在 IsReflectionDetected 与残差中忠实反映。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-26 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
