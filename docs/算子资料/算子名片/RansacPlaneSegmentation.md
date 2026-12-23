# RANSAC平面分割 / RansacPlaneSegmentation

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `RansacPlaneSegmentationOperator` |
| 枚举值 (Enum) | `OperatorType.RansacPlaneSegmentation` |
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
该算子用于对点云执行 RANSAC 平面分割，输出平面系数和内点。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于两阶段分层采样的三维点云 RANSAC 平面分割` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：每次迭代随机抽取 3 个不共线点在双精度下叉积求解规范化平面方程 ax+by+cz+d=0（自动过滤 NaN/Infinity 点并保持原始索引对齐）；对 >=20 万点的大规模点云自动启用最多 32,768 点的粗采样预筛并保留前 8 个最优候选平面进行全量精评，支持 95% 占优平面早停与基于输入点云 FNV 哈希的确定性种子（RandomSeed=0），最终使用双精度中心化协方差与 3x3 对称 Jacobi 特征分解精修主平面系数并提取内点子点云。
- 先校验必填输入：`PointCloud`；缺失时通常返回失败结果。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `RansacPlaneSegmentation.Segment -> RansacPlaneSegmentation.ExtractInlierCloud`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `DistanceThreshold` | 距离阈值 | `double` | 0.01 | [1E-06, 1000] | Yes | 判定三维点属于候选平面的最大点到平面垂直距离阈值（单位与点云坐标一致，如 m，默认 0.01）。 |
| `MaxIterations` | 最大迭代次数 | `int` | 1000 | [1, 200000] | Yes | RANSAC 随机三点采样拟合候选平面的最大迭代次数（1~200000，默认 1000）。 |
| `MinInliers` | 最小内点数 | `int` | 100 | [1, 10000000] | Yes | 判定成功检出有效平面所需的最少平面内点数量（1~10000000，默认 100）；未达到时返回失败。 |
| `RandomSeed` | Random Seed (0=DeterministicFromInput) | `int` | 0 | [0, 2147483647] | Yes | 随机采样种子（0 表示根据输入点云特征哈希自动派生确定性种子，>0 表示使用指定固定随机种子）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `PointCloud` | 输入点云 | `Any` | Yes | 待提取主平面的非空三维点云对象（PointCloud，至少需包含 3 个不共线的三维点）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `PlaneA` | 平面系数A | `Float` | 规范化单位法向量平面方程 ax + by + cz + d = 0 的法向 X 分量 a。 |
| `PlaneB` | 平面系数B | `Float` | 规范化单位法向量平面方程 ax + by + cz + d = 0 的法向 Y 分量 b。 |
| `PlaneC` | 平面系数C | `Float` | 规范化单位法向量平面方程 ax + by + cz + d = 0 的法向 Z 分量 c。 |
| `PlaneD` | 平面系数D | `Float` | 规范化平面方程 ax + by + cz + d = 0 的有符号原点截距常数项 d。 |
| `InlierCount` | 内点数量 | `Integer` | 到拟合平面的垂直距离小于等于 DistanceThreshold 的平面内点总个数。 |
| `InlierRatio` | 内点比例 | `Float` | 平面内点数量占输入点云总点数的比例（0.0~1.0）。 |
| `Inliers` | 内点索引 | `Any` | 所有属于主平面的内点在输入点云中的零基行索引数组（int[]）。 |
| `InlierPointCloud` | 平面内点云 | `Any` | 由全部主平面内点（同步保留原有颜色与法线属性）组成的新建无序 PointCloud 实例。 |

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
- 组合指纹 (Generation Fingerprint)：`5DF815B96E52F19A0A41B03B06A1DF9CDD422F906EA237EE2D653DA3C2FB3170`
- `type:ClearVision.Product.Infrastructure.Operators.RansacPlaneSegmentationCore`
- `type:ClearVision.Product.Infrastructure.PointCloud.Segmentation.RansacPlaneSegmentation`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 常规点云 O(I * N)；>=20万点大点云 O(I * S_coarse + 8 * N)，I 为迭代次数，N 为点云总点数 |
| 典型耗时 (Typical Latency) | 约 1~15 ms（1万~20万点三维点云主平面提取） |
| 内存特征 (Memory Profile) | O(N)（内点索引缓冲与提取出的内点子点云开销） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 8 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：3D 料框抓取、桌面工件检测前快速拟合工作台/底面基准平面方程并提取平面内点。
- 适合 (Suitable)：三维平面度基准面初拟合及点云倾斜姿态标定。
- 不适合 (Not Suitable)：点数少于 3 个或真实平面点数低于 MinInliers 的稀疏点云。
- 不适合 (Not Suitable)：需要在单次执行中同时分割多个互不平行平面的场景（本算子单次仅提取内点数最多的单一主平面）。

## 已知限制 / Known Limitations
1. 当找到的最优平面内点数小于 MinInliers 时直接返回 NoPlaneFound 失败。
2. 输出仅包含平面内点索引（Inliers）和内点点云（InlierPointCloud），不包含剔除平面后的剩余背景外点点云。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-23 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
