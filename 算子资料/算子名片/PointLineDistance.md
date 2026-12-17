# 点线距离 / PointLineDistance

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `PointLineDistanceOperator` |
| 枚举值 (Enum) | `OperatorType.PointLineDistance` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:Measurement`, `分类显示:测量`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于计算二维特征点到有限线段或无限直线的最短欧氏距离、有向符号距离与双精度正交投影垂足。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `二维点到线段/无限直线局部中心化双精度正交投影与解析不确定度传播` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：以 CultureInfo.InvariantCulture + StringComparison.OrdinalIgnoreCase 严格校验参数与多格式点/线输入（全程保留 IEEE-754 double 坐标，拒绝 float 窄化、bool、非有限值、Hashtable 空值伪造与跨族冲突键），拦截长度 <= 1e-6 px 的退化线段；选取距离待测点更近的线段端点作为局部双精度中心原点执行正交投影（消除 1e8+ 大坐标偏移下的叉积灾难性抵消），按 Segment 钳位 [0,1] 或 InfiniteLine 无界求解垂足、无符号/有符号距离及平移不变的一阶解析雅可比不确定度，并提供 [-16384, 16384] Liang-Barsky 安全视口裁剪规划。
- 先校验必填输入：`Point`、`Line`；缺失时通常返回失败结果。
- 参数解析覆盖 2 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `PointLineDistanceCore（TryMeasure / TryComputeGeometry / PropagateAnalyticalDistanceUncertainty / TryClipSegmentLiangBarsky / BuildOverlayPlan）`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `DistanceModel` | Distance Model | `enum` | Segment | Segment/有限线段模型；InfiniteLine/无限直线模型 | Yes | 直线边界模型：Segment 限制在有限线段端点区间内求最近距离与投影点，InfiniteLine 按无限直线求正交垂距。 |
| `Unit` | Unit | `enum` | Pixel | Pixel/像素 (px) | Yes | 输出距离的计量单位（当前固定为图像像素域 Pixel）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Point` | 点 | `Point` | Yes | 待测二维特征点（支持 Position、OpenCvSharp Point/Point2f/Point2d、Vector2、二元元组/数组、JsonElement、含 X/Y 的字典或逗号分隔坐标文本，单位 px）。 |
| `Line` | 直线 | `LineData` | Yes | 目标参考直线或线段（支持 LineData、LineSegmentPoint、端点对元组/数组、四元坐标数组、JsonElement 或含 StartX/StartY/EndX/EndY、X1/Y1/X2/Y2、Start/End、P1/P2 的双精度字典，单位 px）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Distance` | 距离 | `Float` | 待测点到目标有限线段或无限延长直线的最短无符号欧氏像素距离（px）。 |
| `FootPoint` | 垂足 | `Point` | 待测点在目标直线上的双精度正交投影垂足像素坐标（Position，px；Segment 模型下超出线段区间时钳位至最近端点）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `DistanceModel` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `POINT_LINE_DISTANCE_MODEL_REQUIRED` |
| `Unit` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `POINT_LINE_DISTANCE_UNIT_REQUIRED` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`89FC4F527917782606241A20CA50243B240632AB9860EFEBE2FE725A76361EA2`
- `type:ClearVision.Product.Infrastructure.Operators.PointLineDistanceCore`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `ClampedProjectionFactor` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Confidence` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `DeltaX` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `DeltaY` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `FootPointX` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `FootPointY` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `IsClamped` | `Boolean` | 源码顶层输出字典初始化中可见字段。 |
| `ProjectionFactor` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `SignedDistance` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `SignedPerpendicularDistance` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `StatusCode` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `StatusMessage` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `UncertaintyPx` | `Float` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(1)（常数级双精度闭式局部正交投影与解析雅可比传播） |
| 典型耗时 (Typical Latency) | < 0.05 ms（纯托管标量解析几何运算） |
| 内存特征 (Memory Profile) | O(1)（常数级标量内存） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 1 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：圆心、焊点、角点或特征质心到零件基准边缘直线的最短垂距、有向偏置符号距离与投影垂足坐标精确求解。
- 适合 (Suitable)：大视场拼接或全局世界/像素大坐标偏移场景下的亚像素级零图像拷贝二维尺寸链计算。
- 不适合 (Not Suitable)：点到圆弧、椭圆、自由样条曲线或多段折线轮廓的最短距离计算。

## 已知限制 / Known Limitations
1. 主端口 Distance 保持非负无符号欧氏像素距离（px），需区分有向直线左右半平面侧向偏置时请读取运行时输出 SignedDistance 或 SignedPerpendicularDistance。
2. 输入参考线段长度小于或等于 1e-6 px（或含非有限坐标）时将严格作为 [DegenerateGeometry] 退化几何失败关闭。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-17 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
