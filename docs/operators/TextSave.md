# 文本保存 / TextSave

## 基本信息 / Basic Info
| 项目 (Field) | 值 (Value) |
|------|------|
| 类名 (Class) | `TextSaveOperator` |
| 枚举值 (Enum) | `OperatorType.TextSave` |
| 暴露分类 (Exposure) | `package-public` |
| 暴露原因 (Exposure Reason) | Supported package-public operator. |
| 分类 ID (CategoryId) | `OutputAndAuxiliary` |
| 分类 (Category) | 输出与辅助 |
| 分类顺序 (CategoryOrder) | 14 |
| 版本 (Version) | `1.0.3` |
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
| 标签 (Tags) | `AlgorithmQuality:Unknown`, `Execution:Implemented`, `FieldValidation:NotValidated`, `ProductionReadiness:Unknown`, `分类:OutputAndAuxiliary`, `分类显示:输出与辅助`, `生命周期:Stable`, `算法类型:自研` |

## 算法原理 / Algorithm Principle
该算子用于将文本或结构化数据保存为 text/csv/json 文件。运行时从声明输入端口读取数据，按参数表解析配置，并把处理结果写入输出字典。
算法类型以 `基于固定分片文件锁条带与防公式注入的线程安全文本/CSV/JSON 异步落盘` 为主；元数据未声明更多细分时，以当前源码实现为准。
源码中包含外部资源访问逻辑，执行结果会受文件系统、网络、PLC、串口或外部服务状态影响。

## 实现策略 / Implementation Strategy
- 核心实现策略：展开路径模板中的 {date}/{time} 占位符并规范化为绝对路径，按 Text/CSV（含单元格防注入清洗）/JSON 构造行文本并可选注入本地时间戳，自动创建父目录后，按规范化路径哈希映射至固定 256 路静态信号量条带串行加锁，以 UTF-8 或 GBK（代码页 936）编码异步追加或覆盖写入磁盘。
- 输入端口均为可选或该算子不依赖外部输入，执行时会优先读取可用输入并使用参数默认值兜底。
- 可选输入用于覆盖或补充参数配置：`Data`、`Text`。
- 参数解析覆盖 5 个当前元数据字段，默认值、范围和枚举项以参数表为准。
- `ValidateParameters` 已提供参数合法性检查，部分越界或非法组合会在运行前被拦截。
- 源码包含异常捕获路径，外部依赖或运行时异常会被转为失败输出或诊断信息。
- 非图像输出直接以 `Dictionary<string, object>` 返回，字段名称以输出端口和运行时附加输出表为准。

## 核心 API 调用链 / Core API Call Chain
- `256 路哈希分片 SemaphoreSlim 文件锁 + CsvSanitizer.FormatField + JsonSerializer + 异步 FileStream/StreamWriter`
- `OperatorBase.Get*Param(...)`
- `Path.GetDirectoryName`
- `Directory.CreateDirectory`
- `Path.GetFullPath`
- `JsonSerializer.Serialize`
- `OperatorScalarInputHelper.TryNormalizeInputPorts`
- `OperatorEnumOptionHelper.StripLabel`
- `OperatorExecutionOutput.Success(...)`
- `OperatorExecutionOutput.Failure(...)`

## 参数说明 / Parameters
| 参数名 (Name) | 显示名 (DisplayName) | 类型 (Type) | 默认值 (Default) | 范围/选项 (Range/Options) | 必填 (Required) | 说明 (Description) |
|--------|------|------|--------|------|------|------|
| `FilePath` | 文件路径 | `file` | output_{date}_{time}.txt | - | Yes | 目标保存文件路径模板（必填），支持 {date}（yyyyMMdd）与 {time}（HHmmss）动态占位符，父目录自动创建。 |
| `Format` | 格式 | `enum` | Text | Text/纯文本；CSV/CSV表格；JSON/JSON格式 | Yes | 落盘文件的数据组织格式：Text 按行输出文本，CSV 按单元格防注入转义拼接，JSON 输出缩进序列化对象。 |
| `AppendMode` | 追加模式 | `bool` | true | - | Yes | 为 true 时在已有文件末尾追加新行（适合连续日志与 CSV 台账）；为 false 时每次覆盖重写整个文件。 |
| `AddTimestamp` | 添加时间戳 | `bool` | true | - | Yes | 为 true 时自动附加本地时间（yyyy-MM-dd HH:mm:ss）：Text 加在行首方括号，CSV 作为首列写入，JSON 包裹在顶层 Timestamp 字段。 |
| `Encoding` | 编码 | `enum` | UTF8 | UTF8/UTF-8编码；GBK/GBK中文编码 | Yes | 文件写入字符编码：跨平台通用推荐 UTF8，需在简体中文 Windows 旧版 Excel 直接双击打开 CSV 时可选 GBK。 |

