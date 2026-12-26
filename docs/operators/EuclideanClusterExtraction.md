# 欧氏聚类分割 / EuclideanClusterExtraction

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `EuclideanClusterExtractionOperator` |
| 枚举值 (Enum) | `OperatorType.EuclideanClusterExtraction` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `PointCloud3D` |
| 分类 (Category) | 3D点云 |
| 分类顺序 (CategoryOrder) | 10 |
| 版本 (Version) | `1.2.0` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:PointCloud3D`, `分类显示:3D点云`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于对点云执行欧式聚类提取（按距离划分三维连通分量）。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于三维空间哈希网格与 BFS 连通分量的点云欧氏聚类分割` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：以最小有限坐标为原点偏移并采用 64 位整数三维空间哈希桶（自动排除 NaN/Infinity 点且防跨度溢出回绕；极小容差超大跨度自动回退精确成对 BFS），对未访问点在 27 个相邻网格单元内执行精确欧氏距离平方比较与广度优先搜索（BFS）提取连通簇；按 [MinClusterSize, MaxClusterSize] 过滤簇规模并按簇大小降序确定性排列，支持通过 MaterializePointClouds 按需分配独立子点云对象。
- 先校验必填输入：`PointCloud`；缺失时通常返回失败结果。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `EuclideanClusterExtraction.Extract (3D Spatial Grid 27-cell BFS) -> MaterializePointClouds`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ClusterTolerance` | 聚类容差 | `double` | 0.02 | [1E-06, 1000] | Yes | 判定两点属于同一连通聚类的最大三维欧氏距离阈值（单位与点云坐标一致，如 m，默认 0.02）。 |
| `MinClusterSize` | 最小聚类大小 | `int` | 100 | [1, 10000000] | Yes | 有效聚类必须包含的最少点数量（默认 100，小于该点数的零散噪点簇将被丢弃）。 |
| `MaxClusterSize` | 最大聚类大小 | `int` | 1000000 | [1, 10000000] | Yes | 单个有效聚类允许包含的最大点数量（默认 1000000，大于该点数的大型背景簇将被过滤，须 >= MinClusterSize）。 |
| `MaterializePointClouds` | Materialize Point Clouds | `bool` | true | - | Yes | 为 false 时仅返回聚类索引，不分配 PointCloud 输出。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `PointCloud` | 输入点云 | `Any` | Yes | 待聚类的三维点云对象（PointCloud，包含 Nx3 float32 坐标及可选 RGB 颜色与法线通道）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Clusters` | 聚类索引列表 | `Any` | 提取出的各连通聚类在输入点云中的点索引数组列表（List<int[]>）。 |
| `ClusterCount` | 聚类数量 | `Integer` | 满足最小与最大点数约束的有效三维连通聚类总个数。 |
| `ClusterPointClouds` | 聚类点云列表 | `Any` | 各聚类提取出的独立 PointCloud 实例列表（List<PointCloud>；当 MaterializePointClouds 为 false 时为空列表）。 |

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
- 组合指纹 (Generation Fingerprint)：`2D45C384EE7F350D6D0FB697B82B841D71F189B8B406124BC9177B3DC4817382`
- `type:ClearVision.Product.Infrastructure.Operators.EuclideanClusterExtractionCore`
- `type:ClearVision.Product.Infrastructure.PointCloud.Segmentation.EuclideanClusterExtraction`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `CoreInvocationCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `PointCloudsMaterialized` | `Any` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 平均 O(N * K_cell)（N 为点云总点数，K_cell 为单个容差网格邻域平均点数；极端高密度聚集或超大跨度回退上限 O(N^2)） |
| 典型耗时 (Typical Latency) | 约 3~25 ms（1万~10万点常规密度点云分割） |
| 内存特征 (Memory Profile) | O(N)（仅输出索引时）或 O(N + M_kept)（实例化子点云输出时） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 7 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：经过 RANSAC 平面分割剔除桌面/托盘背景后，将场景中彼此分离的多个三维工件点云拆分为独立个体。
- 适合 (Suitable)：点云局部杂散小团块噪声的按簇点数规模过滤。
- 不适合 (Not Suitable)：两个物体表面紧密贴合或间距小于 ClusterTolerance 的粘连场景（会被合并为同一连通簇）。
- 不适合 (Not Suitable)：点云远近密度差异悬殊导致单一固定距离容差无法兼顾近处分割与远处连通的场景。

## 已知限制 / Known Limitations
1. 输入点云必须为平台 PointCloud 实例（Points 为 Nx3 CV_32FC1）且点数大于 0，空点云直接报错。
2. 当 ClusterTolerance 设置过大接近点云包围盒尺度时，邻域内候选点剧增会导致耗时显著上升。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.2.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
