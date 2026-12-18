# 点集工具 / PointSetTool

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `PointSetToolOperator` |
| 枚举值 (Enum) | `OperatorType.PointSetTool` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `DataProcessing` |
| 分类 (Category) | 数据处理 |
| 分类顺序 (CategoryOrder) | 11 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:DataProcessing`, `分类显示:数据处理`, `生命周期:Stable`, `算法类型:第三方SDK` |

## 算法原理 / Algorithm Principle
该算子用于合并、排序、过滤二维点列表，并以双精度计算凸包、外接矩形与集合几何属性。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `双精度二维点集合并、确定性排序、轴对齐裁剪与 Andrew 单调链凸包/包围盒计算` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：以 CultureInfo.InvariantCulture 与有限数门禁严格解析多格式 Points1 与可选 Points2（拒绝 null 元素、布尔值、千分位格式及 NaN/±Infinity 坐标），按激活 Operation 物理隔离非活跃参数：Merge 保序拼接、Sort 基于防上下溢欧氏范数 double.Hypot 与多级确定性次序（Primary -> X -> Y -> OriginalIndex）稳定排序、Filter 严格校验区间上下界执行轴对齐裁剪、ConvexHull 采用 O(N log N) 二维滑动带近似重合去重与局部锚点自适应容差的 IEEE-754 双精度 Andrew 单调链提取最小凸包顶点、BoundingRect 输出精确双精度外接矩形四角点；同步以局部锚点 Neumaier 补偿求和输出质心 Center 与无损双精度包围盒 BoundingBox。
- 先校验必填输入：`Points1`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Points2`。
- 参数解析覆盖 6 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `PointSetToolCore（TryExecute / SortPoints / FilterPoints / TryBuildConvexHull / TryComputeBoundingBox / TryComputePolygonArea）`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Operation` | 操作 | `enum` | Merge | Merge/合并点集；Sort/坐标排序；Filter/范围过滤；ConvexHull/计算凸包；BoundingRect/外接矩形顶点 | Yes | 对合并后点集执行的几何处理操作；BoundingRect 模式会将输出点集替换为外接矩形的 4 个角点。 |
| `SortBy` | 排序依据 | `enum` | X | X/按X坐标；Y/按Y坐标；Distance/按原点距离 | Yes | 仅在 Operation 为 Sort 时生效：按 X 升序、按 Y 升序或按距坐标原点 (0,0) 的防溢出欧氏距离升序排列（主键相同时按 X -> Y -> 原始下标确定性破平局）。 |
| `FilterMinX` | 过滤最小X | `double` | -1000000000 | - | Yes | 仅在 Operation 为 Filter 时生效：允许保留的最小 X 坐标下限（含边界，须满足 FilterMinX <= FilterMaxX）。 |
| `FilterMinY` | 过滤最小Y | `double` | -1000000000 | - | Yes | 仅在 Operation 为 Filter 时生效：允许保留的最小 Y 坐标下限（含边界，须满足 FilterMinY <= FilterMaxY）。 |
| `FilterMaxX` | 过滤最大X | `double` | 1000000000 | - | Yes | 仅在 Operation 为 Filter 时生效：允许保留的最大 X 坐标上限（含边界，须满足 FilterMinX <= FilterMaxX）。 |
| `FilterMaxY` | 过滤最大Y | `double` | 1000000000 | - | Yes | 仅在 Operation 为 Filter 时生效：允许保留的最大 Y 坐标上限（含边界，须满足 FilterMinY <= FilterMaxY）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Points1` | 点集 1 | `PointList` | Yes | 主输入二维点列表（必填且至少含一个有效有限点），支持 Position、OpenCvSharp 点类型、元组、JSON 点数组或含有限 X/Y 的字典序列。 |
| `Points2` | 点集 2 | `PointList` | No | 可选的第二路二维点列表；提供非空有效点集时会先追加到点集 1 尾部再执行后续几何操作。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Points` | 结果点集 | `PointList` | 按 Operation 处理后输出的双精度二维点列表（List<Position>）。 |
| `Count` | 点数量 | `Integer` | 输出点集 Points 中包含的二维点总数。 |
| `Center` | 中心点 | `Point` | 结果点集所有点经局部锚点补偿平均得到的双精度质心（Position）；结果为空时输出 (0, 0)。 |
| `BoundingBox` | 包围盒 | `Rectangle` | 结果点集的轴对齐外接矩形字典（含双精度 X、Y、Width、Height 及 MinX、MinY、MaxX、MaxY 字段）。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `FilterMaxX` | metadata; - | visible: -; hidden: ALL(Operation != Filter) | enabled: -; disabled: ALL(Operation != Filter) | ALL(Operation != Filter) | - | - | `POINT_SET_TOOL_FILTER_BOUNDS_ONLY_IN_FILTER_MODE` |
| `FilterMaxY` | metadata; - | visible: -; hidden: ALL(Operation != Filter) | enabled: -; disabled: ALL(Operation != Filter) | ALL(Operation != Filter) | - | - | `POINT_SET_TOOL_FILTER_BOUNDS_ONLY_IN_FILTER_MODE` |
| `FilterMinX` | metadata; - | visible: -; hidden: ALL(Operation != Filter) | enabled: -; disabled: ALL(Operation != Filter) | ALL(Operation != Filter) | - | - | `POINT_SET_TOOL_FILTER_BOUNDS_ONLY_IN_FILTER_MODE` |
| `FilterMinY` | metadata; - | visible: -; hidden: ALL(Operation != Filter) | enabled: -; disabled: ALL(Operation != Filter) | ALL(Operation != Filter) | - | - | `POINT_SET_TOOL_FILTER_BOUNDS_ONLY_IN_FILTER_MODE` |
| `SortBy` | metadata; - | visible: -; hidden: ALL(Operation != Sort) | enabled: -; disabled: ALL(Operation != Sort) | ALL(Operation != Sort) | - | - | `POINT_SET_TOOL_SORT_BY_ONLY_IN_SORT_MODE` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`D2674885A7E0CBF86EDEFABAD31BA546C5C6F99FB6EEBC074E2CCAA38C1C7E8A`
- `type:ClearVision.Product.Infrastructure.Operators.PointSetToolCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 合并/过滤/外接矩形 O(N)；排序与凸包 O(N log N)，N 为合并后有效总点数 |
| 典型耗时 (Typical Latency) | < 0.15 ms（千点以内纯托管双精度计算） |
| 内存特征 (Memory Profile) | O(N) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 2 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：多路亚像素边缘点、角点或质心点集的保序合并、按 X/Y/原点距离确定性重排与有效视场范围裁剪。
- 适合 (Suitable)：提取亚像素或大世界坐标系下离散特征点群的双精度凸包顶点、轴对齐外接矩形及几何中心。
- 不适合 (Not Suitable)：最小面积旋转外接矩形（MinAreaRect）或最小外接圆求解（请使用最小外接几何算子）。
- 不适合 (Not Suitable)：三维点云裁剪、体素下采样或三维凸包计算。

## 已知限制 / Known Limitations
1. Points1 必须包含至少 1 个可解析的有限二维点；集合中含任何 null、非法元素或 NaN/±Infinity 坐标将严格失败关闭。
2. BoundingRect 模式下若所有点共线或重合导致外接矩形宽或高为 0，结果点集 Points 将返回空列表。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-18 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
