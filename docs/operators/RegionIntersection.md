# 区域交集 / RegionIntersection

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `RegionIntersectionOperator` |
| 枚举值 (Enum) | `OperatorType.RegionIntersection` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `SegmentationAndRegion` |
| 分类 (Category) | 分割与区域 |
| 分类顺序 (CategoryOrder) | 3 |
| 版本 (Version) | `1.0.2` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:SegmentationAndRegion`, `分类显示:分割与区域`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于计算两个区域的交集（A ∩ B）。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `游程编码区域同行区间交集` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：遍历 Region1 的每条水平游程，匹配 Region2 在同一行（相同 Y 坐标）的所有游程，计算闭区间重叠段 [max(StartX), min(EndX)] 并合并相邻游程生成交集 Region。
- 先校验必填输入：`Region1`、`Region2`；缺失时通常返回失败结果。
- 当前元数据未声明参数，执行逻辑主要由输入数据和源码默认策略决定。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `Region.RunLengths -> 同行游程区间求交 -> Region.MergeAdjacentRuns`
- `Cv2.PutText`
- `Cv2.BitwiseAnd`
- `Cv2.AddWeighted`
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
| `Region1` | 区域1 | `Region` | Yes | 参与交集运算（A ∩ B）的第一个输入像素区域 A。 |
| `Region2` | 区域2 | `Region` | Yes | 参与交集运算（A ∩ B）的第二个输入像素区域 B。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Region` | 交集区域 | `Region` | 同时属于 Region1 与 Region2 的重叠像素构成的 RLE Region（无重叠时为空区域）。 |
| `Image` | 可视化图像 | `Image` | 交集对比预览图（半透明蓝为 Region1，半透明红为 Region2，高亮绿色填充为交集重叠区域）。 |
| `Area` | 交集面积 | `Integer` | 交集 Region 包含的重叠前景像素总面积（像素²）。 |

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
- 组合指纹 (Generation Fingerprint)：`B854A58A5F2594753E87C9487AFDF4AD2B08B1150851FFBD3830785C072F5266`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `OverlapRatio` | `Float` | 源码顶层输出字典初始化中可见字段。 |
| `ProcessingTimeMs` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Region1Area` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Region2Area` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | 最坏 O(R1*R2)，按行稀疏分布时显著更低（R1、R2 分别为两区域游程数） |
| 典型耗时 (Typical Latency) | 100 组合成黄金基准样本实测平均 0.209 ms，最大 1.402 ms |
| 内存特征 (Memory Profile) | O(K)（K 为交集输出游程数，不含可视化图像缓冲） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：未发现同名算子测试入口，建议补充关键路径和边界输入验证。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 2 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：提取待检前景区域与有效 ROI 掩膜的重叠部分，或度量两路分割结果的空间重合面积与重叠率。
- 不适合 (Not Suitable)：未经性能剖析的超大规模高度碎片化噪声游程掩膜高频求交场景。

## 已知限制 / Known Limitations
1. 当前实现按 Region1 每条游程在 Region2 中执行同行线性检索，密集碎片掩膜下建议先做开闭运算规整。
2. 仅表达二值区域集合重叠关系，不保留输入来源的多分类标签或置信度。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.2 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
