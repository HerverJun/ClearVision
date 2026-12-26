# 单位换算 / UnitConvert

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `UnitConvertOperator` |
| 枚举值 (Enum) | `OperatorType.UnitConvert` |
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
该算子用于在像素、mm、um 和英寸之间进行数值换算。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于毫米中间基准的像素与物理长度双向线性换算` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：仅对声明端口 Value 与 PixelSize 执行大小写不敏感原位归一化与重键冲突拦截；拒绝布尔值、非有限数及千分位/货币符号脏串；当涉及 Pixel 单位或启用 UseCalibration 时要求正有限比例尺，统一归一化为毫米后再换算至目标单位并拦截乘法/除法溢出。
- 先校验必填输入：`Value`；缺失时通常返回失败结果。
- 可选输入用于覆盖或补充参数配置：`PixelSize`。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `UnitConvertCore（NumberStyles.Float + InvariantCulture 严格数值解析 + 正有限比例尺校验 + 溢出拦截）`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `FromUnit` | 源单位 | `enum` | Pixel | Pixel/像素(px)；mm/毫米(mm)；um/微米(um)；inch/英寸(inch) | Yes | 输入测量值 Value 当前所处的源长度单位。 |
| `ToUnit` | 目标单位 | `enum` | mm | Pixel/像素(px)；mm/毫米(mm)；um/微米(um)；inch/英寸(inch) | Yes | 期望换算输出的目标长度单位。 |
| `Scale` | 缩放 | `double` | 1 | [1E-09, 1000000] | Yes | 未启用动态标定（UseCalibration=false）且涉及像素换算时使用的单像素物理尺寸（单位 mm/px，必须 > 0）。 |
| `UseCalibration` | 使用标定 | `bool` | false | - | Yes | 为 true 时忽略静态 Scale 参数，强制从输入端口 PixelSize 读取上游标定传入的 mm/px 比例系数。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Value` | 输入数值 | `Float` | Yes | 待换算的一维有限长度测量数值（量纲对应 FromUnit，拒绝布尔值与非有限数）。 |
| `PixelSize` | 像素尺寸 | `Float` | No | 动态标定单像素物理尺寸（单位 mm/px，需 > 0）；当启用 UseCalibration 时为必填输入。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Result` | 换算结果 | `Float` | 转换到目标单位 ToUnit 后的有限双精度长度数值。 |
| `Unit` | 目标单位 | `String` | 目标单位规范化显示符号（Pixel 输出为 px，其余输出 mm、um 或 inch）。 |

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
- 组合指纹 (Generation Fingerprint)：`76723A5C07F42D453769B389FD35CC93F90DD4F170DD48102B3140A2ECA1CD47`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`
- `type:ClearVision.Product.Infrastructure.Operators.UnitConvertCore`

### 运行时附加输出 / Runtime Additional Outputs
| 名称 (Name) | 推断类型 (Inferred Type) | 说明 (Description) |
|------|------|------|
| `UsedPixelSize` | `Integer` | 源码通过顶层输出字典索引赋值写入。 |

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(1) |
| 典型耗时 (Typical Latency) | < 0.05 ms |
| 内存特征 (Memory Profile) | O(1) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 6 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：利用相机单像素物理当量（mm/px）将图像像素距离或直径转换为毫米/微米/英寸物理尺寸。
- 适合 (Suitable)：在公制（mm、um）与英制（inch，1 inch = 25.4 mm）长度标量之间做标准单位换算。
- 不适合 (Not Suitable)：存在透视倾斜或镜头严重畸变但未去畸变场景下的非线性二维空间坐标转换（应使用像素到世界坐标转换算子）。
- 不适合 (Not Suitable)：面积（平方单位）或角度（弧度/度）换算（本算子仅按一维线性比例换算）。

## 已知限制 / Known Limitations
1. 当 UseCalibration=true 时，即使源单位与目标单位均为物理单位（如 mm 转 um），也强制要求上游提供大于 0 的有限 PixelSize 输入。
2. 仅适用于一维长度量纲；若直接输入像素面积，仅会乘以一次像素尺寸而非平方。
3. 必填输入必须由上游节点提供；缺失输入时无法依靠默认参数自动补齐业务数据。
4. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
5. 运行时附加输出字段来自源码输出字典，部分字段未声明为可连线端口，下游稳定连线应优先使用输出端口表。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.1.0 | 2026-12-26 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