## 输入/输出端口 / Input/Output Ports
### 输入 / Inputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 必填 (Required) | 说明 (Description) |
|------|------|------|------|------|
| `Data` | 数据 | `Any` | No | 可选的结构化对象、字典或可枚举序列（CSV 模式下列表元素自动展开为一行逗号分隔单元格）。 |
| `Text` | 文本 | `String` | No | 可选的纯文本输入；在 Text 格式下非空时优先写入该文本，在 JSON/CSV 下当 Data 为空时作为备用数据源。 |

### 输出 / Outputs
| 名称 (Name) | 显示名 (DisplayName) | 数据类型 (DataType) | 说明 (Description) |
|------|------|------|------|
| `FilePath` | 文件路径 | `String` | 展开 {date}、{time} 占位符并解析为完整绝对路径后的实际写入文件路径。 |
| `Success` | 保存成功 | `Boolean` | 文本内容通过分片文件锁成功刷入磁盘文件时输出 true。 |

## 模式与资源契约 / Mode & Resource Contracts
### 参数条件 / Parameter Conditions
| 参数 (Parameter) | 必填条件 (Required) | 可见条件 (Visible) | 启用/禁用条件 (Enabled/Disabled) | 忽略条件 (Ignored) | 资源 (Resource) | 输入可满足 (Satisfied By Inputs) | 原因码 (Reason) |
|------|------|------|------|------|------|------|------|
| `FilePath` | required; - | visible: -; hidden: - | enabled: -; disabled: - | - | output_file | - | `TEXT_SAVE_FILE_PATH_REQUIRED` |

### 输出条件 / Output Conditions
| 输出 (Output) | 保证可用条件 (Available When) | 原因码 (Reason) |
|------|------|------|
| - | - | - |

## 生成依赖 / Generation Dependencies
- 组合指纹 (Generation Fingerprint)：`D5B59FAA4558303763598D50248416E7ABCE41E6C264AE924BE016B8DEE8065E`
- `type:ClearVision.Product.Infrastructure.Operators.OperatorScalarInputHelper`

### 运行时附加输出 / Runtime Additional Outputs
- 未在源码中发现除声明输出端口外的稳定附加输出字段；下游连线以输出端口表为准。

## 性能特征 / Performance
| 指标 (Metric) | 值 (Value) |
|------|------|
| 时间复杂度 (Time Complexity) | O(L)，L 为格式化后的文本长度，受磁盘文件系统 I/O 与同条带并发锁等待约束 |
| 典型耗时 (Typical Latency) | 单条记录异步追加落盘通常 0.5~5 ms |
| 内存特征 (Memory Profile) | O(L) 文本缓冲 + 进程级恒定 256 个信号量对象（零动态路径键内存泄漏） |

## 证据与失败契约 / Evidence & Failure Contracts
- 单元/契约测试：已在 `ClearVision.Product/tests/ClearVision.Product.Tests/Operators` 中发现对应测试入口。
- Golden/回放证据：质量报告中存在通过的 baseline 证据。
- 参数失败契约：源码包含 `ValidateParameters`，非法参数会被明确拦截或返回错误说明。
- 执行失败契约：源码中发现 3 条 `OperatorExecutionOutput.Failure(...)` 路径。

## 适用场景 / Use Cases
- 适合 (Suitable)：按日期（output_{date}.csv）将每周期测量数值、条码与判定结论逐行追加写入本地生产追溯 CSV 或日志文件。
- 适合 (Suitable)：将结构化检测对象导出为 UTF-8 或兼容国产旧版 Excel 直开的 GBK 编码文本。
- 不适合 (Not Suitable)：在 AppendMode=true 追加模式下向同一 .json 文件反复写入（会生成多段并列 JSON 块而非单个合法根 JSON 数组）。
- 不适合 (Not Suitable)：高并发多客户端结构化事务查询与主键去重更新（应使用数据库写入算子）。

## 已知限制 / Known Limitations
1. GBK 编码依赖运行环境已注册代码页 936 提供程序；若当前运行时未注册 936 代码页将自动安全回退为 UTF-8 编码。
2. CSV 模式不会在新建文件时自动推断写入列头（Header），仅将传入的可枚举集合按逗号拼接为单行数据追加。
3. 参数范围和枚举项来自当前元数据；旧流程若保存了过期参数值，加载后需要重新校验。
4. 外部文件、网络、PLC、数据库或消息系统不可用时，算子结果会受环境状态影响。

## 变更记录 / Changelog
| 版本 (Version) | 日期 (Date) | 变更内容 (Changes) |
|------|------|----------|
| 1.0.3 | 2026-12-27 | 按当前最终运行时元数据、条件契约和显式依赖口径重生成 / Regenerated from effective runtime metadata and declared dependencies |
