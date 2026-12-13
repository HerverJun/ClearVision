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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:DataProcessing`, `分类显示:数据处理`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于合并、排序、过滤点列表并计算集合属性。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `二维点集拼接、排序、轴对齐裁剪与凸包/包围盒计算` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：解析 Points1 并合并可选的 Points2，按所选模式执行透传合并、坐标/原点距离排序、矩形边界框过滤、整数化凸包提取或外接矩形四角点生成，同时计算结果点集的质心与轴对齐包围盒。
- 先校验必填输入：`Points1`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`Points2`。
- 参数解析覆盖 6 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `Position 集合变换 + LINQ 排序过滤 + OpenCvSharp.Cv2.ConvexHull`
- `OperatorBase.Get*Param(...)`
- `Cv2.ConvexHull`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Operation` | 操作 | `enum` | Merge | Merge/合并点集；Sort/坐标排序；Filter/范围过滤；ConvexHull/计算凸包；BoundingRect/外接矩形顶点 | Yes | 对合并后点集执行的几何处理操作；BoundingRect 模式会将输出点集替换为外接矩形的 4 个角点。 |
| `SortBy` | 排序依据 | `enum` | X | X/按X坐标；Y/按Y坐标；Distance/按原点距离 | Yes | Sort 模式下的升序排序依据：按 X 优先、按 Y 优先或按距坐标原点 (0,0) 的欧氏距离平方升序。 |
| `FilterMinX` | 过滤最小X | `double` | -1000000000 | - | Yes | Filter 模式下允许保留的最小 X 坐标下限（含边界）。 |
| `FilterMinY` | 过滤最小Y | `double` | -1000000000 | - | Yes | Filter 模式下允许保留的最小 Y 坐标下限（含边界）。 |
| `FilterMaxX` | 过滤最大X | `double` | 1000000000 | - | Yes | Filter 模式下允许保留的最大 X 坐标上限（含边界）。 |
| `FilterMaxY` | 过滤最大Y | `double` | 1000000000 | - | Yes | Filter 模式下允许保留的最大 Y 坐标上限（含边界）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Points1` | 点集 1 | `PointList` | Yes | 主输入二维点列表（必填且至少含一个有效点），支持 Position、OpenCvSharp.Point 或含 X/Y 键的字典序列。 |
| `Points2` | 点集 2 | `PointList` | No | 可选的第二路二维点列表；提供非空点集时会先追加到点集 1 尾部再执行后续操作。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Points` | 结果点集 | `PointList` | 按 Operation 处理后输出的二维点列表（List<Position>）。 |
| `Count` | 点数量 | `Integer` | 输出点集 Points 中包含的二维点总数。 |
| `Center` | 中心点 | `Point` | 结果点集所有点 X、Y 坐标算术平均得到的质心（Position）；结果为空时输出 (0, 0)。 |
| `BoundingBox` | 包围盒 | `Rectangle` | 结果点集的轴对齐外接矩形字典（含整型 X、Y、Width、Height 字段）。 |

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
- 组合指纹 (Generation Fingerprint)：`0703834ACD08057CD486462DE277E0635E30C510A3FD532B17C51DB5D9982C99`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 合并/过滤/包围盒 O(N)；排序与凸包 O(N log N)，N 为合并后总点数 |
| 典型耗时 (Typical Latency) | < 0.3 ms（千点以内） |
| 内存特征 (Memory Profile) | O(N) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 1 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：多路边缘点、角点或质心点集的合并、按 X/Y 顺序重排与有效视场范围裁剪。
- 适合 (Suitable)：提取离散特征点群的外轮廓凸包顶点或最小轴对齐外接矩形及几何中心。
- 不适合 (Not Suitable)：要求保持亚像素浮点精度的凸包计算（ConvexHull 内部会先四舍五入为整数像素坐标）。
- 不适合 (Not Suitable)：最小面积旋转外接矩形（MinAreaRect）或三维点云处理。

## 已知限制 / Known Limitations
1. Points1 必须包含至少 1 个可解析的有效二维点，传入空点集将直接报错。
2. BoundingRect 模式下若所有点共线导致外接矩形宽或高为 0，结果点集 Points 将返回空列表。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.0 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
