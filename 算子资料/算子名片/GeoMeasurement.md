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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:Measurement`, `分类显示:测量`, `生命周期:Stable`, `算法类型:自研` |

## 算法原理 / Algorithm Principle
该算子用于对点、线、圆等几何元素进行通用双精度几何测量。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `二维多态几何图元双精度局部锚点解析、距离交点求解与一阶不确定度传播` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：直接读取 Parameter.Value 并以 CultureInfo.InvariantCulture 严格解析参数与多格式点、直线、圆输入（拒绝 bool、千分位、垃圾后缀、null 静默归零、非有限坐标、零长退化直线与非正半径圆，全程保持 IEEE-754 double 不窄化 float）；通过局部锚点平移消除 1e8+ 大世界坐标下的叉积与判别式灾难性抵消，结合尺度自适应 IEEE-754 容差 max(1e-11, 64 * 2^-52 * globalScale) 与因式分解 / Kahan 面积配方精确求解 Point-Point、Point-Line、Point-Circle、Line-Line、Line-Circle、Circle-Circle 在 Segment（含圆内包涵线段到圆周净间隙）与 InfiniteLine 模型下的最短距离、中心距、最近点对、交点、线线无向夹角及平移不变一阶不确定度传播。
- 先校验必填输入：`Element1`、`Element2`；缺失时通常返回失败结果。
- 参数解析覆盖 3 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `GeoMeasurementCore（TryExecute / TryEvaluate / TryParsePrimitive / ComputeAdaptiveTolerance / TryClipSegmentLiangBarsky）`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Element1Type` | 元素1类型 | `enum` | Auto | Auto/自动识别；Point/点；Line/直线；Circle/圆 | Yes | 几何元素 1 的解析类型；设为 Auto 时按数据结构与坐标键自动推断。 |
| `Element2Type` | 元素2类型 | `enum` | Auto | Auto/自动识别；Point/点；Line/直线；Circle/圆 | Yes | 几何元素 2 的解析类型；设为 Auto 时按数据结构与坐标键自动推断。 |
| `DistanceModel` | Distance Model | `enum` | Segment | Segment/有限线段模型；InfiniteLine/无限直线模型 | Yes | 涉及直线基元时的几何模型：Segment 限制在线段首尾端点之间求距离与交点，InfiniteLine 按无限延伸直线计算。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Element1` | 几何元素 1 | `Any` | Yes | 第一个输入几何基元（支持 Position、Point/Point2f/Point2d、LineData、LineSegmentPoint、CircleData、CircleSegment、JsonElement 或含对应双精度坐标键的字典，单位 px）。 |
| `Element2` | 几何元素 2 | `Any` | Yes | 第二个输入几何基元（支持 Position、Point/Point2f/Point2d、LineData、LineSegmentPoint、CircleData、CircleSegment、JsonElement 或含对应双精度坐标键的字典，单位 px）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Distance` | 距离 | `Float` | 两几何元素间的最短像素距离或圆周边界净间隙（px）：点-点为中心距，含圆组合为到圆周边界净间隙（相切/相交时为 0，圆内包含线段为到圆周最短净距）。 |
| `Angle` | 角度 | `Float` | 线-线组合下的无向直线方向夹角（deg，范围 0°~90°）；其余几何元素组合固定输出 0。 |
| `Intersection1` | 交点 1 | `Point` | 第一交点或点到直线的投影垂足像素坐标（Position，px）；无交点时坐标为 (NaN, NaN)。 |
| `Intersection2` | 交点 2 | `Point` | 线-圆或圆-圆相交时的第二交点像素坐标（Position，px）；单交点或无交点时坐标为 (NaN, NaN)。 |
| `MeasureType` | 测量类型 | `String` | 实际解析执行的规范化几何元素组合标识（Point-Point、Point-Line、Point-Circle、Line-Line、Line-Circle、Circle-Circle）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `DistanceModel` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `GEO_MEASUREMENT_DISTANCE_MODEL_REQUIRED` |
| `Element1Type` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `GEO_MEASUREMENT_ELEMENT1_TYPE_REQUIRED` |
| `Element2Type` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `GEO_MEASUREMENT_ELEMENT2_TYPE_REQUIRED` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`CC2D631113B59316CCFC0DDA63A43DC975BFAECB910268CD964BACD1BBE41197`
- `type:ClearVision.Product.Infrastructure.Operators.GeoMeasurementCore`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `CenterDistance` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `ClosestPoint1` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `ClosestPoint2` | `Any` | 源码顶层输出字典初始化中可见字段。 |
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
| 时间复杂度 (Time Complexity) | O(1)（常数级双精度闭式解析几何与局部雅可比/差分误差传播） |
| 典型耗时 (Typical Latency) | < 0.05 ms（纯托管标量几何计算） |
| 内存特征 (Memory Profile) | O(1)（常数级标量内存） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 2 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：上游拟合出的特征点、边缘直线、圆孔之间的孔边净距、双孔边界间隙、线圆交点、最近点对或点线垂足组合测量。
- 适合 (Suitable)：大视场拼接、世界大坐标偏移或微米/毫米物理尺度下，需要在有限线段（Segment）与无限延长基准线（InfiniteLine）两种制图语义间精确切换的二维几何关系解算。
- 不适合 (Not Suitable)：椭圆、样条曲线或任意自由多边形轮廓之间的最短距离求解（当前仅支持点、直线、正圆三类基元）。
- 不适合 (Not Suitable)：未经二维标定直接要求消除相机透视倾斜的三维空间距离解算。

## 已知限制 / Known Limitations
1. 当输入为通用字典且类型设为 Auto 时，按显式圆键(CenterX/CenterY/Radius) -> 直线键(StartX..EndY 或 X1..Y2) -> 点键(X/Y) 识别；若圆字典使用 X/Y/R 简写键名，须显式将元素类型设为 Circle 以免被优先识别为 Point。
2. 两圆同心/分离、线段完全位于圆内或线圆相离无实交点时，Intersection1 与 Intersection2 坐标分量输出为 NaN；零长度直线或非正半径圆将严格失败关闭。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-19 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
