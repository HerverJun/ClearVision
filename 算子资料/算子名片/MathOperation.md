# 数值计算 / MathOperation

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `MathOperationOperator` |
| 枚举值 (Enum) | `OperatorType.MathOperation` |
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
该算子用于支持加减乘除、取绝对值、开方等常用运算。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `有限双精度标量算术与初等函数运算` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：原位大小写不敏感归一化 ValueA/ValueB 并拦截重键冲突，严格按不变区域文化解析有限双精度浮点数（禁用千分位逗号、禁止布尔值隐式转数值），根据单目（Abs/Sqrt/Round）或双目运算分派计算，拦截除零、负数开方及无穷/NaN 溢出并同步输出符号标志。
- 先校验必填输入：`ValueA`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`ValueB`。
- 参数解析覆盖 1 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `MathOperationCore (TryNormalizeInputPorts/TryParseParameters/TryConvertToFiniteDouble/TryCompute) + System.Math`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `Operation` | 运算类型 | `enum` | Add | Add/加 (+)；Subtract/减 (-)；Multiply/乘 (×)；Divide/除 (÷)；Abs/绝对值 (Abs)；Min/取小 (Min)；Max/取大 (Max)；Power/幂运算 (Power)；Sqrt/平方根 (Sqrt)；Round/取整 (Round)；Modulo/取余 (Modulo) | Yes | 执行的数学运算模式；除法与取余除数不可为 0，平方根输入不可为负数，结果溢出非有限值时报错。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `ValueA` | 数值 A | `Float` | Yes | 第一操作数（必填有限数值），在减法/除法/幂运算/取余中作为左操作数，也是单目运算的唯一输入。 |
| `ValueB` | 数值 B | `Float` | No | 第二操作数（右操作数/指数/除数）；单目运算（Abs/Sqrt/Round）无需提供，二元运算时必填。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Result` | 结果 | `Float` | 算术运算得到的有限双精度浮点结果。 |
| `IsPositive` | 大于零 | `Boolean` | 运算结果严格大于 0 时输出 true，等于或小于 0 时输出 false。 |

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
- 组合指纹 (Generation Fingerprint)：`9A62E657440C01F276BE5220620CC5D1C97517C67C402648098C3578A38A6E5F`
- `type:ClearVision.Product.Infrastructure.Operators.MathOperationCore`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `InputA` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `InputB` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `IsNegative` | `Boolean` | 源码顶层输出字典初始化中可见字段。 |
| `IsZero` | `Boolean` | 源码顶层输出字典初始化中可见字段。 |
| `ResultFloat` | `Any` | 源码顶层输出字典初始化中可见字段。 |
| `ResultInt` | `Any` | 源码顶层输出字典初始化中可见字段。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(1) |
| 典型耗时 (Typical Latency) | < 0.05 ms |
| 内存特征 (Memory Profile) | O(1) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：未发现同名算子测试入口，建议补充关键路径和边界输入验证。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：对上游几何测量值执行补偿偏移、比例缩放、差值绝对值或平方根换算。
- 适合 (Suitable)：在无需编写表达式脚本的场景下快速完成两路标量四则与极值运算。
- 不适合 (Not Suitable)：含三个以上变量或带括号优先级的复合代数公式（应使用脚本算子 CSharpExpression）。
- 不适合 (Not Suitable)：矩阵、向量或图像像素级的批量代数运算。

## 已知限制 / Known Limitations
1. 二元运算（加减乘除、取大取小、幂运算、取余）强制要求连接并提供有限数值 ValueB。
2. Round 采用 .NET 默认银行家舍入（MidpointRounding.ToEven）取整为浮点数。
3. 输出派生字段 ResultFloat 与 ResultInt 在超出目标类型范围时会按上下界饱和钳位，而主输出 Result 始终保留有限双精度值。
4. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
5. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
6. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-23 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
