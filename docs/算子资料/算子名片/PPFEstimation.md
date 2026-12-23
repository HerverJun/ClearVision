# PPF点对特征 / PPFEstimation

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `PPFEstimationOperator` |
| 枚举值 (Enum) | `OperatorType.PPFEstimation` |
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
该算子用于为点云计算点对特征（PPF）并构建逐点特征图。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `三维点云法线估计与规范化四维点对特征（PPF）提取` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：首先复用已有法线或基于 NormalRadius 邻域估计点云表面法线并深拷贝生成带法线点云，随后构建步长为 FeatureRadius 的三维空间哈希网格（SpatialHashGrid），为每个参考点及其半径邻域配对点计算对联合法线翻转稳健的四维无 alpha 点对特征（距离及法线/连线夹角）列表。
- 先校验必填输入：`PointCloud`；缺失时通常返回失败结果。
- 参数解析覆盖 3 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `PPFEstimation.ComputePointCloudWithNormals -> SpatialHashGrid -> PPFEstimation.ComputeModel`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `NormalRadius` | 法线半径 | `double` | 0.03 | [1E-06, 1000] | Yes | 表面法线局部邻域拟合的搜索半径（单位与点云坐标一致，如 m，默认 0.03，须大于 0）。 |
| `FeatureRadius` | 特征半径 | `double` | 0.05 | [1E-06, 1000] | Yes | 构建参考点与邻域点对特征（PPF）的最大配对搜索半径（单位同点云坐标，默认 0.05，须大于 0）。 |
| `UseExistingNormals` | 使用已有法线 | `bool` | true | - | Yes | 当输入点云已包含 Normals 法线矩阵时是否直接复用；设为 false 时强制按 NormalRadius 重新计算法线。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `PointCloud` | 输入点云 | `Any` | Yes | 待提取点对特征的非空三维点云对象（PointCloud，支持自带 Nx3 float32 法线或由算子自动估计）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `PPFMap` | PPF特征字典 | `Any` | 以参考点索引为键、局部邻域四维点对特征列表为值的映射字典（Dictionary<int, List<PPFFeature>>）。 |
| `PointCloudWithNormals` | 带法线点云 | `Any` | 附带 Nx3 float32 单位法线矩阵的新建深拷贝 PointCloud 实例。 |
| `PointCount` | 点数量 | `Integer` | 输出带法线点云中包含的总点数。 |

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
- 组合指纹 (Generation Fingerprint)：`F55F425106FBEF9E8010DE1D7ABF4E1ED1DA776AA25280D775FF5E109EDD515C`
- `source:ClearVision.Product/src/ClearVision.Product.Infrastructure/PointCloud/Features/PPFFeature.cs`
- `type:ClearVision.Product.Infrastructure.Operators.PPFEstimationCore`
- `type:ClearVision.Product.Infrastructure.PointCloud.Features.PPFEstimation`
- `type:ClearVision.Product.Infrastructure.PointCloud.Features.SpatialHashGrid`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(N * (K_norm + K_feat))（N 为点数，K_norm 与 K_feat 分别为法线半径与特征半径内的平均邻域点数） |
| 典型耗时 (Typical Latency) | 约 5~40 ms（数千点下采样后的目标模型点云特征提取） |
| 内存特征 (Memory Profile) | O(N * K_feat)（逐参考点存储邻域 PPFFeature 列表） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 7 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：在三维刚体表面匹配或局部几何描述前，预计算目标点云的表面法线与逐点四维点对特征字典。
- 适合 (Suitable)：检验不同法线估计半径与特征邻域半径对点云局部几何描述覆盖度的影响。
- 不适合 (Not Suitable)：未经体素下采样（VoxelDownsample）的数十万点高密度原始点云直接提取（邻域点对呈平方级膨胀导致高内存占用）。

## 已知限制 / Known Limitations
1. 输出的 PPFMap 为不含局部旋转角 alpha_m 的规范化四维特征字典（Dictionary<int, List<PPFFeature>>），并非完整六自由度霍夫投票表。
2. 输入必须为非空 PointCloud 实例（Points 为 Nx3 CV_32FC1）。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-23 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
