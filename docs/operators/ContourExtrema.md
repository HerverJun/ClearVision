# 轮廓极值 / ContourExtrema

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ContourExtremaOperator` |
| 枚举值 (Enum) | `OperatorType.ContourExtrema` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `MatchingAndLocalization` |
| 分类 (Category) | 匹配与定位 |
| 分类顺序 (CategoryOrder) | 5 |
| 版本 (Version) | `1.0.1` |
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
该算子用于在指定方向上查找轮廓极值点。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `定向轮廓极值扫描` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：将每个轮廓点投影到选定坐标轴或计算其到参考点的欧氏距离，并通过稳定的多级次序打破平局以提取极小值点与极大值点，保证重复测量的一致性。
- 先校验必填输入：`Contour`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Direction`、`ReferencePoint`。
- 当前元数据未声明参数，执行逻辑主要由输入数据和源码默认策略决定。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `轮廓点集 -> 坐标轴投影/参考点欧氏距离 -> 确定性平局排序 -> 可视化绘制 (OpenCvSharp)`
- `Cv2.BoundingRect`
- `Cv2.Polylines`
- `Cv2.Circle`
- `Cv2.PutText`
- `Cv2.Line`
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
| `Contour` | 输入轮廓 | `Any` | Yes | 非空轮廓点集，支持 Point[]、Point2f[]、IEnumerable<Point> 或 IEnumerable<Point2f>。 |
| `Direction` | 搜索方向 | `String` | No | 极值统计方向字符串，支持 horizontal（或 x，默认）、vertical（或 y）及 distance（到参考点距离）。 |
| `ReferencePoint` | 参考点 | `Any` | No | 可选参考点（Point 或 Point2f）；当 Direction 为 distance 时必填，用于计算最近与最远轮廓点。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `ExtremaPoints` | 极值点列表 | `Any` | 极值点列表（List<Point2f>），依次包含极小值点与极大值点（两点重合时仅含 1 个点）。 |
| `MinPoint` | 极小值点 | `Any` | 选定方向或距离度量下的极小值轮廓点坐标（Point2f）。 |
| `MaxPoint` | 极大值点 | `Any` | 选定方向或距离度量下的极大值轮廓点坐标（Point2f）。 |
| `Image` | 可视化图像 | `Image` | 按轮廓包围盒自适应生成的黑底可视化图，绘制轮廓折线并标注红/绿 MIN 与 MAX 极值点。 |
| `MinValue` | 极小值 | `Float` | 极小值点对应的投影坐标值或到参考点的最小欧氏距离（单位：px）。 |
| `MaxValue` | 极大值 | `Float` | 极大值点对应的投影坐标值或到参考点的最大欧氏距离（单位：px）。 |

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
- 组合指纹 (Generation Fingerprint)：`9C70219C99CDADC839DEF5E6098FA7480922613F1B939846865B3358ECA60600`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `ProcessingTimeMs` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(N log N)，其中 N 为输入轮廓点数 |
| 典型耗时 (Typical Latency) | 22 个合成 Golden 基准用例平均 0.244 ms，最大 1.171 ms |
| 内存特征 (Memory Profile) | O(N)，另加轮廓包围盒尺寸的可视化画布内存 |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：未发现同名算子测试入口，建议补充关键路径和边界输入验证。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 2 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：在已知轮廓点集上提取最左/最右、最上/最下或距参考点最近/最远的边界极值点。
- 适合 (Suitable)：存在共线或重复极值点、需要确定性平局决胜规则的下游几何尺寸测量。
- 不适合 (Not Suitable)：直接从原始图像提取轮廓（须先串联轮廓检测算子输出轮廓点集）。
- 不适合 (Not Suitable)：超出离散轮廓采样点精度的亚像素曲线拟合或曲率极值估计。

## 已知限制 / Known Limitations
1. 当 Direction 未提供或为未知字符串时，默认按水平方向（horizontal / X 轴）计算极值。
2. distance 模式必须提供 ReferencePoint 输入，且仅计算点到参考点的欧氏距离极值。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.1 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
