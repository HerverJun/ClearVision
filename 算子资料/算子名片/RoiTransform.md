# ROI位姿变换 / RoiTransform

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `RoiTransformOperator` |
| 枚举值 (Enum) | `OperatorType.RoiTransform` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `MatchingAndLocalization` |
| 分类 (Category) | 匹配与定位 |
| 分类顺序 (CategoryOrder) | 5 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:MatchingAndLocalization`, `分类显示:匹配与定位`, `生命周期:Stable`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于根据匹配位姿（中心、角度、尺度）变换基础 ROI，并输出矩形 SearchRegion。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `位姿驱动 ROI 矩形变换` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：对上游单个匹配字典或按 MatchIndex 索引的匹配列表项进行归一化解析，兼容提取中心坐标、旋转角与缩放尺度，围绕基准 ROI 几何中心执行旋转与尺度变换并平移对齐，输出轴对齐外接整数矩形 SearchRegion。
- 先校验必填输入：`BaseRoi`、`Matches`；缺失时通常返回失败结果。
- 参数解析覆盖 1 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `BaseRoi + 指定索引匹配项 -> TryReadPose/TryNormalizeDictionary -> RoiTracker.TransformRoi`
- `OperatorBase.Get*Param(...)`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `MatchIndex` | 匹配索引 | `int` | 0 | [0, 100] | Yes | 当 Matches 输入为多目标列表时选取的目标从零开始索引（0~100，默认 0 取首个目标）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `BaseRoi` | 基准ROI | `Rectangle` | Yes | 示教基准矩形区域，支持 OpenCvSharp.Rect 或包含整数 X、Y、Width、Height 的字典。 |
| `Matches` | 匹配位姿 | `Any` | Yes | 上游匹配结果字典或匹配字典序列，需含中心点（CenterX/Y、Center、Position、Corners 等）及可选 Angle、Scale。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `SearchRegion` | 跟踪搜索区域 | `Rectangle` | 按目标位姿变换后的轴对齐整数外接矩形字典（含 X、Y、Width、Height 四个整型字段）。 |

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
- 组合指纹 (Generation Fingerprint)：`51C99BFAD184096B316CD87DF004511B75CD6C9B6E30B5A9C8AFA1610C388E89`
- 显式共享依赖：无；指纹由最终运行时元数据与算子源码组成。

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Height` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `Width` | `Integer` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(I+C)，其中 I 为定位到 MatchIndex 的遍历步数，C 为角点或字典字段数 |
| 典型耗时 (Typical Latency) | 暂无独立 Golden 基准数据；已由 ROI 跟踪器与卡尺桥接单测覆盖（< 0.1 ms） |
| 内存特征 (Memory Profile) | O(C)（归一化字典与角点临时列表） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 5 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：将形状匹配、模板匹配或平面匹配输出的位姿桥接转换为下游卡尺、边缘或缺陷算子的动态跟随搜索窗口。
- 适合 (Suitable)：已知示教基准 ROI 在帧间发生平移、旋转与尺度变化时的快速搜索框重定位。
- 不适合 (Not Suitable)：在算子内部同时跟踪输出多个目标的 ROI 列表或自动按分数重新排序选优。
- 不适合 (Not Suitable)：需要保留斜矩形旋转角或透视四边形掩膜、无法用轴对齐外接矩形近似的局部裁剪。

## 已知限制 / Known Limitations
1. 输出 SearchRegion 为变换后四个角点的整数轴对齐外接矩形（AABB），发生 45° 等旋转时外接框面积会增大。
2. 算子内部不将 SearchRegion 裁剪至图像边界内，且会将非正缩放系数（Scale <= 0）自动重置为 1.0。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.2 | 2026-12-13 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
