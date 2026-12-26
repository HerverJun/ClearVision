# 数组索引器 / ArrayIndexer

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ArrayIndexerOperator` |
| 枚举值 (Enum) | `OperatorType.ArrayIndexer` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `DataProcessing` |
| 分类 (Category) | 数据处理 |
| 分类顺序 (CategoryOrder) | 11 |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:DataProcessing`, `分类显示:数据处理`, `生命周期:Stable`, `算法类型:自研` |

## 算法原理 / Algorithm Principle
该算子用于从列表中按索引或条件提取元素。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `集合索引寻址与检测目标度量择优提取` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：原位归一化 List 端口并拦截大小写冲突（不兼容旧键 Items），校验 Mode 与严格整数 Index 参数，可选按忽略大小写的 LabelFilter 过滤 DetectionResult 后，按指定下标、首尾位置或经有限性校验的置信度/面积极值提取单个元素，并对 ImageWrapper 执行 PreserveFlowValue 引用计数保持。
- 先校验必填输入：`List`；缺失时通常返回失败结果。
- 参数解析覆盖 3 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `ArrayIndexerCore（端口大小写归一化 + 严格整数解析 + 有限度量校验）+ DetectionList / IEnumerable 线性封装`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Mode` | 提取模式 | `enum` | Index | Index/按索引；MaxConfidence/最大置信度；MaxArea/最大面积；MinArea/最小面积；First/第一个；Last/最后一个 | Yes | 元素选取策略；其中最大置信度、最大面积与最小面积模式仅支持 DetectionResult 元素集合。 |
| `Index` | 索引 | `int` | 0 | - | Yes | 按索引（Index）模式下要提取的零基位置下标（>= 0），在标签过滤后的候选序列上生效。 |
| `LabelFilter` | 标签过滤 | `string` | "" | - | Yes | 可选的类别标签过滤字符串（忽略大小写）；非空时仅保留 Label 匹配的 DetectionResult 后再执行提取。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `List` | 列表 | `Any` | Yes | 待提取元素的输入集合，支持 DetectionList 或除 string 外的任意 IEnumerable。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Item` | 元素 | `Any` | 提取出的单个元素对象（若为图像包装对象会自动增加引用计数）；未命中时为 null。 |
| `Found` | 是否找到 | `Boolean` | 是否成功从集合中定位并提取到非空目标元素。 |
| `Index` | 原始索引 | `Integer` | 命中元素在未过滤原始输入列表中的零基下标；空列表或未命中时输出 -1。 |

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
- 组合指纹 (Generation Fingerprint)：`05E417E1FA5869F137A2EBA9F3E1841EF127EE192E6A0AD04AA095110EC1EAF6`
- `type:ClearVision.Product.Infrastructure.Operators.ArrayIndexerCore`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `Message` | `String` | 源码顶层输出字典初始化中可见字段。 |
| `TotalCount` | `Integer` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(N)，N 为输入集合元素数量 |
| 典型耗时 (Typical Latency) | < 0.2 ms |
| 内存特征 (Memory Profile) | O(N) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：未发现同名算子测试入口，建议补充关键路径和边界输入验证。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 11 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：从深度学习或几何检测列表中提取最高置信度或最大面积目标。
- 适合 (Suitable)：按固定下标或首尾位置从通用可枚举集合中取出单个元素并保留其在原列表中的索引。
- 不适合 (Not Suitable)：对非 DetectionResult 列表执行按标签过滤或置信度/面积择优。
- 不适合 (Not Suitable)：一次性切片提取多个子集元素（应使用候选框筛选算子）。

## 已知限制 / Known Limitations
1. 字符串类型不被视为可枚举集合输入，传入 string 会直接报错。
2. Index 模式在非空过滤后若下标越界将返回执行失败，而空列表或标签未命中时返回 Found=false 且 Index=-1。
3. MaxConfidence/MaxArea/MinArea 模式下遇到 NaN/Infinity 度量或负面积时将直接返回失败。
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
6. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-26 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
