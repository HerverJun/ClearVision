# 点云统计离群点去除（SOR） / StatisticalOutlierRemoval

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `StatisticalOutlierRemovalOperator` |
| 枚举值 (Enum) | `OperatorType.StatisticalOutlierRemoval` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `PointCloud3D` |
| 分类 (Category) | 3D点云 |
| 分类顺序 (CategoryOrder) | 10 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:PointCloud3D`, `分类显示:3D点云`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于对点云执行统计离群点去除（SOR），输出过滤点云、保留点数和移除点数。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于三维 KD-Tree K 近邻距离统计的点云离群噪点滤除（SOR）` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：先过滤出全部有限坐标点（自动隔离含 NaN/Inf 的非法点），再构建三维 KD-Tree 并利用容量为 actualK=min(MeanK, 有效点数-1) 的大根堆检索每个点的 K 近邻平均欧氏距离；采用 Welford 数值稳定算法统计全局邻域均距的均值 μ 与标准差 σ（含零标准差退化浮点容差防护），滤除均距超过 μ + StddevMul * σ 的稀疏飞点并保留对应颜色与法线。
- 先校验必填输入：`PointCloud`；缺失时通常返回失败结果。
- 参数解析覆盖 2 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `StatisticalOutlierRemoval.Filter -> StatisticalOutlierRemovalCore.Filter（有限点 KD-Tree + MaxHeap KNN -> Welford 全局均值/标准差滤波）`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `MeanK` | 均值邻域K | `int` | 50 | [1, 500] | Yes | 计算每个点局部平均邻域距离时统计的最近邻点个数 K（范围 1~500，默认 50）。 |
| `StddevMul` | 标准差倍数 | `double` | 1 | [0, 10] | Yes | 全局邻域距离标准差倍数系数（0.0~10.0，默认 1.0）；点均距超过 全局均值 + StddevMul*标准差 时被剔除，值越小滤波越激进。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `PointCloud` | 输入点云 | `Any` | Yes | 待滤除离散噪点的输入三维点云对象（PointCloud，支持带可选 RGB 颜色和法线通道）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `PointCloud` | 滤波后点云 | `Any` | 剔除统计离群飞点与非有限坐标点后的新建无序 PointCloud 实例（保留对应颜色与法线）。 |
| `PointCount` | 保留点数 | `Integer` | 统计滤波后保留下来的有效三维点总数量。 |
| `RemovedCount` | 移除点数 | `Integer` | 本次统计滤波判定为离群噪点并剔除的点数量。 |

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
- 组合指纹 (Generation Fingerprint)：`BEC4495563B7AD2958B6461895A4EC9FFB6C03D6F82A75553512C7EA4C96A066`
- `type:ClearVision.Product.Infrastructure.Operators.StatisticalOutlierRemovalCore`
- `type:ClearVision.Product.Infrastructure.PointCloud.Filters.StatisticalOutlierRemoval`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 建树 O(N log N)，全点 K 近邻检索平均 O(N * MeanK * log N) |
| 典型耗时 (Typical Latency) | 约 5~60 ms（1万~10万点点云，MeanK=50 时） |
| 内存特征 (Memory Profile) | O(N + MeanK)（KD-Tree 节点数组、均距数组及过滤后输出点云） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：滤除结构光、激光三角或 ToF 深度相机在物体边缘产生的飞点（Flying Pixels）及空气尘埃离散噪点。
- 适合 (Suitable)：在法线估计、PPF 特征提取或曲面拟合前清理孤立离群点以防污染局部协方差。
- 不适合 (Not Suitable)：百万级以上超大规模原始点云未经体素下采样直接运行高 MeanK 搜索（建议先执行 VoxelDownsample）。
- 不适合 (Not Suitable)：高密度成团聚集的伪影噪点簇（成团噪点内部 K 近邻距离很小，请改用 EuclideanClusterExtraction 按最小簇点数剔除）。

## 已知限制 / Known Limitations
1. 过滤后会破坏有序点云（IsOrganized）的二维网格拓扑，输出点云始终为无序点云（IsOrganized=false）。
2. StddevMul 设为过小值（接近 0）时会将约半数正常边缘或稍稀疏表面点误判为离群点剔除。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-23 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
