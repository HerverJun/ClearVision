# 矩形框定义 / RectangleRegion

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `RectangleRegionOperator` |
| 枚举值 (Enum) | `OperatorType.RectangleRegion` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:SegmentationAndRegion`, `分类显示:分割与区域`, `生命周期:Stable`, `算法类型:自研` |

## 算法原理 / Algorithm Principle
该算子用于根据 X、Y、宽度和高度参数生成 Rectangle 矩形框，供需要 Rectangle 输入的算子使用。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `参数化轴对齐矩形框构造` 为主；元数据未声明更多细分时，以当前源码实现为准。
处理过程遵循统一算子框架：输入检查、参数解析、核心计算、输出封装和可选参数校验分层完成。

## 实现策略 / Implementation Strategy
- 核心实现策略：严格解析并校验非负起点坐标（X、Y）、正整数宽高（Width、Height）及 X+Width / Y+Height 整型溢出边界，直接构造标准 Rectangle 键值字典输出，无图像解码或像素遍历开销。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 参数解析覆盖 4 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `FlowUtilityCore.TryParseRectangleRegionParameters(X, Y, Width, Height) -> Dictionary<string, object>`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `X` | X | `int` | 0 | >= 0 | Yes | 矩形框左上角起点的水平像素坐标（px，>= 0，以图像左上角为原点）。 |
| `Y` | Y | `int` | 0 | >= 0 | Yes | 矩形框左上角起点的垂直像素坐标（px，>= 0，以图像左上角为原点）。 |
| `Width` | 宽度 | `int` | 1 | >= 1 | Yes | 矩形框的水平像素宽度（px，必须 >= 1）。 |
| `Height` | 高度 | `int` | 1 | >= 1 | Yes | 矩形框的垂直像素高度（px，必须 >= 1）。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| - | - | - | - | - |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `Rectangle` | 矩形 | `Rectangle` | 包含 X、Y、Width、Height 四个整型键值字段的轴对齐矩形字典对象，供卡尺、裁剪或搜索区域输入端口连接。 |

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
- 组合指纹 (Generation Fingerprint)：`3BA8D44148BD34D61E585C5D0524EF145B5229D38958FCDCF5A8B00240BB99BB`
- `type:ClearVision.Product.Infrastructure.Operators.FlowUtilityCore`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(1) |
| 典型耗时 (Typical Latency) | < 0.01 ms（纯内存字典构造） |
| 内存特征 (Memory Profile) | O(1) |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 1 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：为卡尺测量、模板匹配搜索区、局部统计或图像裁剪算子提供静态或参数化的轴对齐矩形 ROI 输入。
- 不适合 (Not Suitable)：需要带旋转角度的仿射矩形或任意多边形掩膜（应改用带角度 ROI 或 BinaryImageToRegion 算子）。
- 不适合 (Not Suitable)：需要直接接入 Region* 游程编码算子的像素区域输入端口（本算子输出为 Rectangle 字典而非 RLE Region）。

## 已知限制 / Known Limitations
1. 不接收参考图像输入，因此不会在算子内部裁剪或校验矩形是否超出下游目标图像边界。
2. 仅支持整数像素坐标与正整数宽高，不支持亚像素浮点矩形定义。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.2 | 2026-12-23 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
