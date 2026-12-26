# 脚本算子 / Script

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `ScriptOperator` |
| 枚举值 (Enum) | `OperatorType.ScriptOperator` |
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
该算子用于运行用户自定义 C# 表达式。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `受限沙箱多语句赋值与纯托管递归下降表达式求值` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：仅对声明端口 Input1~Input4 执行原位大小写不敏感归一化与重键冲突拦截（保留未识别扩展键但隔离于脚本上下文外）；按换行或分号切分多条语句，严格解析 Timeout（无静默夹紧）与 CSharpExpression 语言模式；通过纯托管递归下降求值器执行算术/比较/逻辑运算，使用 NumberStyles.Float + InvariantCulture 拒绝欧式逗号与非有限数值，拦截 bool 算术、除零/模零、溢出与深层递归栈溢出，并在每步响应取消令牌与超时。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Input1`、`Input2`、`Input3`、`Input4`。
- 参数解析覆盖 3 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `ScriptOperatorCore（词法分析 + 深度受限递归下降求值 + 严格数值/端口归一化校验）`
- `ImageWrapper`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `ScriptLanguage` | 脚本语言 | `enum` | CSharpExpression | CSharpExpression/C#表达式 | Yes | 表达式求值语言模式，当前受控沙箱仅支持精确匹配 CSharpExpression。 |
| `Code` | 代码 | `string` | Input1 + Input2 | - | Yes | 待求值的单条或多条表达式语句（以分号或换行分隔），支持变量赋值、四则运算、比较及 and/or/not 逻辑。 |
| `Timeout` | 超时（ms） | `int` | 5000 | [1, 120000] | Yes | 单次表达式语句序列求值的取消超时时间（毫秒，范围 1~120000）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Input1` | 输入 1 | `Any` | No | 表达式变量 Input1；未连线时在求值上下文中默认初始化为数值 0。 |
| `Input2` | 输入 2 | `Any` | No | 表达式变量 Input2；未连线时在求值上下文中默认初始化为数值 0。 |
| `Input3` | 输入 3 | `Any` | No | 表达式变量 Input3；未连线时在求值上下文中默认初始化为数值 0。 |
| `Input4` | 输入 4 | `Any` | No | 表达式变量 Input4；未连线时在求值上下文中默认初始化为数值 0。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Output1` | 输出 1 | `Any` | 主输出端口；接收显式赋给 Output1 的值，或最后一条无赋值目标表达式的求值结果（未赋值时为空字符串）。 |
| `Output2` | 输出 2 | `Any` | 第二输出端口；仅当语句显式对 Output2 赋值时产出对应结果，否则输出空字符串。 |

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
- 组合指纹 (Generation Fingerprint)：`40E90848B6BB38AF1E001431DC1B4580070DA75ABD06F6F1068CF26176A40C73`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`
- `type:ClearVision.Product.Infrastructure.Operators.ScriptOperatorCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(S * T)，S 为语句条数，T 为单条表达式词法单元数 |
| 典型耗时 (Typical Latency) | < 0.5 ms |
| 内存特征 (Memory Profile) | O(S + T + D)，D 为最大嵌套深度（上限 64） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 4 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：多路测量数值的线性组合、公差换算公式及布尔条件组合求值。
- 适合 (Suitable)：通过中间变量分步赋值同时计算并产出 Output1 与 Output2 两路标量结果。
- 不适合 (Not Suitable)：调用 Math.Sin 等任意方法、访问对象属性成员、循环控制流或完整 Roslyn C# 脚本。
- 不适合 (Not Suitable)：字符串插值拼接或复杂集合/图像对象操作。

## 已知限制 / Known Limitations
1. 严格仅支持 CSharpExpression 模式，显式禁止任何带括号的函数调用（触发 SCRIPT_FUNCTION_UNSUPPORTED）。
2. 参与算术与关系比较的操作数必须为有限数值（禁止 bool 隐式转数值、千分位/欧式逗号数字及 NaN/Infinity）；最大嵌套深度 64。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
