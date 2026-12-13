# 几何测量 / GeoMeasurement

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `GeoMeasurementOperator` |
| 枚举值 (Enum) | `OperatorType.GeoMeasurement` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `Measurement` |
| 分类 (Category) | 测量 |
| 分类顺序 (CategoryOrder) | 7 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:Measurement`, `分类显示:测量`, `生命周期:Stable`, `算法类型:自研` |

## 算法原理 / Algorithm Principle
该算子用于对点、线、圆等几何元素进行通用几何测量。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `二维多态几何元素解析、距离交点求解与一阶不确定度传播` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：自动或按显式类型将两个输入解析为点、直线、正圆基元，分派执行点-点、点-线、点-圆、线-线、线-圆、圆-圆共 6 类解析几何闭式计算（支持有限线段区间裁剪与无限延长线两种几何模型），输出最短距离或圆周边界净间隙、线线夹角、至多两个交点（或垂足）坐标，并调用 MeasurementGeometryHelper 进行一阶定位不确定度传播。
- 先校验必填输入：`Element1`、`Element2`；缺失时通常返回失败结果。
- 参数解析覆盖 3 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `MeasurementGeometryHelper（DistancePointToSegment / DistanceSegmentToSegment / TryGetInfiniteLineIntersection / Propagate*Uncertainty 几何距离与误差传播）`
- `OperatorBase.Get*Param(...)`
- `MeasurementGeometryHelper.Distance`
- `MeasurementGeometryHelper.NoIntersection`
- `MeasurementGeometryHelper.TryGetInfiniteLineIntersection`
- `MeasurementGeometryHelper.TryGetSegmentIntersection`
- `MeasurementGeometryHelper.DistanceSegmentToSegment`
- `MeasurementGeometryHelper.DistancePointToInfiniteLine`
- `MeasurementGeometryHelper.AngleBetweenLineDirections`
- `MeasurementGeometryHelper.DistancePointToSegment`
- `MeasurementGeometryHelper.ProjectPointToSegment`
- `MeasurementGeometryHelper.ProjectPointToInfiniteLine`
- `MeasurementGeometryHelper.PropagatePointPointDistanceUncertainty`
- `MeasurementGeometryHelper.EstimatePointSigma`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Element1Type` | 元素1类型 | `enum` | Auto | Auto/自动识别；Point/点；Line/直线；Circle/圆 | Yes | 几何元素 1 的解析类型；设为 Auto 时按点、直线、圆的数据结构顺序自动推断。 |
| `Element2Type` | 元素2类型 | `enum` | Auto | Auto/自动识别；Point/点；Line/直线；Circle/圆 | Yes | 几何元素 2 的解析类型；设为 Auto 时按点、直线、圆的数据结构顺序自动推断。 |
| `DistanceModel` | Distance Model | `enum` | Segment | Segment/有限线段模型；InfiniteLine/无限直线模型 | Yes | 涉及直线基元时的几何模型：Segment 限制在线段首尾端点之间求距离与交点，InfiniteLine 按无限延伸直线计算。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Element1` | 几何元素 1 | `Any` | Yes | 第一个输入几何基元（支持 Position、LineData、CircleData 或含对应坐标键的字典，单位 px）。 |
| `Element2` | 几何元素 2 | `Any` | Yes | 第二个输入几何基元（支持 Position、LineData、CircleData 或含对应坐标键的字典，单位 px）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Distance` | 距离 | `Float` | 两几何元素间的最短像素距离或圆周边界净间隙（px）：点-点为中心距，含圆组合为边界净间隙（相交时线-圆与圆-圆间隙为 0）。 |
| `Angle` | 角度 | `Float` | 线-线组合下的无向直线方向夹角（deg，范围 0°~90°）；其余几何元素组合固定输出 0。 |
| `Intersection1` | 交点 1 | `Point` | 第一交点或点到直线的投影垂足像素坐标（Position，px）；无交点时坐标为 (NaN, NaN)。 |
| `Intersection2` | 交点 2 | `Point` | 线-圆或圆-圆相交时的第二交点像素坐标（Position，px）；单交点或无交点时坐标为 (NaN, NaN)。 |
| `MeasureType` | 测量类型 | `String` | 实际解析执行的几何元素组合标识（如 Point-Point、Point-Line、Point-Circle、Line-Line、Line-Circle、Circle-Circle）。 |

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
- 组合指纹 (Generation Fingerprint)：`E87FC00B8DEC084597A137160C4D96D1E1A886917C120065E1BBB6476E303FC4`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Confidence` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `DistanceMeaning` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `DistanceUnit` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `IntersectionCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `Relation` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `StatusCode` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `StatusMessage` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `UncertaintyPx` | `Float` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(1)（闭式解析几何与二次方程求根） |
| 典型耗时 (Typical Latency) | < 0.05 ms（纯托管标量几何计算） |
| 内存特征 (Memory Profile) | O(1)（常数级标量内存） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 4 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：上游拟合出的特征点、边缘直线、圆孔之间的孔边净距、双孔边界间隙、线圆交点或点线垂足组合测量。
- 适合 (Suitable)：需要在有限线段（Segment）与无限延长基准线（InfiniteLine）两种制图语义间切换的二维几何关系解算。
- 不适合 (Not Suitable)：椭圆、样条曲线或任意自由多边形轮廓之间的最短距离求解（当前仅支持点、直线、正圆三类基元）。
- 不适合 (Not Suitable)：未经标定转换直接要求三维空间物理毫米距离的场景（本算子输出均为图像像素域 px）。

## 已知限制 / Known Limitations
1. 当输入为通用字典且类型设为 Auto 时，按 Point(X/Y) -> Line(StartX..EndY) -> Circle(CenterX/CenterY/Radius 或 X/Y/R) 顺序推断；若圆字典使用 X/Y/R 键名，须显式将元素类型设为 Circle 以免被优先识别为 Point。
2. 两圆同心/分离或线圆相离无实交点时，Intersection1 与 Intersection2 坐标分量输出为 NaN。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
