# 线线距离 / LineLineDistance

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `LineLineDistanceOperator` |
| 枚举值 (Enum) | `OperatorType.LineLineDistance` |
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
该算子用于计算两条直线或线段之间的距离、无向夹角、交点、最近点对与测量不确定度。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `二维双线对称解析距离、无向方向夹角、最近点对/交点求解与双精度一阶不确定度传播` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：采用 InvariantCulture + double.IsFinite 严格校验参数与多格式双线（LineData / LineSegmentPoint / JsonElement / 字典）双精度坐标并拦截零长退化线段（<= 1e-6 px）；通过双线中点均值构建局部平移参考系消除大坐标灾难性抵消，以 atan2(|u1×u2|, |u1·u2|) 计算无向夹角并与 ParallelThreshold 判定平行关系；Segment 模型完备覆盖横截相交、T 型接触、端点接触、共线重叠（返回对称重叠中心交点）及 4 端点钳位投影凸平均最近点对，InfiniteLine 模型在平行/近似平行时采用双向中点正交垂距均值 0.5*(d(M1,L2)+d(M2,L1)) 保证严格交换对称性，并在同分支光滑几何泛函上完成纯双精度一阶不确定度传播。
- 先校验必填输入：`Line1`、`Line2`；缺失时通常返回失败结果。
- 参数解析覆盖 3 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `LineLineDistanceCore（TryMeasure / TryResolveParameters / TryComputeGeometry / ComputeSymmetricInfiniteParallelDistance / TryClipSegmentLiangBarsky）`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ParallelThreshold` | 平行阈值 | `double` | 2 | [0, 45] | Yes | 判定两条直线平行的最大无向夹角容差阈值（°，范围 0°~45°）。 |
| `DistanceModel` | Distance Model | `enum` | Segment | Segment/有限线段模型；InfiniteLine/无限直线模型 | Yes | 线线距离与交点计算模型：Segment 限制在线段端点区间内，InfiniteLine 按无限延伸直线计算。 |
| `Unit` | Unit | `enum` | Pixel | Pixel/像素 (px) | Yes | 输出距离的计量单位（当前固定为图像像素域 Pixel）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Line1` | 直线 1 | `LineData` | Yes | 第一条输入直线或线段（支持 LineData、LineSegmentPoint、JsonElement 或含 StartX/StartY/EndX/EndY 或 X1/Y1/X2/Y2 的字典，单位 px）。 |
| `Line2` | 直线 2 | `LineData` | Yes | 第二条输入直线或线段（支持 LineData、LineSegmentPoint、JsonElement 或含 StartX/StartY/EndX/EndY 或 X1/Y1/X2/Y2 的字典，单位 px）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Distance` | 距离 | `Float` | 两线最短像素距离（px）：Segment 模型下为两有限线段最短欧氏距离；InfiniteLine 模型下平行时为双向对称平均正交垂距，非平行时为 0。 |
| `Angle` | 角度 | `Float` | 两条直线方向之间的无向夹角（deg，范围 0°~90°）。 |
| `Intersection` | 交点 | `Point` | 当前距离模型下的两线交点像素坐标（Position，px；共线重叠时为重叠区间中心）；无有效交点时坐标为 (NaN, NaN)。 |
| `HasIntersection` | 是否相交 | `Boolean` | 当前距离模型下是否存在有效交点（Segment 模型涵盖实体横截相交、T 型/端点接触与共线重叠；InfiniteLine 模型要求非平行且存在有限交点）。 |
| `IsParallel` | 是否平行 | `Boolean` | 当两线方向夹角 Angle 小于或等于 ParallelThreshold 平行阈值时输出 true。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `DistanceModel` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `LINE_LINE_DIST_MODEL_REQUIRED` |
| `ParallelThreshold` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `LINE_LINE_DIST_PARALLEL_THRESHOLD_REQUIRED` |
| `Unit` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `LINE_LINE_DIST_UNIT_REQUIRED` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`628F7DF7B1635C01EBAFFB019DE7521FA91BD8E1AD056766CBA3C4144621951E`
- `type:ClearVision.Product.Infrastructure.Operators.LineLineDistanceCore`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `ClosestPoint1` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `ClosestPoint2` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Confidence` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `StatusCode` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `StatusMessage` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `UncertaintyPx` | `Float` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(1)（常数级双精度闭式几何运算与 8 维局部有限差分） |
| 典型耗时 (Typical Latency) | < 0.05 ms（纯托管标量几何运算） |
| 内存特征 (Memory Profile) | O(1)（常数级栈/标量内存） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 1 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：工件对边平行间距、导轨槽宽、十字基准线交点坐标、最近点对及双边缘平行度容差快速检验。
- 适合 (Suitable)：承接上游直线测量、卡尺边缘拟合或 JSON/字典序列化输出的直线特征进行零图像拷贝的高精度二维尺寸链计算。
- 不适合 (Not Suitable)：两条边缘存在明显局部凹凸弯曲或宽度起伏、需要沿长度方向多截面统计最小/最大/P95 宽度的场景（应改用宽度测量算子）。

## 已知限制 / Known Limitations
1. 在 InfiniteLine 模型下，当两线夹角 Angle <= ParallelThreshold 时输出两线段中点向对侧无限直线正交投射的双向对称平均垂距；若 Angle > ParallelThreshold 则视为相交无限直线，输出距离恒为 0 px。
2. 任一输入线段长度小于或等于 1e-6 px（或包含 NaN / Infinity 非有限坐标）时将作为 [DegenerateGeometry] 退化几何失败关闭。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-17 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
