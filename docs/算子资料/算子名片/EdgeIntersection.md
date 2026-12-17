# 边线交点 / EdgeIntersection

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `EdgeIntersectionOperator` |
| 枚举值 (Enum) | `OperatorType.EdgeIntersection` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:MatchingAndLocalization`, `分类显示:匹配与定位`, `生命周期:Stable`, `算法类型:自研` |

## 算法原理 / Algorithm Principle
该算子用于计算两条直线的交点和夹角。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `中心化双精度二维直线/线段解析求交与尺度不变平行门禁` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：严格按 InvariantCulture 与有限值契约将两条输入直线解析为双精度线段（支持 LineData、StartX..EndY 或 X1..Y2 字典、端点对及 JsonElement，拒绝 NaN/Infinity/bool/空值与长度 <= 1e-6 的退化线段）；基于归一化单位方向向量执行尺度不变正弦门禁（|u1 × u2| <= 1e-9 判定平行或共线）与良态 atan2(|u1 × u2|, |u1 · u2|) 求解 [0°, 90°] 无向夹角；对非平行直线选取最近端点局部相对坐标锚点计算无限延长线交点与归一化线段参数 t, u，消除大坐标偏移下的二阶行列式灾难性相消，并按 t, u ∈ [-1e-8, 1+1e-8] 判定有限线段实际相交（含 T 型交点与共端点接触）。
- 先校验必填输入：`Line1`、`Line2`；缺失时通常返回失败结果。
- 参数解析覆盖 1 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `EdgeIntersectionCore（TryExecute / TryComputeGeometry / TryParseLine / TryClipSegmentLiangBarsky / BuildOverlayPlan）`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `IntersectionMode` | Intersection Mode | `enum` | InfiniteLine | InfiniteLine/无限延长线；SegmentOnly/仅限线段内 | Yes | 交点有效性判定模式：InfiniteLine 按无限延长线判定，SegmentOnly 要求唯一交点落在两条有限线段内部（含端点）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Line1` | 直线1 | `LineData` | Yes | 第一条输入直线段（支持 LineData、StartX/StartY/EndX/EndY 或 X1/Y1/X2/Y2 字典、端点对及 JsonElement），长度须大于 1e-6。 |
| `Line2` | 直线2 | `LineData` | Yes | 第二条输入直线段（支持 LineData、StartX/StartY/EndX/EndY 或 X1/Y1/X2/Y2 字典、端点对及 JsonElement），长度须大于 1e-6。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Point` | 点 | `Point` | 两条直线无限延长线的交点坐标 Position(X, Y)；两线平行或共线时输出 (0, 0)。 |
| `Angle` | 角度 | `Float` | 两条直线之间的锐角或直角夹角（单位：°，范围 0~90）。 |
| `HasIntersection` | 是否相交 | `Boolean` | 在当前 IntersectionMode 规则下是否存在有效唯一交点（InfiniteLine 下非平行/非共线，或 SegmentOnly 下有限线段实际横截相交）。 |
| `SegmentsIntersect` | 线段是否相交 | `Boolean` | 两条非平行输入有限线段在各自端点范围内是否实际相交（含 T 型交点与非共线共端点接触）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `IntersectionMode` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | - | `EDGE_INTERSECTION_MODE_REQUIRED` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`D09C6AEA0F7817A5D0A00F603EC9165DED1812912C536761F31DD28B4F5D00A0`
- `type:ClearVision.Product.Infrastructure.Operators.EdgeIntersectionCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(1)（常数级双精度解析几何计算） |
| 典型耗时 (Typical Latency) | < 0.05 ms（纯标量几何运算） |
| 内存特征 (Memory Profile) | O(1)（常数额外空间） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 1 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：两条拟合边线或卡尺边缘直线的亚像素角点定位与拐角夹角测量（兼容大视场拼接及物理标定大偏移坐标）。
- 适合 (Suitable)：零件基准边延长线虚拟交点构造、T 型/L 型共端点接触判定及下游位姿基准点提取。
- 不适合 (Not Suitable)：两条近乎平行或共线重合边线的唯一角点定位（单位方向叉积正弦值接近零时交点对角度微扰高度病态敏感）。
- 不适合 (Not Suitable)：多条直线簇（>= 3 条）的全局最小二乘交点拟合（本算子仅处理两条输入直线）。

## 已知限制 / Known Limitations
1. 当两直线平行或共线重合（单位方向向量叉积 |sin(θ)| <= 1e-9）时无唯一横截交点，HasIntersection 与 SegmentsIntersect 均为 false，Point 固定输出 (0, 0)。
2. SegmentOnly 模式下即使有限线段不相交（HasIntersection=false、SegmentsIntersect=false），非平行直线的 Point 仍携带无限延长线理论交点坐标。
3. 输出夹角 Angle 始终折算到 [0°, 90°] 无向锐角/直角区间，不区分有向旋转方向。
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-17 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
