# 体素下采样 / VoxelDownsample

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `VoxelDownsampleOperator` |
| 枚举值 (Enum) | `OperatorType.VoxelDownsample` |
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
该算子用于对点云执行体素网格下采样（每个体素取质心）。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `三维体素网格质心下采样` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：按体素边长 LeafSize 将有效三维点（自动跳过 NaN/Infinity 坏点）相对包围盒最小点量化分桶至空间体素键（VoxelKey），校验各轴体素跨度防止整数索引溢出回绕；在每个非空体素内以 double 相对偏移累加坐标及可选的 RGB 颜色与有限法线分量，最终输出质心代表点、四舍五入平均颜色与重归一化法线（相反法线抵消时安全置零）。
- 先校验必填输入：`PointCloud`；缺失时通常返回失败结果。
- 参数解析覆盖 1 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `VoxelGridFilter.Downsample -> VoxelDownsampleCore.Downsample（包围盒偏移 double 质心聚合 + 溢出与退化法线防护）`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `LeafSize` | 体素尺寸 | `double` | 0.01 | [1E-06, 10000] | Yes | 三维立方体体素网格的边长尺寸（单位与点云坐标一致，如 m，默认 0.01，范围 1e-6~10000）；值越大降采样率越高、输出点数越少。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `PointCloud` | 输入点云 | `Any` | Yes | 待降采样的三维点云对象（PointCloud，包含 Nx3 float32 坐标及可选的颜色与法线矩阵）。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `PointCloud` | 下采样点云 | `Any` | 每个非空体素取质心聚合后的新建无序 PointCloud 实例（若输入含颜色/法线则同步输出均值颜色与归一化法线）。 |
| `PointCount` | 点数量 | `Integer` | 体素下采样后输出点云中包含的代表点总数（即非空体素数）。 |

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
- 组合指纹 (Generation Fingerprint)：`BBBCFA5EC1CF1E32AE0B57A15DE0BA35A8E68B2FF35B057A02CC8D441A0C37D9`
- `type:ClearVision.Product.Infrastructure.Operators.VoxelDownsampleCore`
- `type:ClearVision.Product.Infrastructure.PointCloud.Filters.VoxelGridFilter`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(N)（N 为输入点云点数，包围盒扫描 + 哈希分桶 + O(V) 体素聚合） |
| 典型耗时 (Typical Latency) | 暂无独立黄金基准；由点云单元测试与流程回归测试覆盖（10万点量级通常约数毫秒） |
| 内存特征 (Memory Profile) | O(V)（V 为非空占据体素数量，V <= N） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：在三维配准（PPFMatch/ICP）、统计滤波、欧氏聚类或表面检测前均匀压缩高密度点云规模。
- 适合 (Suitable)：在显著降低点数并均衡空间点密度的同时，保留每个体素的近似几何质心、平均颜色与平滑法线。
- 不适合 (Not Suitable)：必须精确保留原始采集点索引身份或保留有序点云（Organized Point Cloud）二维行列拓扑的场景。
- 不适合 (Not Suitable)：LeafSize 设置远小于原始点间距导致几乎每个点独占一个体素、无实际降采样收益的场景。

## 已知限制 / Known Limitations
1. 无论输入是否为有序点云，下采样后的输出点云始终为无序点云（IsOrganized=false）。
2. 体素代表点为体素内所有点的算术质心而非最近的原始采样点，因此不保留原始单点的精确坐标身份。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-23 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
