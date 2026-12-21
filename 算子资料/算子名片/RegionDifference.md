# 区域差集 / RegionDifference

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `RegionDifferenceOperator` |
| 枚举值 (Enum) | `OperatorType.RegionDifference` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `SegmentationAndRegion` |
| 分类 (Category) | 分割与区域 |
| 分类顺序 (CategoryOrder) | 3 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:SegmentationAndRegion`, `分类显示:分割与区域`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于计算两个区域的差集（A - B）。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `纯托管游程编码按行双指针区间差集` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：对输入 Region1 与 Region2 执行游程规范化（过滤退化游程、按 (Y, StartX) 排序并使用 long 游标合并同行重叠/相邻游程及校验面积溢出），随后按行号对齐并通过同行双指针线性区间扣减计算差集（A - B），全程采用 long 算术消除 int.MinValue/int.MaxValue 边界整数溢出；预览可视化使用有界画布（最大 4096×4096 px）与 GetGenericIndexer<Vec3b>() 按裁剪后的 RLE 游程直接着色，避免 region.ToMat() 与 GetContourPoints() 大跨度 OOM。
- 先校验必填输入：`Region1`、`Region2`；缺失时通常返回失败结果。
- 当前元数据未声明参数，执行逻辑主要由输入数据和源码默认策略决定。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 图像类输出通过 `ImageWrapper`/`CreateImageOutput` 封装，通常会合并图像尺寸和业务附加字段。

## 核心 API 调用链 / Core API Call Chain
- `RegionDifferenceCore（TryValidateParameters / TryResolveInputs / TryComputeDifference / CreatePreviewCanvasPlan / TryClipRunToViewport）`
- `Cv2.PutText`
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
| `Region1` | 被减区域 | `Region` | Yes | 差集运算（A - B）中的被减主区域 A（保留属于该区域但不属于减数区域的像素）。 |
| `Region2` | 减数区域 | `Region` | Yes | 差集运算（A - B）中需要从被减区域内扣除的屏蔽或次级区域 B。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Region` | 差集区域 | `Region` | 属于被减区域 Region1 且不属于减数区域 Region2 的像素构成的 RLE Region。 |
| `Image` | 可视化图像 | `Image` | 差集对比预览图（半透明蓝为 Region1，半透明红为 Region2，亮绿色为差集结果）。 |
| `Area` | 差集面积 | `Integer` | 差集 Region 包含的前景像素总面积（像素²）。 |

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
- 组合指纹 (Generation Fingerprint)：`56F6F9C56C9E55A69108A9E2D18F9E90D6C692BBC95AEA9BB71D4CB2147806F1`
- `source:ClearVision.Product/src/ClearVision.Product.Core/ValueObjects/Region.cs`
- `type:ClearVision.Product.Infrastructure.Operators.RegionDifferenceCore`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 由图像输出封装自动附加，表示输出图像高度。 |
| `ProcessingTimeMs` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Region1Area` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Region2Area` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `RemovedArea` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 由图像输出封装自动附加，表示输出图像宽度。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(R1 log R1 + R2 log R2)（R1、R2 分别为两区域游程数；归并后同行双指针扣减严格线性 O(R1 + R2)） |
| 典型耗时 (Typical Latency) | 常规工业区域 < 1 ms |
| 内存特征 (Memory Profile) | O(R1 + R2 + K)（K 为差集输出游程数，不含可视化图像缓冲） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 4 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：从待检区域中扣除夹具遮挡区、免检屏蔽掩膜或已检出前景目标，提取净剩余检测区域。
- 不适合 (Not Suitable)：需要保留多类别实例标签或灰度置信度的带标签布尔扣减场景。

## 已知限制 / Known Limitations
1. 输出为二值集合语义的单一 Region，不保留源连通分量编号。
2. 预览画布最大尺寸钳位为 4096×4096 px，超出部分仅裁剪预览显示，不影响输出 Region 坐标与面积。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-21 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
