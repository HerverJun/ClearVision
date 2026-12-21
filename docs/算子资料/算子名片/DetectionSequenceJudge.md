# 检测顺序判定 / DetectionSequenceJudge

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `DetectionSequenceJudgeOperator` |
| 枚举值 (Enum) | `OperatorType.DetectionSequenceJudge` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `DefectDetection` |
| 分类 (Category) | 缺陷检测 |
| 分类顺序 (CategoryOrder) | 6 |
| 版本 (Version) | `1.0.2` |
| 生命周期 (Lifecycle) | 实验 `Experimental` |
| 生命周期说明 (Lifecycle Note) | 顺序、行聚类和槽位分配策略需针对现场布局及遮挡情况验证。 |
| 默认隐藏 (Default Hidden) | No |
| AI 默认推荐 (Default AI Recommendation) | Yes |
| AI 必须披露状态 (Requires Disclosure) | Yes |
| Execution | `Implemented` |
| AlgorithmQuality | `Unknown` |
| ProductionReadiness | `Experimental` |
| FieldValidation | `NotValidated` |
| Quality Evidence Refs |  |
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Experimental`, `experimental`, `industrial-remediation`, `sequence-judge`, `分类:DefectDetection`, `分类显示:缺陷检测`, `生命周期:Experimental`, `算法类型:基于OpenCV` |

## 算法原理 / Algorithm Principle
该算子用于对检测结果排序，并与期望标签序列进行比对。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `多目标空间排序、槽位分配与标签序列判定` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含 OpenCV 调用，核心处理通常围绕图像矩阵、ROI、阈值、几何计算或可视化结果图展开。

## 实现策略 / Implementation Strategy
- 核心实现策略：对上游检测框列表执行有限性与非负尺寸校验并按 MinConfidence 过滤后，可选应用纯托管 IEEE-754 双精度 Hartley 各向同性预归一化 4 点单应透视变换将检测中心与槽位点投影到标准平面；根据 GroupingMode 执行单行确定性破平局排序、自适应 Y 容差多行聚类展平或匈牙利全局最小代价槽位容差匹配分配，再比对期望标签序列 ExpectedLabels 与期望数量，输出缺失/重复标签与完整诊断信息。
- 先校验必填输入：`Detections`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`SlotPoints`、`PerspectiveSrcPoints`、`PerspectiveDstPoints`。
- 参数解析覆盖 13 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `DetectionOutputInspector 解析 -> 可选纯托管 Hartley 预归一化 4 点单应透视校正 -> 单行/行聚类/匈牙利槽位分配排序 -> 序列一致性校验`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ExpectedLabels` | 期望标签序列 | `string` | "" | - | No | 按顺序填写的期望标签，使用逗号分隔。 |
| `SortBy` | 排序字段 | `enum` | CenterX | CenterX/中心 X；CenterY/中心 Y；TopY/顶部 Y；Confidence/置信度；Area/面积 | Yes | 判定前用于排序检测结果的字段。 |
| `Direction` | 排序方向 | `enum` | Ascending | Ascending/升序；Descending/降序；LeftToRight/从左到右；RightToLeft/从右到左；TopToBottom/从上到下；BottomToTop/从下到上 | Yes | 排序后的方向。 |
| `ExpectedCount` | 期望数量 | `int` | 0 | [0, 256] | Yes | 期望检测数量；为 0 时从期望标签序列推导。 |
| `MinConfidence` | 最低置信度 | `double` | 0 | [0, 1] | Yes | 顺序判定前忽略低于该置信度的检测结果。 |
| `AllowMissing` | 允许缺失 | `bool` | false | - | Yes | 期望标签缺失时是否仍判为匹配。 |
| `AllowDuplicate` | 允许重复 | `bool` | false | - | Yes | 标签重复时是否仍判为匹配。 |
| `GroupingMode` | 分组模式 | `enum` | SingleRow | SingleRow/单行；RowCluster/行聚类；SlotAssignment/槽位分配；Auto/自动 | Yes | SingleRow 使用单行排序，RowCluster 按行分组，SlotAssignment 按槽位分配，Auto 优先使用槽位。 |
| `ExpectedSlots` | 期望槽位 | `string` | "" | - | No | 期望槽位中心点，支持 JSON 数组或 x:y;x:y 简写。 |
| `RowTolerance` | 行容差 | `double` | 0 | [0, 5000] | Yes | 行聚类允许的最大 Y 偏差；0 表示自动。 |
| `SlotTolerance` | 槽位容差 | `double` | 0 | [0, 5000] | Yes | 分配到期望槽位的最大距离；0 表示自动。 |
| `PerspectiveSrcPointsJson` | 透视源点 JSON | `string` | "" | - | No | 可选的 4 点透视源点 JSON 数组。 |
| `PerspectiveDstPointsJson` | 透视目标点 JSON | `string` | "" | - | No | 可选的 4 点透视目标点 JSON 数组。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Detections` | 检测结果 | `DetectionList` | Yes | 上游目标检测输出的候选框列表（含类别标签 Label、置信度 Confidence 与包围盒坐标）。 |
| `SlotPoints` | 槽位点 | `PointList` | No | 可选物理槽位中心点坐标列表；提供后优先于 ExpectedSlots 参数用于 SlotAssignment 槽位分配。 |
| `PerspectiveSrcPoints` | 透视源点 | `PointList` | No | 可选 4 个图像平面透视源角点列表，与 PerspectiveDstPoints 配对校正相机倾斜视角。 |
| `PerspectiveDstPoints` | 透视目标点 | `PointList` | No | 可选 4 个标准正视平面透视目标角点列表，需与透视源点一一对应。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `IsMatch` | 是否匹配 | `Boolean` | 检测数量、缺失/重复约束及排列顺序是否全部满足期望标签序列要求。 |
| `ActualOrder` | 实际顺序 | `Any` | 按分组与排序规则整理后的实际非空检测类别标签字符串列表（List<string>）。 |
| `Count` | 数量 | `Integer` | 经过置信度过滤并参与最终序列排序或成功分配槽位的有效检测目标数量。 |
| `MissingLabels` | 缺失标签 | `Any` | 在 ExpectedLabels 中声明但实际序列中缺少的类别标签列表（List<string>）。 |
| `DuplicateLabels` | 重复标签 | `Any` | 在实际序列中出现次数超过 1 次的类别标签去重列表（List<string>）。 |
| `SortedDetections` | 排序后检测 | `DetectionList` | 按最终空间顺序或槽位顺序重排后的 DetectionResult 检测对象列表。 |
| `Assignment` | 分配结果 | `Any` | SlotAssignment 模式下各槽位与检测框的配对明细字典列表（含槽位索引、期望/实际标签、距离与状态）。 |
| `UnassignedDetections` | 未分配检测 | `DetectionList` | SlotAssignment 模式下超出槽位距离容差或未被任何槽位选中的多余检测框列表。 |
| `SlotDistances` | 槽位距离 | `Any` | SlotAssignment 模式下已成功分配检测框中心到对应槽位中心的欧氏距离列表（单位：px）。 |
| `RowCount` | 行数 | `Integer` | 行聚类或槽位行统计识别出的有效排布行数（单行模式固定为 1）。 |
| `PerspectiveApplied` | 已应用透视 | `Boolean` | 本次判定前是否成功构建并应用了 4 点单应性透视坐标变换。 |
| `Diagnostics` | 诊断信息 | `Any` | 汇总输入/过滤计数、实际生效分组模式、自动容差数值及失败原因列表的诊断字典。 |
| `Message` | 消息 | `String` | 人类可读的序列匹配成功摘要或具体的缺失、重复、数量与顺序不匹配原因说明。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `ExpectedSlots` | optional; - | visible: -; hidden: ANY(GroupingMode == SingleRow \|\| GroupingMode == RowCluster) | enabled: -; disabled: ANY(GroupingMode == SingleRow \|\| GroupingMode == RowCluster) | ANY(GroupingMode == SingleRow \|\| GroupingMode == RowCluster) | - | SlotPoints | `GROUPING_MODE_SLOTS` |
| `PerspectiveDstPointsJson` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | PerspectiveDstPoints | `PERSPECTIVE_DST_POINTS` |
| `PerspectiveSrcPointsJson` | optional; - | visible: -; hidden: - | enabled: -; disabled: - | - | - | PerspectiveSrcPoints | `PERSPECTIVE_SRC_POINTS` |
| `RowTolerance` | metadata; - | visible: -; hidden: ALL(GroupingMode == SingleRow) | enabled: -; disabled: ALL(GroupingMode == SingleRow) | ALL(GroupingMode == SingleRow) | - | - | `GROUPING_MODE_ROW_TOLERANCE` |
| `SlotTolerance` | metadata; - | visible: -; hidden: ANY(GroupingMode == SingleRow \|\| GroupingMode == RowCluster) | enabled: -; disabled: ANY(GroupingMode == SingleRow \|\| GroupingMode == RowCluster) | ANY(GroupingMode == SingleRow \|\| GroupingMode == RowCluster) | - | - | `GROUPING_MODE_SLOTS` |
| `SortBy` | metadata; - | visible: -; hidden: ALL(GroupingMode == SlotAssignment) | enabled: -; disabled: ALL(GroupingMode == SlotAssignment) | ALL(GroupingMode == SlotAssignment) | - | - | `GROUPING_MODE_SORT` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`BD6BCA42BD0791351F2564B62FF469D533F1E933BF59C42F2C09F3C83729A5E8`
- `type:ClearVision.Product.Infrastructure.Operators.DetectionSequenceJudgeCore`
- `type:ClearVision.Product.Infrastructure.Services.DetectionOutputInspector`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `DetectionCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |
| `RequiredMinConfidence` | `Float` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | SingleRow/RowCluster 约为 O(N log N)；SlotAssignment 约为 O(N * S log(N * S))，其中 N 为有效检测框数，S 为槽位数 |
| 典型耗时 (Typical Latency) | < 0.5 ms（几十至上百个检测目标规模） |
| 内存特征 (Memory Profile) | O(N + S)（克隆检测记录、槽位序列与分配结果列表） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：线束端子颜色线序核对、连接器插针防错、按键/字符/元器件排列顺序一致性判定。
- 适合 (Suitable)：存在多排布局（RowCluster）或固定物理工位坐标（SlotAssignment）及轻微相机斜视（4 点透视校正）的装配防错。
- 不适合 (Not Suitable)：直接对原始图像做目标识别（本算子为后处理规则算子，须前置深度学习或传统目标检测算子提供 Detections）。
- 不适合 (Not Suitable)：严重三维高低落差或非平面弯曲排布且单应性透视矩阵无法展平的空间序列。

## 已知限制 / Known Limitations
1. 当 GroupingMode 解析为 SlotAssignment 但未提供任何槽位点时，会自动回退至 SingleRow 并记录告警原因导致 IsMatch=false。
2. 标签字符串比对采用不区分大小写匹配；空标签检测框参与数量计数但不计入 ActualOrder 标签序列。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.2 | 2026-12-19 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
